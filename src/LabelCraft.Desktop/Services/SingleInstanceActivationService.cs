using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LabelCraft.Desktop.Services
{
    public sealed class SingleInstanceActivationPayload
    {
        public List<string> FilePaths { get; set; } = new List<string>();
    }

    /// <summary>
    /// 当前用户级单实例互斥锁与 Named Pipe 转发服务（T2.23-b / REQ-SHL-02 / TC-SHL-03 / TC-SHL-04）。
    /// Named Pipe 显式配置仅允许 CurrentUser SID 访问的 ACL，防止跨用户非法注入。
    /// </summary>
    public sealed class SingleInstanceActivationService : IDisposable
    {
        public const int MaxPayloadBytes = 64 * 1024;
        public const int MaxPathsPerMessage = 32;

        private readonly string _mutexName;
        private readonly string _pipeName;
        private Mutex? _mutex;
        private CancellationTokenSource? _cts;
        private Task? _listenTask;
        private bool _isPrimaryInstance;
        private bool _disposed;

        public string MutexName => _mutexName;
        public string PipeName => _pipeName;
        public bool IsPrimaryInstance => _isPrimaryInstance;

        public SingleInstanceActivationService(string? channelScope = null)
        {
            var scope = string.IsNullOrWhiteSpace(channelScope)
                ? ComputeCurrentUserScopeHash()
                : SanitizeChannelScope(channelScope);

            _mutexName = $"Local\\LabelCraft_Desktop_SingleInstance_{scope}";
            _pipeName = $"LabelCraft_Desktop_SingleInstance_Pipe_{scope}";
        }

        public bool TryAcquirePrimaryInstance()
        {
            ThrowIfDisposed();
            if (_mutex != null)
            {
                return _isPrimaryInstance;
            }

            var mutex = new Mutex(initiallyOwned: true, name: _mutexName, createdNew: out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                _isPrimaryInstance = false;
                return false;
            }

            _mutex = mutex;
            _isPrimaryInstance = true;
            return true;
        }

        public void StartListening(
            Func<IReadOnlyList<string>, Task> onActivationReceived,
            Action<string>? onInvalidPayload = null)
        {
            ThrowIfDisposed();
            if (!_isPrimaryInstance)
            {
                throw new InvalidOperationException("只有主实例可以启动单实例监听管道。");
            }
            if (onActivationReceived == null)
            {
                throw new ArgumentNullException(nameof(onActivationReceived));
            }
            if (_listenTask != null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _listenTask = Task.Run(() => ListenLoopAsync(onActivationReceived, onInvalidPayload, token), token);
        }

        public bool TryForwardToPrimaryInstance(IReadOnlyList<string> filePaths, int timeoutMs = 2500)
            => TryForwardToPrimaryInstance(filePaths, out _, timeoutMs);

        public bool TryForwardToPrimaryInstance(IReadOnlyList<string> filePaths, out string? errorMessage, int timeoutMs = 2500)
        {
            ThrowIfDisposed();
            errorMessage = null;

            var normalizedList = new List<string>();
            if (filePaths != null)
            {
                foreach (var p in filePaths)
                {
                    if (!string.IsNullOrWhiteSpace(p))
                    {
                        normalizedList.Add(p);
                    }
                }
            }

            if (normalizedList.Count > MaxPathsPerMessage)
            {
                errorMessage = $"单次最多支持同时打开 {MaxPathsPerMessage} 个模板文件，请分批打开。";
                return false;
            }

            var payload = new SingleInstanceActivationPayload
            {
                FilePaths = normalizedList
            };

            var json = JsonSerializer.Serialize(payload);
            var bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaxPayloadBytes)
            {
                errorMessage = "打开请求参数超出大小上限，请减少单次打开的文件数量。";
                return false;
            }

            var deadline = Environment.TickCount64 + Math.Max(200, timeoutMs);
            while (true)
            {
                var remaining = (int)Math.Max(50, deadline - Environment.TickCount64);
                try
                {
                    using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.None);
                    client.Connect(Math.Min(remaining, 300));
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                    try
                    {
                        client.WaitForPipeDrain();
                    }
                    catch
                    {
                        // Best-effort drain wait before closing handle
                    }
                    return true;
                }
                catch
                {
                    if (Environment.TickCount64 >= deadline)
                    {
                        errorMessage = "已有 LabelCraft 实例正在运行，但无法将打开请求转发至主窗口，请切换至主窗口重试。";
                        return false;
                    }
                    Thread.Sleep(50);
                }
            }
        }

        public static PipeSecurity BuildCurrentUserOnlyPipeSecurity()
        {
            var security = new PipeSecurity();
            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User ?? throw new InvalidOperationException("无法获取当前 Windows 用户 SID。");
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new PipeAccessRule(
                userSid,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
            return security;
        }

        internal static bool TryParsePayload(byte[] rawBytes, out List<string> paths)
        {
            paths = new List<string>();
            if (rawBytes == null || rawBytes.Length == 0 || rawBytes.Length > MaxPayloadBytes)
            {
                return false;
            }

            try
            {
                var json = Encoding.UTF8.GetString(rawBytes);
                if (json.IndexOf('\0') >= 0)
                {
                    return false;
                }

                var payload = JsonSerializer.Deserialize<SingleInstanceActivationPayload>(json);
                if (payload?.FilePaths == null || payload.FilePaths.Count > MaxPathsPerMessage)
                {
                    return false;
                }

                foreach (var item in payload.FilePaths)
                {
                    if (string.IsNullOrWhiteSpace(item) || item.Length > ShellCommandLineService.MaxPathLength)
                    {
                        return false;
                    }
                    foreach (var ch in item)
                    {
                        if (char.IsControl(ch))
                        {
                            return false;
                        }
                    }
                    paths.Add(item.Trim());
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task ListenLoopAsync(
            Func<IReadOnlyList<string>, Task> onActivationReceived,
            Action<string>? onInvalidPayload,
            CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    var security = BuildCurrentUserOnlyPipeSecurity();
                    server = NamedPipeServerStreamAcl.Create(
                        _pipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        inBufferSize: MaxPayloadBytes,
                        outBufferSize: 0,
                        pipeSecurity: security);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    var acceptedServer = server;
                    server = null; // 所有权移交给后台有界读取任务，监听循环立即继续接收下一个连接

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using (acceptedServer)
                            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                readCts.CancelAfter(TimeSpan.FromSeconds(3));
                                var rawBytes = await ReadBoundedBytesAsync(acceptedServer, MaxPayloadBytes + 1, readCts.Token).ConfigureAwait(false);
                                if (TryParsePayload(rawBytes, out var paths))
                                {
                                    await onActivationReceived(paths).ConfigureAwait(false);
                                }
                                else
                                {
                                    onInvalidPayload?.Invoke("收到格式非法或超限的单实例转发消息，已安全忽略。");
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            if (!ct.IsCancellationRequested)
                            {
                                onInvalidPayload?.Invoke("单实例转发连接读取超时，已安全断开。");
                            }
                        }
                        catch
                        {
                            // 保持单实例监听服务稳定
                        }
                    }, CancellationToken.None);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    try
                    {
                        await Task.Delay(150, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
                finally
                {
                    try
                    {
                        server?.Dispose();
                    }
                    catch
                    {
                        // Ignore cleanup error
                    }
                }
            }
        }

        private static async Task<byte[]> ReadBoundedBytesAsync(Stream stream, int maxReadBytes, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            while (ms.Length < maxReadBytes)
            {
                var remaining = (int)Math.Min(buffer.Length, maxReadBytes - ms.Length);
                var read = await stream.ReadAsync(buffer, 0, remaining, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        private static string ComputeCurrentUserScopeHash()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value ?? Environment.UserName ?? "default";
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sid));
            return Convert.ToHexString(hash).Substring(0, 16);
        }

        private static string SanitizeChannelScope(string raw)
        {
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
                {
                    sb.Append(ch);
                }
            }
            return sb.Length > 0 ? sb.ToString() : ComputeCurrentUserScopeHash();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SingleInstanceActivationService));
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            try
            {
                _cts?.Cancel();
            }
            catch
            {
                // Ignore
            }

            try
            {
                _cts?.Dispose();
            }
            catch
            {
                // Ignore
            }

            if (_mutex != null)
            {
                try
                {
                    if (_isPrimaryInstance)
                    {
                        _mutex.ReleaseMutex();
                    }
                }
                catch
                {
                    // Ignore
                }
                finally
                {
                    _mutex.Dispose();
                    _mutex = null;
                }
            }
        }
    }
}
