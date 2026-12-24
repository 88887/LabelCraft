using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Mcp.Security;

namespace LabelCraft.Mcp.Protocol
{
    public readonly struct McpJsonRpcProcessResult
    {
        public McpJsonRpcProcessResult(string? responseJson, bool isNotificationOnly)
        {
            ResponseJson = responseJson;
            IsNotificationOnly = isNotificationOnly;
        }

        public string? ResponseJson { get; }
        public bool IsNotificationOnly { get; }
    }

    /// <summary>
    /// Transport-agnostic JSON-RPC 2.0 processor for MCP (shared by stdio and loopback Streamable HTTP transports).
    /// </summary>
    public sealed class McpJsonRpcProcessor
    {
        public static readonly IReadOnlyList<string> SupportedProtocolVersions = new[]
        {
            "2025-03-26",
            "2024-11-05"
        };

        public const string LatestProtocolVersion = "2025-03-26";
        public const string DefaultProtocolVersion = LatestProtocolVersion;

        private static readonly JsonSerializerOptions CompactJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly IMcpToolDispatcher _dispatcher;
        private readonly IDiagnosticLogger _logger;
        private readonly string _logCategory;

        public McpJsonRpcProcessor(
            IMcpToolDispatcher dispatcher,
            IDiagnosticLogger? logger = null,
            string logCategory = "McpProtocol")
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _logger = logger ?? new FileDiagnosticLogger();
            _logCategory = string.IsNullOrWhiteSpace(logCategory) ? "McpProtocol" : logCategory;
        }

        public async Task<McpJsonRpcProcessResult> ProcessMessageAsync(
            string payload,
            bool allowBatch,
            CancellationToken ct = default)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(payload);
            }
            catch (JsonException ex)
            {
                _logger.LogError(_logCategory, "JSON_RPC_PARSE_ERROR", "Received malformed JSON-RPC payload.", ex);
                return new McpJsonRpcProcessResult(
                    BuildErrorResponse(null, JsonRpcErrorCodes.ParseError, "Parse error"),
                    isNotificationOnly: false);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var response = await ProcessSingleObjectAsync(root, ct).ConfigureAwait(false);
                    return new McpJsonRpcProcessResult(response, isNotificationOnly: response == null);
                }

                if (allowBatch && root.ValueKind == JsonValueKind.Array)
                {
                    if (root.GetArrayLength() == 0)
                    {
                        return new McpJsonRpcProcessResult(
                            BuildErrorResponse(null, JsonRpcErrorCodes.InvalidRequest, "Invalid Request"),
                            isNotificationOnly: false);
                    }

                    var responses = new List<string>();
                    foreach (var item in root.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            responses.Add(BuildErrorResponse(null, JsonRpcErrorCodes.InvalidRequest, "Invalid Request"));
                            continue;
                        }

                        var resp = await ProcessSingleObjectAsync(item, ct).ConfigureAwait(false);
                        if (resp != null)
                        {
                            responses.Add(resp);
                        }
                    }

                    if (responses.Count == 0)
                    {
                        return new McpJsonRpcProcessResult(null, isNotificationOnly: true);
                    }

                    var sb = new StringBuilder();
                    sb.Append('[');
                    for (var i = 0; i < responses.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(responses[i]);
                    }
                    sb.Append(']');
                    return new McpJsonRpcProcessResult(sb.ToString(), isNotificationOnly: false);
                }

                return new McpJsonRpcProcessResult(
                    BuildErrorResponse(null, JsonRpcErrorCodes.InvalidRequest, "Invalid Request"),
                    isNotificationOnly: false);
            }
        }

        private async Task<string?> ProcessSingleObjectAsync(JsonElement root, CancellationToken ct)
        {
            var hasId = root.TryGetProperty("id", out var idElement);
            JsonElement? requestId = hasId ? idElement.Clone() : null;

            if (hasId &&
                idElement.ValueKind != JsonValueKind.String &&
                idElement.ValueKind != JsonValueKind.Number &&
                idElement.ValueKind != JsonValueKind.Null)
            {
                return BuildErrorResponse(null, JsonRpcErrorCodes.InvalidRequest, "Invalid Request");
            }

            if (!root.TryGetProperty("jsonrpc", out var jsonrpcProp) ||
                jsonrpcProp.ValueKind != JsonValueKind.String ||
                !string.Equals(jsonrpcProp.GetString(), "2.0", StringComparison.Ordinal))
            {
                return BuildErrorResponse(requestId, JsonRpcErrorCodes.InvalidRequest, "Invalid Request");
            }

            if (!root.TryGetProperty("method", out var methodProp) ||
                methodProp.ValueKind != JsonValueKind.String)
            {
                return BuildErrorResponse(requestId, JsonRpcErrorCodes.InvalidRequest, "Invalid Request");
            }

            var method = methodProp.GetString()!;
            JsonElement? paramsElement = null;
            if (root.TryGetProperty("params", out var p) && p.ValueKind != JsonValueKind.Undefined && p.ValueKind != JsonValueKind.Null)
            {
                paramsElement = p.Clone();
            }

            // JSON-RPC 2.0 notification: no "id" member => MUST NOT return a response.
            if (!hasId)
            {
                HandleNotification(method);
                return null;
            }

            try
            {
                return await HandleRequestAsync(requestId, method, paramsElement, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return BuildErrorResponse(requestId, JsonRpcErrorCodes.InternalError, "Request canceled");
            }
            catch (Exception ex)
            {
                _logger.LogError(_logCategory, LabelCraftErrorCode.InternalError.ToString(), $"Unhandled exception in MCP method {method}.", ex);
                return BuildErrorResponse(requestId, JsonRpcErrorCodes.InternalError, "Internal error");
            }
        }

        private void HandleNotification(string method)
        {
            if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal) ||
                string.Equals(method, "notifications/cancelled", StringComparison.Ordinal))
            {
                _logger.LogInfo(_logCategory, $"Received notification: {method}");
            }
            else
            {
                _logger.LogInfo(_logCategory, $"Ignored unknown notification: {method}");
            }
        }

        private async Task<string> HandleRequestAsync(
            JsonElement? id,
            string method,
            JsonElement? @params,
            CancellationToken ct)
        {
            switch (method)
            {
                case "initialize":
                {
                    if (!@params.HasValue ||
                        @params.Value.ValueKind != JsonValueKind.Object ||
                        !@params.Value.TryGetProperty("protocolVersion", out var pv) ||
                        pv.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(pv.GetString()))
                    {
                        return BuildErrorResponse(
                            id,
                            JsonRpcErrorCodes.InvalidParams,
                            "Invalid params: protocolVersion must be a non-empty string.");
                    }

                    var requestedVersion = pv.GetString()!.Trim();
                    var negotiatedVersion = IsSupportedProtocolVersion(requestedVersion)
                        ? requestedVersion
                        : LatestProtocolVersion;

                    var initResult = new
                    {
                        protocolVersion = negotiatedVersion,
                        capabilities = new
                        {
                            tools = new
                            {
                                listChanged = false
                            }
                        },
                        serverInfo = new
                        {
                            name = "LabelCraft.Mcp",
                            version = AppVersionInfo.ReadDisplayVersion(typeof(McpJsonRpcProcessor).Assembly)
                        }
                    };
                    return BuildSuccessResponse(id, initResult);
                }

                case "ping":
                    return BuildSuccessResponse(id, new { });

                case "tools/list":
                    return BuildSuccessResponse(id, new { tools = _dispatcher.ListTools() });

                case "tools/call":
                {
                    if (!@params.HasValue || @params.Value.ValueKind != JsonValueKind.Object)
                    {
                        return BuildErrorResponse(id, JsonRpcErrorCodes.InvalidParams, "Invalid params: expected object.");
                    }

                    if (!@params.Value.TryGetProperty("name", out var nameProp) ||
                        nameProp.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(nameProp.GetString()))
                    {
                        return BuildErrorResponse(id, JsonRpcErrorCodes.InvalidParams, "Invalid params: missing tool name.");
                    }

                    var toolName = nameProp.GetString()!;
                    if (!_dispatcher.HasTool(toolName))
                    {
                        return BuildErrorResponse(id, JsonRpcErrorCodes.InvalidParams, $"Unknown tool: {toolName}");
                    }

                    JsonElement? arguments = null;
                    if (@params.Value.TryGetProperty("arguments", out var argsProp) &&
                        argsProp.ValueKind != JsonValueKind.Undefined &&
                        argsProp.ValueKind != JsonValueKind.Null)
                    {
                        if (argsProp.ValueKind != JsonValueKind.Object)
                        {
                            return BuildErrorResponse(id, JsonRpcErrorCodes.InvalidParams, "Invalid params: arguments must be an object.");
                        }
                        arguments = argsProp.Clone();
                    }

                    var result = await _dispatcher.CallToolAsync(toolName, arguments, ct).ConfigureAwait(false);
                    return BuildSuccessResponse(id, result);
                }

                default:
                    return BuildErrorResponse(id, JsonRpcErrorCodes.MethodNotFound, $"Method not found: {method}");
            }
        }

        public static string BuildSuccessResponse(JsonElement? id, object result)
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", "2.0");
                WriteId(writer, id);
                writer.WritePropertyName("result");
                JsonSerializer.Serialize(writer, result, CompactJsonOptions);
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string BuildErrorResponse(JsonElement? id, int code, string message)
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", "2.0");
                WriteId(writer, id);
                writer.WritePropertyName("error");
                writer.WriteStartObject();
                writer.WriteNumber("code", code);
                writer.WriteString("message", McpErrorSanitizer.SanitizeMessage(message, "JSON-RPC error"));
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static bool IsSupportedProtocolVersion(string version)
        {
            for (var i = 0; i < SupportedProtocolVersions.Count; i++)
            {
                if (string.Equals(SupportedProtocolVersions[i], version, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static void WriteId(Utf8JsonWriter writer, JsonElement? id)
        {
            writer.WritePropertyName("id");
            if (!id.HasValue || id.Value.ValueKind == JsonValueKind.Null || id.Value.ValueKind == JsonValueKind.Undefined)
            {
                writer.WriteNullValue();
            }
            else
            {
                id.Value.WriteTo(writer);
            }
        }
    }
}
