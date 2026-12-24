using System;
using System.Collections.Generic;
using System.IO;

namespace LabelCraft.Core.Storage
{
    /// <summary>
    /// REQ-BRD-02 (T4.6): Canonical template extension helpers (.lcf primary, .albl legacy compatible).
    /// </summary>
    public static class TemplateFileExtensions
    {
        public const string PrimaryExtension = ".lcf";
        public const string LegacyExtension = ".albl";

        public static readonly IReadOnlyList<string> SupportedExtensions = new[]
        {
            PrimaryExtension,
            LegacyExtension
        };

        public static bool IsSupportedExtension(string? extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
            {
                return false;
            }

            var trimmed = extension!.Trim();
            return string.Equals(trimmed, PrimaryExtension, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(trimmed, LegacyExtension, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSupportedTemplatePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            return IsSupportedExtension(Path.GetExtension(path!.Trim()));
        }

        public static string EnsurePrimaryExtension(string fileName)
        {
            var trimmed = (fileName ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return "template" + PrimaryExtension;
            }

            return IsSupportedTemplatePath(trimmed) ? trimmed : trimmed + PrimaryExtension;
        }

        /// <summary>
        /// Safely copies a legacy file from %LocalAppData%\AutoLabel to %LocalAppData%\LabelCraft once
        /// when the new target does not yet exist. Never modifies or deletes the legacy source file.
        /// Fails closed with LabelCraftException if the legacy source exists but migration fails,
        /// preventing silent fallback to empty defaults that could later overwrite and block migration.
        /// </summary>
        public static bool TryMigrateLegacyFileIfNeeded(string targetFilePath, string legacyFilePath)
        {
            if (string.IsNullOrWhiteSpace(targetFilePath) || string.IsNullOrWhiteSpace(legacyFilePath))
            {
                return false;
            }

            string targetFull;
            string legacyFull;
            try
            {
                targetFull = Path.GetFullPath(targetFilePath);
                legacyFull = Path.GetFullPath(legacyFilePath);
            }
            catch (Exception ex)
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.TemplateCorrupted,
                    "迁移旧版配置或数据文件失败（路径无效），已阻止使用空配置覆盖。",
                    innerException: ex);
            }

            if (string.Equals(targetFull, legacyFull, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (File.Exists(targetFull))
            {
                return false;
            }

            // Probe and open legacy source directly instead of relying on File.Exists(),
            // because File.Exists() silently returns false on UnauthorizedAccessException or I/O errors.
            FileStream src;
            try
            {
                src = new FileStream(legacyFull, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception ex)
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.TemplateCorrupted,
                    "无法读取旧版配置或数据文件，已阻止使用空配置覆盖。请检查本地应用数据目录权限或文件占用后重试。",
                    innerException: ex);
            }

            var targetDir = Path.GetDirectoryName(targetFull);
            string? tempPath = null;
            try
            {
                using (src)
                {
                    if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
                    {
                        Directory.CreateDirectory(targetDir);
                    }

                    tempPath = Path.Combine(
                        string.IsNullOrEmpty(targetDir) ? "." : targetDir,
                        $"{Path.GetFileName(targetFull)}.{Guid.NewGuid():N}.migrate.tmp");

                    using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        src.CopyTo(dst);
                        dst.Flush(flushToDisk: true);
                    }
                }

                if (!File.Exists(targetFull))
                {
                    File.Move(tempPath, targetFull);
                    return true;
                }

                File.Delete(tempPath);
                return false;
            }
            catch (Errors.LabelCraftException)
            {
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                }

                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.TemplateCorrupted,
                    "迁移旧版配置或数据文件失败，已阻止使用空配置覆盖。请检查本地应用数据目录权限后重试。",
                    innerException: ex);
            }
        }
    }
}
