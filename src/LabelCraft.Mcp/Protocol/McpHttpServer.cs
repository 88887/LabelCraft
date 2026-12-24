using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Mcp.Security;

namespace LabelCraft.Mcp.Protocol
{
    /// <summary>
    /// Zero-external-dependency loopback-only Streamable HTTP MCP server backed by System.Net.HttpListener (REQ-MCP-05).
    /// Binds strictly to http://127.0.0.1:&lt;port&gt;/mcp/ with Host/Origin validation, POST-only enforcement, and body size caps.
    /// </summary>
    public sealed class McpHttpServer : IDisposable
    {
        public const long DefaultMaxRequestBodyBytes = 16L * 1024 * 1024;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private readonly McpJsonRpcProcessor _processor;
        private readonly IDiagnosticLogger _logger;
        private readonly int _port;
        private readonly long _maxRequestBodyBytes;
        private readonly object _sync = new object();

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _acceptLoopTask;
        private bool _isRunning;
        private bool _disposed;

        public McpHttpServer(
            IMcpToolDispatcher dispatcher,
            int port = McpServerSettings.DefaultPort,
            IDiagnosticLogger? logger = null,
            long maxRequestBodyBytes = DefaultMaxRequestBodyBytes)
        {
            if (dispatcher == null) throw new ArgumentNullException(nameof(dispatcher));
            if (!McpServerSettings.IsValidPort(port))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"MCP 监听端口必须在 {McpServerSettings.MinPort} 到 {McpServerSettings.MaxPort} 之间。");
            }
            if (maxRequestBodyBytes <= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "请求体大小上限必须大于零。");
            }

            _port = port;
            _maxRequestBodyBytes = maxRequestBodyBytes;
            _logger = logger ?? new FileDiagnosticLogger();
            _processor = new McpJsonRpcProcessor(dispatcher, _logger, logCategory: "McpHttp");
        }

        public int Port => _port;
        public string ListenerPrefix => $"http://127.0.0.1:{_port}/mcp/";
        public string EndpointUrl => $"http://127.0.0.1:{_port}/mcp";

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    return _isRunning;
                }
            }
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(McpHttpServer));
                }
                if (_isRunning)
                {
                    return;
                }

                var listener = new HttpListener();
                try
                {
                    listener.Prefixes.Add(ListenerPrefix);
                    listener.Start();
                }
                catch
                {
                    try { listener.Close(); } catch { }
                    throw;
                }

                var cts = new CancellationTokenSource();
                _listener = listener;
                _cts = cts;
                _isRunning = true;
                _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
                _logger.LogInfo("McpHttp", $"Loopback MCP HTTP server started on {EndpointUrl}.");
            }
        }

        public void Stop()
        {
            HttpListener? listener;
            CancellationTokenSource? cts;
            Task? acceptLoop;

            lock (_sync)
            {
                if (!_isRunning)
                {
                    return;
                }

                _isRunning = false;
                listener = _listener;
                cts = _cts;
                acceptLoop = _acceptLoopTask;
                _listener = null;
                _cts = null;
                _acceptLoopTask = null;
            }

            try { cts?.Cancel(); } catch { }
            try { listener?.Stop(); } catch { }
            try { listener?.Close(); } catch { }

            if (acceptLoop != null)
            {
                try { acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            }

            try { cts?.Dispose(); } catch { }
            _logger.LogInfo("McpHttp", $"Loopback MCP HTTP server stopped on {EndpointUrl}.");
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }

            Stop();
        }

        private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        _logger.LogError("McpHttp", LabelCraftErrorCode.InternalError.ToString(), "Error accepting loopback HTTP connection.", ex);
                    }
                    break;
                }

                _ = HandleContextSafeAsync(context, ct);
            }
        }

        private async Task HandleContextSafeAsync(HttpListenerContext context, CancellationToken ct)
        {
            try
            {
                await HandleContextAsync(context, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError("McpHttp", LabelCraftErrorCode.InternalError.ToString(), "Unhandled error processing MCP HTTP request.", ex);
                try
                {
                    var errJson = McpJsonRpcProcessor.BuildErrorResponse(null, JsonRpcErrorCodes.InternalError, "Internal error");
                    await WriteResponseAsync(context.Response, 500, "application/json; charset=utf-8", errJson, ct).ConfigureAwait(false);
                }
                catch
                {
                    try { context.Response.Abort(); } catch { }
                }
            }
        }

        private async Task HandleContextAsync(HttpListenerContext context, CancellationToken ct)
        {
            var request = context.Request;
            var response = context.Response;

            // 1. Validate exact /mcp or /mcp/ path.
            var absPath = request.Url?.AbsolutePath ?? string.Empty;
            if (!string.Equals(absPath, "/mcp", StringComparison.Ordinal) &&
                !string.Equals(absPath, "/mcp/", StringComparison.Ordinal))
            {
                await WritePlainErrorAsync(response, 404, "Not Found", ct).ConfigureAwait(false);
                return;
            }

            // 2. Validate loopback Host header (DNS rebinding protection).
            if (!IsAllowedLoopbackHost(request.Headers["Host"], _port))
            {
                await WritePlainErrorAsync(response, 403, "Forbidden: invalid Host header", ct).ConfigureAwait(false);
                return;
            }

            // 3. Validate Origin header when present (cross-origin browser request protection).
            var origin = request.Headers["Origin"];
            if (!string.IsNullOrWhiteSpace(origin) && !IsAllowedLoopbackOrigin(origin))
            {
                await WritePlainErrorAsync(response, 403, "Forbidden: cross-origin request rejected", ct).ConfigureAwait(false);
                return;
            }

            // 4. Enforce POST only (stateless Streamable HTTP request-response transport).
            if (!string.Equals(request.HttpMethod, "POST", StringComparison.Ordinal))
            {
                response.Headers["Allow"] = "POST";
                await WritePlainErrorAsync(response, 405, "Method Not Allowed", ct).ConfigureAwait(false);
                return;
            }

            // 5. Enforce application/json Content-Type.
            if (!IsJsonContentType(request.ContentType))
            {
                await WritePlainErrorAsync(response, 415, "Unsupported Media Type: expected application/json", ct).ConfigureAwait(false);
                return;
            }

            // 6. Enforce request body size limit (both declared Content-Length and streaming cap).
            if (request.ContentLength64 > _maxRequestBodyBytes)
            {
                await WritePlainErrorAsync(response, 413, "Payload Too Large", ct).ConfigureAwait(false);
                return;
            }

            var (bodyText, tooLarge) = await ReadBodyLimitedAsync(request.InputStream, _maxRequestBodyBytes, ct).ConfigureAwait(false);
            if (tooLarge)
            {
                await WritePlainErrorAsync(response, 413, "Payload Too Large", ct).ConfigureAwait(false);
                return;
            }

            // 7. Process JSON-RPC 2.0 message (supports single object and batch array).
            var result = await _processor.ProcessMessageAsync(bodyText, allowBatch: true, ct).ConfigureAwait(false);
            if (result.IsNotificationOnly || result.ResponseJson == null)
            {
                response.StatusCode = 202;
                response.ContentLength64 = 0;
                response.Close();
                return;
            }

            await WriteResponseAsync(response, 200, "application/json; charset=utf-8", result.ResponseJson, ct).ConfigureAwait(false);
        }

        internal static bool IsAllowedLoopbackHost(string? hostHeader, int expectedPort)
        {
            if (string.IsNullOrWhiteSpace(hostHeader))
            {
                return false;
            }

            var value = hostHeader.Trim();
            string host;
            string? portPart = null;

            if (value.StartsWith("[", StringComparison.Ordinal))
            {
                var closeIdx = value.IndexOf(']');
                if (closeIdx <= 1)
                {
                    return false;
                }

                host = value.Substring(1, closeIdx - 1);
                if (closeIdx + 1 < value.Length)
                {
                    if (value[closeIdx + 1] != ':')
                    {
                        return false;
                    }
                    portPart = value.Substring(closeIdx + 2);
                }
            }
            else
            {
                var colonIdx = value.IndexOf(':');
                if (colonIdx >= 0)
                {
                    if (value.IndexOf(':', colonIdx + 1) >= 0)
                    {
                        return false;
                    }
                    host = value.Substring(0, colonIdx);
                    portPart = value.Substring(colonIdx + 1);
                }
                else
                {
                    host = value;
                }
            }

            if (portPart != null)
            {
                if (!int.TryParse(portPart, out var parsedPort) || parsedPort != expectedPort)
                {
                    return false;
                }
            }

            return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsAllowedLoopbackOrigin(string? originHeader)
        {
            if (string.IsNullOrWhiteSpace(originHeader))
            {
                return true;
            }

            if (!Uri.TryCreate(originHeader.Trim(), UriKind.Absolute, out var uri))
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var host = uri.Host;
            return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "[::1]", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsJsonContentType(string? contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType))
            {
                return false;
            }

            var semiIdx = contentType.IndexOf(';');
            var mediaType = (semiIdx >= 0 ? contentType.Substring(0, semiIdx) : contentType).Trim();
            return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<(string Body, bool TooLarge)> ReadBodyLimitedAsync(
            Stream stream,
            long maxBytes,
            CancellationToken ct)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            long total = 0;

            while (true)
            {
                var read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > maxBytes)
                {
                    return (string.Empty, true);
                }

                ms.Write(buffer, 0, read);
            }

            return (Utf8NoBom.GetString(ms.ToArray()), false);
        }

        private static async Task WritePlainErrorAsync(
            HttpListenerResponse response,
            int statusCode,
            string message,
            CancellationToken ct)
        {
            var sanitized = McpErrorSanitizer.SanitizeMessage(message, "Request rejected");
            await WriteResponseAsync(response, statusCode, "text/plain; charset=utf-8", sanitized, ct).ConfigureAwait(false);
        }

        private static async Task WriteResponseAsync(
            HttpListenerResponse response,
            int statusCode,
            string contentType,
            string body,
            CancellationToken ct)
        {
            var bytes = Utf8NoBom.GetBytes(body);
            response.StatusCode = statusCode;
            response.ContentType = contentType;
            response.ContentEncoding = Utf8NoBom;
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            response.Close();
        }
    }
}
