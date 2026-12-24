using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Ai.Security;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;

namespace LabelCraft.Ai.Client
{
    public sealed class AiChatContentPart
    {
        public string Type { get; set; } = "text";
        public string? Text { get; set; }
        public string? ImageMimeType { get; set; }
        public byte[]? ImageBytes { get; set; }

        public static AiChatContentPart FromText(string text) => new AiChatContentPart
        {
            Type = "text",
            Text = text
        };

        public static AiChatContentPart FromImage(byte[] imageBytes, string mimeType = "image/png") => new AiChatContentPart
        {
            Type = "image_url",
            ImageMimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType,
            ImageBytes = imageBytes
        };
    }

    public sealed class AiChatMessage
    {
        public string Role { get; set; } = "user";
        public List<AiChatContentPart> Parts { get; set; } = new List<AiChatContentPart>();

        public static AiChatMessage TextMessage(string role, string text) => new AiChatMessage
        {
            Role = role,
            Parts = new List<AiChatContentPart> { AiChatContentPart.FromText(text) }
        };
    }

    public sealed class AiChatRequest
    {
        public List<AiChatMessage> Messages { get; set; } = new List<AiChatMessage>();
        public double Temperature { get; set; } = 0.2;
    }

    public sealed class AiChatResponse
    {
        public bool Succeeded { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string ErrorMessage { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    public interface IAiChatClient
    {
        Task<AiChatResponse> SendChatAsync(
            AiChatRequest request,
            AiAssistantSettings settings,
            CancellationToken ct = default);

        Task<Models.AiConnectionTestResult> TestConnectionAsync(
            AiAssistantSettings settings,
            CancellationToken ct = default);
    }

    public sealed class OpenAiCompatibleClient : IAiChatClient, IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly ISecretProtector _secretProtector;
        private readonly IDiagnosticLogger _logger;

        public OpenAiCompatibleClient(
            HttpMessageHandler? handler = null,
            ISecretProtector? secretProtector = null,
            IDiagnosticLogger? logger = null)
        {
            if (handler != null)
            {
                _httpClient = new HttpClient(handler, disposeHandler: false);
                _ownsHttpClient = true;
            }
            else
            {
                _httpClient = new HttpClient();
                _ownsHttpClient = true;
            }
            _httpClient.Timeout = Timeout.InfiniteTimeSpan;
            _secretProtector = secretProtector ?? DpapiSecretProtector.Instance;
            _logger = logger ?? NoOpDiagnosticLogger.Instance;
        }

        public static string BuildChatCompletionsUrl(string endpointUrl)
        {
            var trimmed = (endpointUrl ?? string.Empty).Trim().TrimEnd('/');
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed + "/chat/completions";
            }

            return trimmed + "/v1/chat/completions";
        }

        public async Task<AiChatResponse> SendChatAsync(
            AiChatRequest request,
            AiAssistantSettings settings,
            CancellationToken ct = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null || !settings.IsConfigured)
            {
                return new AiChatResponse
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InvalidArgument,
                    ErrorMessage = "AI 助手尚未配置接口地址或模型名称，请先在右上角设置中完成配置。"
                };
            }

            if (!_secretProtector.TryUnprotect(settings.ProtectedApiKey, out var apiKey))
            {
                _logger.LogError("AiClient", "INVALID_ARGUMENT", "Failed to decrypt stored AI API key via DPAPI CurrentUser.");
                return new AiChatResponse
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InvalidArgument,
                    ErrorMessage = "无法解密已保存的 AI API Key（可能由其他 Windows 用户保存或已损坏），请重新输入并保存。"
                };
            }

            var secrets = string.IsNullOrWhiteSpace(apiKey)
                ? Array.Empty<string>()
                : new[] { apiKey };

            var url = BuildChatCompletionsUrl(settings.EndpointUrl);
            var timeoutSec = AiAssistantSettings.IsValidTimeoutSeconds(settings.TimeoutSeconds)
                ? settings.TimeoutSeconds
                : AiAssistantSettings.DefaultTimeoutSeconds;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            try
            {
                var payloadJson = BuildRequestPayloadJson(settings.Model, request);
                using var httpReq = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
                };

                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }

                var hostForLog = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "<invalid>";
                _logger.LogInfo("AiClient", $"Sending chat completion request to host={hostForLog}, model={settings.Model}, messages={request.Messages.Count}.");

                using var response = await _httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var friendly = MapHttpError(response.StatusCode);
                    _logger.LogError("AiClient", "INTERNAL_ERROR", $"AI service returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
                    return new AiChatResponse
                    {
                        Succeeded = false,
                        ErrorCode = LabelCraftErrorCode.InternalError,
                        ErrorMessage = AiDiagnosticSanitizer.SanitizeText(friendly, "AI 服务返回错误响应。", secrets)
                    };
                }

                var content = ExtractAssistantContent(body);
                if (string.IsNullOrWhiteSpace(content))
                {
                    _logger.LogError("AiClient", "INTERNAL_ERROR", "AI service returned empty or unrecognized completion payload.");
                    return new AiChatResponse
                    {
                        Succeeded = false,
                        ErrorCode = LabelCraftErrorCode.InternalError,
                        ErrorMessage = "AI 服务返回内容为空或格式不符合 OpenAI-Compatible 协议。"
                    };
                }

                return new AiChatResponse
                {
                    Succeeded = true,
                    Content = content
                };
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.LogError("AiClient", "INTERNAL_ERROR", $"AI request timed out after {timeoutSec}s.");
                return new AiChatResponse
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InternalError,
                    ErrorMessage = $"AI 服务请求超时（{timeoutSec} 秒），请检查网络或调大超时时间。"
                };
            }
            catch (HttpRequestException ex)
            {
                var sanitized = AiDiagnosticSanitizer.SanitizeText(ex.Message, "无法连接到 AI 服务，请检查接口地址与网络连接。", secrets);
                _logger.LogError("AiClient", "INTERNAL_ERROR", $"AI HTTP transport error: {sanitized}");
                return new AiChatResponse
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InternalError,
                    ErrorMessage = "无法连接到 AI 服务（离线或接口不可达），常规标签设计与打印功能不受影响。"
                };
            }
            catch (Exception ex)
            {
                var sanitized = AiDiagnosticSanitizer.SanitizeText(ex.Message, "AI 请求发生异常。", secrets);
                _logger.LogError("AiClient", "INTERNAL_ERROR", $"Unexpected AI client error: {sanitized}");
                return new AiChatResponse
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InternalError,
                    ErrorMessage = "AI 服务调用失败，请检查配置或稍后重试。"
                };
            }
        }

        public async Task<Models.AiConnectionTestResult> TestConnectionAsync(
            AiAssistantSettings settings,
            CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            var probeRequest = new AiChatRequest
            {
                Temperature = 0.0,
                Messages = new List<AiChatMessage>
                {
                    AiChatMessage.TextMessage("user", "Reply with OK.")
                }
            };

            var resp = await SendChatAsync(probeRequest, settings, ct).ConfigureAwait(false);
            sw.Stop();

            return new Models.AiConnectionTestResult
            {
                Succeeded = resp.Succeeded,
                ErrorCode = resp.ErrorCode,
                LatencyMs = sw.ElapsedMilliseconds,
                Message = resp.Succeeded
                    ? $"连接成功（耗时 {sw.ElapsedMilliseconds} ms）。"
                    : resp.ErrorMessage
            };
        }

        private static string BuildRequestPayloadJson(string model, AiChatRequest request)
        {
            var messagesPayload = new List<object>(request.Messages.Count);
            foreach (var msg in request.Messages)
            {
                if (msg.Parts.Count == 1 && msg.Parts[0].Type == "text")
                {
                    messagesPayload.Add(new
                    {
                        role = msg.Role,
                        content = msg.Parts[0].Text ?? string.Empty
                    });
                }
                else
                {
                    var partsPayload = new List<object>(msg.Parts.Count);
                    foreach (var part in msg.Parts)
                    {
                        if (part.Type == "image_url" && part.ImageBytes != null && part.ImageBytes.Length > 0)
                        {
                            var mime = string.IsNullOrWhiteSpace(part.ImageMimeType) ? "image/png" : part.ImageMimeType;
                            var dataUrl = $"data:{mime};base64,{Convert.ToBase64String(part.ImageBytes)}";
                            partsPayload.Add(new
                            {
                                type = "image_url",
                                image_url = new { url = dataUrl }
                            });
                        }
                        else
                        {
                            partsPayload.Add(new
                            {
                                type = "text",
                                text = part.Text ?? string.Empty
                            });
                        }
                    }

                    messagesPayload.Add(new
                    {
                        role = msg.Role,
                        content = partsPayload
                    });
                }
            }

            var payload = new
            {
                model = model.Trim(),
                temperature = request.Temperature,
                stream = false,
                messages = messagesPayload
            };

            return JsonSerializer.Serialize(payload);
        }

        private static string? ExtractAssistantContent(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                    choices.ValueKind != JsonValueKind.Array ||
                    choices.GetArrayLength() == 0)
                {
                    return null;
                }

                var first = choices[0];
                if (!first.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                if (!message.TryGetProperty("content", out var contentProp))
                {
                    return null;
                }

                if (contentProp.ValueKind == JsonValueKind.String)
                {
                    return contentProp.GetString();
                }

                if (contentProp.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var item in contentProp.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object &&
                            item.TryGetProperty("text", out var textProp) &&
                            textProp.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(textProp.GetString());
                        }
                    }
                    return sb.ToString();
                }

                return null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string MapHttpError(HttpStatusCode statusCode) => statusCode switch
        {
            HttpStatusCode.Unauthorized => "AI 接口鉴权失败（HTTP 401），请检查 API Key 是否正确。",
            HttpStatusCode.Forbidden => "AI 接口拒绝访问（HTTP 403），请检查账号权限或网关策略。",
            HttpStatusCode.NotFound => "AI 接口地址或模型不存在（HTTP 404），请检查 Base URL 与模型名称。",
            (HttpStatusCode)429 => "AI 服务请求过于频繁或额度不足（HTTP 429），请稍后再试。",
            _ when (int)statusCode >= 500 => $"AI 服务端暂时不可用（HTTP {(int)statusCode}），请稍后重试。",
            _ => $"AI 服务返回错误状态（HTTP {(int)statusCode}）。"
        };

        public void Dispose()
        {
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }

        private sealed class NoOpDiagnosticLogger : IDiagnosticLogger
        {
            public static NoOpDiagnosticLogger Instance { get; } = new NoOpDiagnosticLogger();
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null) { }
        }
    }
}
