using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Core.Errors;

namespace AutoLabel.Core.Storage
{
    public interface ITemplateLockProvider
    {
        Task<IDisposable> AcquireAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default);
    }

    public interface IReadOnlyTemplateLockProvider : ITemplateLockProvider
    {
        Task<IDisposable> AcquireReadOnlyAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default);
    }

    /// <summary>
    /// Layered cross-process template lock per architecture.md §2.2:
    /// 1) In-process FIFO SemaphoreSlim keyed by normalized path hash;
    /// 2) Named Mutex acquired AND released on the SAME dedicated owner thread (safe across async/await continuations);
    /// 3) Same-directory exclusive .lock file (FileShare.None) covering mixed-privilege / cross-session access.
    /// </summary>
    public sealed class CrossProcessTemplateLockProvider : IReadOnlyTemplateLockProvider
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessLocks =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);

        public Task<IDisposable> AcquireAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default)
            => AcquireCoreAsync(templatePath, timeout, readOnly: false, ct);

        public Task<IDisposable> AcquireReadOnlyAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default)
            => AcquireCoreAsync(templatePath, timeout, readOnly: true, ct);

        private async Task<IDisposable> AcquireCoreAsync(string templatePath, TimeSpan timeout, bool readOnly, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var normalizedPath = NormalizeAndValidatePath(templatePath);
            var hash = ComputePathHash(normalizedPath);
            var semaphore = ProcessLocks.GetOrAdd(hash, _ => new SemaphoreSlim(1, 1));

            var acquiredSemaphore = false;
            DedicatedMutexLease? mutexLease = null;
            FileStream? lockFileStream = null;

            try
            {
                acquiredSemaphore = await semaphore.WaitAsync(timeout, ct).ConfigureAwait(false);
                if (!acquiredSemaphore)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.SerialStateWriteFailed,
                        "等待模板文件锁超时，请稍后重试。");
                }

                mutexLease = DedicatedMutexLease.Acquire(hash, timeout, ct);

                if (readOnly && !File.Exists(normalizedPath))
                {
                    // Read-only mode must never create missing directories or .lock files for non-existent templates.
                    return new LockHandle(semaphore, mutexLease, lockFile: null);
                }

                var lockFilePath = normalizedPath + ".lock";
                var deadline = DateTime.UtcNow + timeout;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!readOnly)
                        {
                            var dir = Path.GetDirectoryName(lockFilePath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                            {
                                Directory.CreateDirectory(dir);
                            }
                        }

                        lockFileStream = new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                        break;
                    }
                    catch (Exception ex) when (ex is DirectoryNotFoundException || ex is DriveNotFoundException || ex is PathTooLongException)
                    {
                        if (readOnly)
                        {
                            break;
                        }

                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialStateWriteFailed,
                            "模板所在目录不存在或不可访问，已阻止写入。");
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (readOnly && File.Exists(normalizedPath))
                        {
                            // Directory/share is read-only (writers cannot create temp replacement files there either);
                            // proceed under in-process SemaphoreSlim + cross-process named Mutex without blocking read-only preview.
                            lockFileStream = null;
                            break;
                        }

                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialStateWriteFailed,
                            "无权创建或锁定模板锁文件，已阻止写入。");
                    }
                    catch (IOException) when (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(25, ct).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialStateWriteFailed,
                            "模板文件正被其他进程占用或无法锁定，已阻止写入。");
                    }
                }

                return new LockHandle(semaphore, mutexLease, lockFileStream);
            }
            catch
            {
                lockFileStream?.Dispose();
                mutexLease?.Dispose();
                if (acquiredSemaphore)
                {
                    semaphore.Release();
                }
                throw;
            }
        }

        public static string NormalizeAndValidatePath(string templatePath)
        {
            if (string.IsNullOrWhiteSpace(templatePath))
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.TemplateNotFound,
                    "模板路径不能为空。");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(templatePath);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.TemplateCorrupted,
                    "模板路径格式非法。");
            }

            if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                fullPath = fullPath.Substring(4);
            }

            var current = fullPath;
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialStateWriteFailed,
                            "不支持包含符号链接或重解析点的模板路径。");
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.Equals(parent, current, StringComparison.Ordinal))
                {
                    break;
                }
                current = parent;
            }

            return fullPath;
        }

        private static string ComputePathHash(string normalizedPath)
        {
            var upper = normalizedPath.ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(upper));
                var sb = new StringBuilder(bytes.Length * 2);
                for (var i = 0; i < bytes.Length; i++)
                {
                    sb.Append(bytes[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// Acquires and releases a named OS Mutex on the exact same dedicated thread so async/await
        /// thread switches can never violate Mutex thread affinity.
        /// </summary>
        private sealed class DedicatedMutexLease : IDisposable
        {
            private readonly ManualResetEventSlim _releaseSignal = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim _releasedAck = new ManualResetEventSlim(false);
            private int _disposed;

            private DedicatedMutexLease() { }

            public static DedicatedMutexLease Acquire(string hash, TimeSpan timeout, CancellationToken ct)
            {
                var lease = new DedicatedMutexLease();
                var acquiredSignal = new ManualResetEventSlim(false);
                Exception? acquireError = null;
                var acquiredOk = false;

                var ownerThread = new Thread(() =>
                {
                    Mutex? mutex = null;
                    var owns = false;
                    try
                    {
                        mutex = OpenOrCreateNamedMutex(hash);
                        try
                        {
                            owns = mutex.WaitOne(timeout);
                        }
                        catch (AbandonedMutexException)
                        {
                            owns = true;
                        }

                        if (!owns)
                        {
                            acquireError = new AutoLabelException(
                                AutoLabelErrorCode.SerialStateWriteFailed,
                                "等待跨进程模板互斥锁超时，请稍后重试。");
                            acquiredSignal.Set();
                            return;
                        }

                        acquiredOk = true;
                        acquiredSignal.Set();

                        // Hold ownership on THIS thread until Dispose() signals release
                        lease._releaseSignal.Wait();
                    }
                    catch (Exception ex)
                    {
                        acquireError = ex;
                        acquiredSignal.Set();
                    }
                    finally
                    {
                        if (owns && mutex != null)
                        {
                            mutex.ReleaseMutex();
                        }
                        mutex?.Dispose();
                        lease._releasedAck.Set();
                    }
                })
                {
                    IsBackground = true,
                    Name = "AutoLabel.MutexOwner"
                };

                ownerThread.Start();
                acquiredSignal.Wait(ct);
                acquiredSignal.Dispose();

                if (acquireError != null)
                {
                    lease.Dispose();
                    throw acquireError;
                }

                if (!acquiredOk)
                {
                    lease.Dispose();
                    throw new AutoLabelException(
                        AutoLabelErrorCode.SerialStateWriteFailed,
                        "无法获取跨进程模板互斥锁。");
                }

                return lease;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                _releaseSignal.Set();
                _releasedAck.Wait(TimeSpan.FromSeconds(5));
                _releaseSignal.Dispose();
                _releasedAck.Dispose();
            }

            private static Mutex OpenOrCreateNamedMutex(string hash)
            {
                try
                {
                    return new Mutex(initiallyOwned: false, name: @"Global\AutoLabel_Tpl_" + hash);
                }
                catch (UnauthorizedAccessException)
                {
                    return new Mutex(initiallyOwned: false, name: @"Local\AutoLabel_Tpl_" + hash);
                }
            }
        }

        private sealed class LockHandle : IDisposable
        {
            private readonly SemaphoreSlim _semaphore;
            private readonly DedicatedMutexLease _mutexLease;
            private readonly FileStream? _lockFile;
            private int _disposed;

            public LockHandle(SemaphoreSlim semaphore, DedicatedMutexLease mutexLease, FileStream? lockFile)
            {
                _semaphore = semaphore;
                _mutexLease = mutexLease;
                _lockFile = lockFile;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                try { _lockFile?.Dispose(); } catch { }
                try { _mutexLease.Dispose(); } catch { }
                try { _semaphore.Release(); } catch { }
            }
        }
    }
}
