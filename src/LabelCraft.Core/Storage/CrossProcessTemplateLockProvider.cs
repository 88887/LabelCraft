using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using Microsoft.Win32.SafeHandles;

namespace LabelCraft.Core.Storage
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
    /// 3) Dedicated background lock directory exclusive .lock file (FileShare.None), fixed in production to
    ///    %LocalAppData%\AutoLabel\locks\&lt;sha256&gt;.lock (and Global/Local\AutoLabel_Tpl_&lt;sha256&gt; mutex),
    ///    keeping template directories clean and maintaining strict mutual exclusion with legacy T1.3-RC1+ AutoLabel processes.
    /// Scope boundary: covers same-user, same-lock-protocol processes (LabelCraft and T1.3-RC1+ AutoLabel, including same-user UAC);
    /// legacy versions predating T1.3-RC1 (co-located .lock files) and cross-Windows-account concurrent writes are explicitly unsupported.
    /// </summary>
    public sealed class CrossProcessTemplateLockProvider : IReadOnlyTemplateLockProvider
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessLocks =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);

        private readonly string _lockDirectory;

        public CrossProcessTemplateLockProvider()
            : this(null)
        {
        }

        internal CrossProcessTemplateLockProvider(string? lockDirectory)
        {
            _lockDirectory = NormalizeLockDirectory(lockDirectory);
        }

        internal string LockDirectory => _lockDirectory;

        internal string GetLockFilePath(string templatePath)
        {
            var normalizedPath = NormalizeAndValidatePath(templatePath);
            var hash = ComputePathHash(normalizedPath);
            return Path.Combine(_lockDirectory, hash + ".lock");
        }

        public static string GetDefaultLockDirectory()
            => ResolveDefaultLockDirectory(() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        internal static string ResolveDefaultLockDirectory(Func<string?> localAppDataProvider)
        {
            var localAppData = localAppDataProvider?.Invoke();
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法确定本机 LocalApplicationData 目录，已阻止使用非统一锁路径。");
            }

            // REQ-BRD-02 / T4.6 R1-01: Keep the cross-version lock directory stable ("AutoLabel\\locks")
            // so legacy AutoLabel processes and LabelCraft processes remain strictly mutually exclusive
            // when accessing the same .albl template or serial number state.
            return Path.Combine(localAppData!, "AutoLabel", "locks");
        }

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
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "等待模板文件锁超时，请稍后重试。");
                }

                mutexLease = DedicatedMutexLease.Acquire(hash, timeout, ct);

                if (readOnly && !File.Exists(normalizedPath))
                {
                    // Read-only mode must never create missing directories or .lock files for non-existent templates.
                    return new LockHandle(semaphore, mutexLease, lockFile: null);
                }

                var lockFilePath = Path.Combine(_lockDirectory, hash + ".lock");

                if (readOnly && (!Directory.Exists(_lockDirectory) || !File.Exists(lockFilePath)))
                {
                    // No writer has created this lock file yet; proceed under in-process SemaphoreSlim + named Mutex
                    // without creating any directory or .lock file side-effects during read-only preview.
                    return new LockHandle(semaphore, mutexLease, lockFile: null);
                }

                ValidatePathChainNotReparsePoint(lockFilePath, "不支持包含符号链接或重解析点的锁路径。");

                var deadline = DateTime.UtcNow + timeout;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!readOnly && !Directory.Exists(_lockDirectory))
                        {
                            ValidatePathChainNotReparsePoint(_lockDirectory, "不支持包含符号链接或重解析点的锁目录路径。");
                            Directory.CreateDirectory(_lockDirectory);
                        }

                        ValidatePathChainNotReparsePoint(lockFilePath, "不支持包含符号链接或重解析点的锁路径。");
                        var fileMode = readOnly ? FileMode.Open : FileMode.OpenOrCreate;
                        lockFileStream = new FileStream(lockFilePath, fileMode, FileAccess.ReadWrite, FileShare.None);
                        VerifyOpenedLockHandleMatchesPath(lockFileStream, lockFilePath);
                        break;
                    }
                    catch (LabelCraftException)
                    {
                        lockFileStream?.Dispose();
                        lockFileStream = null;
                        throw;
                    }
                    catch (FileNotFoundException) when (readOnly)
                    {
                        lockFileStream = null;
                        break;
                    }
                    catch (Exception ex) when (ex is DirectoryNotFoundException || ex is DriveNotFoundException || ex is PathTooLongException)
                    {
                        if (readOnly)
                        {
                            lockFileStream = null;
                            break;
                        }

                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            "锁文件目录不存在或不可访问，已阻止写入。");
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (readOnly && File.Exists(normalizedPath))
                        {
                            // Lock directory/file is read-only; proceed under in-process SemaphoreSlim + cross-process
                            // named Mutex without blocking read-only preview.
                            lockFileStream = null;
                            break;
                        }

                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            "无权创建或锁定模板锁文件，已阻止写入。");
                    }
                    catch (IOException) when (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(25, ct).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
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

        private static string NormalizeLockDirectory(string? lockDirectory)
        {
            var raw = string.IsNullOrWhiteSpace(lockDirectory) ? GetDefaultLockDirectory() : lockDirectory!;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(raw);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "锁目录路径格式非法。");
            }

            if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                fullPath = fullPath.Substring(4);
            }

            return fullPath;
        }

        private static void ValidatePathChainNotReparsePoint(string fullPath, string errorMessage)
        {
            var current = fullPath;
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            errorMessage);
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.Equals(parent, current, StringComparison.Ordinal))
                {
                    break;
                }
                current = parent;
            }
        }

        private static void VerifyOpenedLockHandleMatchesPath(FileStream stream, string expectedPath)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return;
            }

            var finalPath = TryGetFinalPathName(stream.SafeFileHandle);
            VerifyHandlePathMatchesExpected(finalPath, expectedPath);
        }

        internal static void VerifyHandlePathMatchesExpected(string? finalPath, string expectedPath)
        {
            if (string.IsNullOrEmpty(finalPath))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法核验已打开锁文件的真实路径，已阻止写入。");
            }

            if (!string.Equals(finalPath, expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "检测到锁文件真实路径与预期不一致（可能存在重解析点或路径替换），已阻止写入。");
            }
        }

        private static string? TryGetFinalPathName(SafeFileHandle handle)
        {
            if (handle == null || handle.IsInvalid)
            {
                return null;
            }

            const uint FILE_NAME_NORMALIZED = 0x0;
            var required = GetFinalPathNameByHandleW(handle, null, 0, FILE_NAME_NORMALIZED);
            if (required == 0)
            {
                return null;
            }

            var sb = new StringBuilder((int)required + 1);
            var written = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, FILE_NAME_NORMALIZED);
            if (written == 0 || written >= sb.Capacity)
            {
                return null;
            }

            var path = sb.ToString();
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                return @"\\" + path.Substring(8);
            }

            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return path.Substring(4);
            }

            return path;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile,
            StringBuilder? lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        public static string NormalizeAndValidatePath(string templatePath)
        {
            if (string.IsNullOrWhiteSpace(templatePath))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateNotFound,
                    "模板路径不能为空。");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(templatePath);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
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
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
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
                            acquireError = new LabelCraftException(
                                LabelCraftErrorCode.SerialStateWriteFailed,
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
                    Name = "LabelCraft.MutexOwner"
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
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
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
                // Keep cross-version mutex prefix ("AutoLabel_Tpl_") stable for mutual exclusion with legacy AutoLabel processes.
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
