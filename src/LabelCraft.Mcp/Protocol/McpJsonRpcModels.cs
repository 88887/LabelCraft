using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LabelCraft.Mcp.Protocol
{
    public static class JsonRpcErrorCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
    }

    public sealed class McpContentBlock
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "text";

        [JsonPropertyName("text")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Text { get; set; }

        [JsonPropertyName("data")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Data { get; set; }

        [JsonPropertyName("mimeType")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? MimeType { get; set; }

        public static McpContentBlock CreateText(string text) => new McpContentBlock
        {
            Type = "text",
            Text = text
        };

        public static McpContentBlock CreatePngImage(byte[] pngBytes) => new McpContentBlock
        {
            Type = "image",
            Data = System.Convert.ToBase64String(pngBytes),
            MimeType = "image/png"
        };
    }

    public sealed class McpToolCallResult
    {
        [JsonPropertyName("content")]
        public List<McpContentBlock> Content { get; set; } = new List<McpContentBlock>();

        [JsonPropertyName("isError")]
        public bool IsError { get; set; }
    }

    public sealed class McpToolDefinition
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("inputSchema")]
        public JsonElement InputSchema { get; set; }
    }
}
