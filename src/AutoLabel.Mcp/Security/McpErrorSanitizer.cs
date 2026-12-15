using System;
using System.Text;
using System.Text.RegularExpressions;
using AutoLabel.Core.Errors;

namespace AutoLabel.Mcp.Security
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

        public static string ToErrorCodeString(AutoLabelErrorCode code)
        {
            var name = code.ToString();
            if (string.IsNullOrEmpty(name))
            {
                return "INTERNAL_ERROR";
            }

            var sb = new StringBuilder(name.Length + 8);
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (char.IsUpper(c) && i > 0)
                {
                    var prev = name[i - 1];
                    var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                    if (char.IsLower(prev) || char.IsDigit(prev) || nextIsLower)
                    {
                        sb.Append('_');
                    }
                }
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }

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
