using System;
using System.Collections.Generic;
using System.IO;

namespace LabelCraft.Desktop.Services
{
    public enum ShellCommandAction
    {
        LaunchApp = 0,
        RegisterShell = 1,
        UnregisterShell = 2
    }

    public sealed class ParsedCommandLine
    {
        public ShellCommandAction Action { get; init; } = ShellCommandAction.LaunchApp;
        public List<string> FilePaths { get; init; } = new List<string>();
        public List<string> RejectedArguments { get; init; } = new List<string>();
        public bool ExceededArgumentLimit { get; set; }
        public string? RequestedLanguage { get; set; }
    }

    /// <summary>
    /// 桌面端启动参数解析器（T2.23-b / T2.23-c）。
    /// </summary>
    public static class ShellCommandLineService
    {
        public const string RegisterShellFlag = "--register-shell";
        public const string UnregisterShellFlag = "--unregister-shell";
        public const string LanguageFlag = "--lang";
        public const int MaxArgumentCount = 32;
        public const int MaxPathLength = 4096;

        public static ParsedCommandLine Parse(string[]? args)
        {
            var result = new ParsedCommandLine();
            if (args == null || args.Length == 0)
            {
                return result;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < args.Length; i++)
            {
                var raw = args[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var trimmed = raw.Trim().Trim('"').Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }

                if (string.Equals(trimmed, RegisterShellFlag, StringComparison.OrdinalIgnoreCase))
                {
                    return new ParsedCommandLine { Action = ShellCommandAction.RegisterShell };
                }

                if (string.Equals(trimmed, UnregisterShellFlag, StringComparison.OrdinalIgnoreCase))
                {
                    return new ParsedCommandLine { Action = ShellCommandAction.UnregisterShell };
                }

                if (string.Equals(trimmed, LanguageFlag, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        var langCandidate = (args[++i] ?? string.Empty).Trim().Trim('"').Trim();
                        var normalizedLang = LabelCraft.Core.Localization.CoreLocalization.NormalizeLanguageCode(langCandidate);
                        if (normalizedLang != null)
                        {
                            result.RequestedLanguage = normalizedLang;
                        }
                    }
                    continue;
                }

                if (trimmed.StartsWith(LanguageFlag + "=", StringComparison.OrdinalIgnoreCase))
                {
                    var langCandidate = trimmed.Substring(LanguageFlag.Length + 1).Trim().Trim('"').Trim();
                    var normalizedLang = LabelCraft.Core.Localization.CoreLocalization.NormalizeLanguageCode(langCandidate);
                    if (normalizedLang != null)
                    {
                        result.RequestedLanguage = normalizedLang;
                    }
                    continue;
                }

                if (trimmed.StartsWith("--", StringComparison.Ordinal))
                {
                    continue;
                }

                if (result.FilePaths.Count + result.RejectedArguments.Count >= MaxArgumentCount)
                {
                    result.ExceededArgumentLimit = true;
                    break;
                }

                if (TryNormalizePath(trimmed, out var normalized))
                {
                    if (seen.Add(normalized))
                    {
                        result.FilePaths.Add(normalized);
                    }
                }
                else
                {
                    result.RejectedArguments.Add(trimmed);
                }
            }

            return result;
        }

        public static bool TryNormalizePath(string? rawPath, out string normalizedPath)
        {
            normalizedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return false;
            }

            var cleaned = rawPath.Trim().Trim('"').Trim();
            if (cleaned.Length == 0 || cleaned.Length > MaxPathLength)
            {
                return false;
            }

            foreach (var ch in cleaned)
            {
                if (char.IsControl(ch))
                {
                    return false;
                }
            }

            try
            {
                normalizedPath = Path.GetFullPath(cleaned);
                return !string.IsNullOrWhiteSpace(normalizedPath);
            }
            catch
            {
                return false;
            }
        }
    }
}
