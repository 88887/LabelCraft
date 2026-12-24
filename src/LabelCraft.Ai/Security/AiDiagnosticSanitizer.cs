using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace LabelCraft.Ai.Security
{
    public static class AiDiagnosticSanitizer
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

        private static readonly Regex BearerRegex = new Regex(
            @"(?i)\bBearer\s+[A-Za-z0-9\-_\.~\+/]+=*",
            RegexOptions.Compiled);

        private static readonly Regex AuthHeaderRegex = new Regex(
            @"(?i)Authorization\s*[:=]\s*[^\r\n,;]+",
            RegexOptions.Compiled);

        private static readonly Regex SecretKeyRegex = new Regex(
            @"\b(sk-[A-Za-z0-9\-_]{8,}|api[_-]?key\s*[:=]\s*[^\s,;""']+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DataUriBase64Regex = new Regex(
            @"data:image/[a-zA-Z0-9\+\-\.]+;base64,[A-Za-z0-9\+/=]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string SanitizeText(
            string? input,
            string fallback = "AI 请求处理失败。",
            IReadOnlyCollection<string>? explicitSecrets = null,
            int maxLength = 500)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return fallback;
            }

            var text = input!.Replace('\r', ' ').Replace('\n', ' ').Trim();

            if (explicitSecrets != null)
            {
                foreach (var secret in explicitSecrets)
                {
                    if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4)
                    {
                        text = text.Replace(secret, "<redacted>", StringComparison.Ordinal);
                    }
                }
            }

            text = DataUriBase64Regex.Replace(text, "data:image/<redacted>");
            text = AuthHeaderRegex.Replace(text, "Authorization: <redacted>");
            text = BearerRegex.Replace(text, "Bearer <redacted>");
            text = SecretKeyRegex.Replace(text, "<redacted>");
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

            return cleaned.Length > maxLength ? cleaned.Substring(0, maxLength) : cleaned;
        }
    }
}
