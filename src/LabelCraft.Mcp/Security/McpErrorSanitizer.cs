using System;
using System.Text;
using System.Text.RegularExpressions;
using LabelCraft.Core.Errors;

namespace LabelCraft.Mcp.Security
{
    public static class McpErrorSanitizer
    {
        private static readonly Regex DrivePathRegex = new Regex(
            @"[A-Za-z]:\\[^\s""'<>|，。；：、（）\(\)\[\]]+",
            RegexOptions.Compiled);

        private static readonly Regex UncPathRegex = new Regex(
            @"\\\\[^\s""'<>|，。；：、（）\(\)\[\]]+",
            RegexOptions.Compiled);

        private static readonly Regex StackFrameRegex = new Regex(
            @"\b(at|在)\s+[\w\.<>`]+\([^\)]*\)",
            RegexOptions.Compiled);

        public static string ToErrorCodeString(LabelCraftErrorCode code) =>
            LabelCraft.Core.Editing.TemplateEditingHelper.ToErrorCodeString(code);

        public static string SanitizeMessage(string? message, string fallback = "请求处理失败。")
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return fallback;
            }

            var text = message!.Replace('\r', ' ').Replace('\n', ' ').Trim();
            text = UncPathRegex.Replace(text, "<path>");
            text = DrivePathRegex.Replace(text, "<path>");
            text = StackFrameRegex.Replace(text, string.Empty);

            var sb = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                if (!char.IsControl(ch))
                {
                    sb.Append(ch);
                }
            }

            var cleaned = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return fallback;
            }

            return cleaned.Length > 500 ? cleaned.Substring(0, 500) : cleaned;
        }
    }
}
