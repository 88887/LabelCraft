using System;
using System.Collections.Generic;
using System.IO;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// Classifies and normalizes file drop payloads for opening .albl label templates.
    /// </summary>
    public static class TemplateFileDropService
    {
        public const string TemplateExtension = ".lcf";
        public const string LegacyTemplateExtension = ".albl";
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

        /// <summary>
        /// Returns true if the dropped path list contains at least one non-directory, valid .albl file path.
        /// </summary>
        public static bool HasTemplateFiles(
            IEnumerable<string>? rawPaths,
            Func<string, bool>? isDirectory = null)
        {
            return ExtractTemplateFiles(rawPaths, isDirectory).Count > 0;
        }

        /// <summary>
        /// Filters a file drop payload to ordered, deduplicated valid .albl file paths (case-insensitive extension),
        /// excluding directories, empty entries, and invalid paths.
        /// </summary>
        public static IReadOnlyList<string> ExtractTemplateFiles(
            IEnumerable<string>? rawPaths,
            Func<string, bool>? isDirectory = null)
        {
            if (rawPaths == null)
            {
                return Array.Empty<string>();
            }

            var directoryChecker = isDirectory ?? Directory.Exists;
            var results = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in rawPaths)
            {
                if (!TryNormalizeValidPath(raw, out var normalized))
                {
                    continue;
                }

                if (!HasTemplateExtension(normalized))
                {
                    continue;
                }

                if (SafeIsDirectory(normalized, directoryChecker))
                {
                    continue;
                }

                if (seen.Add(normalized))
                {
                    results.Add(normalized);
                }
            }

            return results;
        }

        public static bool HasTemplateExtension(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var trimmed = path.Trim();
            if (trimmed.EndsWith("\\", StringComparison.Ordinal) ||
                trimmed.EndsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                var ext = Path.GetExtension(trimmed);
                return LabelCraft.Core.Storage.TemplateFileExtensions.IsSupportedExtension(ext);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        public static bool TryNormalizeValidPath(string? path, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var trimmed = path.Trim();
            if (trimmed.IndexOfAny(InvalidPathChars) >= 0)
            {
                return false;
            }

            // Reject trailing directory separators for file paths.
            if (trimmed.EndsWith("\\", StringComparison.Ordinal) ||
                trimmed.EndsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            // Validate raw path segments BEFORE Path.GetFullPath collapses ".." segments
            // (e.g. "C:\bad|segment\..\valid.albl" must be rejected, not silently collapsed).
            if (HasInvalidPathSegments(trimmed))
            {
                return false;
            }

            try
            {
                var full = Path.GetFullPath(trimmed);
                var cleaned = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.IsNullOrWhiteSpace(cleaned))
                {
                    return false;
                }

                var fileName = Path.GetFileName(cleaned);
                if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(InvalidFileNameChars) >= 0)
                {
                    return false;
                }

                if (HasInvalidPathSegments(cleaned))
                {
                    return false;
                }

                normalized = cleaned;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasInvalidPathSegments(string path)
        {
            string root;
            try
            {
                root = Path.GetPathRoot(path) ?? string.Empty;
            }
            catch (Exception)
            {
                return true;
            }

            var relative = path.Length > root.Length ? path.Substring(root.Length) : string.Empty;
            if (string.IsNullOrEmpty(relative))
            {
                return false;
            }

            var segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in segments)
            {
                if (seg.IndexOfAny(InvalidFileNameChars) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        public static string NormalizePathForComparison(string? path)
        {
            return TryNormalizeValidPath(path, out var normalized) ? normalized : string.Empty;
        }

        public static bool PathsEqual(string? left, string? right)
        {
            if (!TryNormalizeValidPath(left, out var normLeft) ||
                !TryNormalizeValidPath(right, out var normRight))
            {
                return false;
            }

            return string.Equals(normLeft, normRight, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SafeIsDirectory(string path, Func<string, bool> directoryChecker)
        {
            try
            {
                return directoryChecker(path);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
