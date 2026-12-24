using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Storage
{
    public sealed class LoadedTemplate
    {
        private static readonly HashSet<string> AllowedImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"
        };

        public TemplateManifest Manifest { get; set; } = new TemplateManifest();
        public LabelTemplate Template { get; set; } = new LabelTemplate();
        public TemplateRuntimeState RuntimeState { get; set; } = new TemplateRuntimeState();
        public Dictionary<string, byte[]> Assets { get; set; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public byte[]? PreviewPng { get; set; }

        /// <summary>
        /// Embeds image bytes deduplicated by SHA-256 content hash and returns the safe asset file name inside assets/.
        /// </summary>
        public string AddOrDeduplicateImageAsset(byte[] imageBytes, string fileExtension = ".png")
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "图片内容为空，无法嵌入模板。");
            }

            var normalizedExt = NormalizeAndValidateExtension(fileExtension);

            string hashHex;
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(imageBytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (var i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                hashHex = sb.ToString();
            }

            var fileName = $"sha256_{hashHex}{normalizedExt}";
            if (!Assets.ContainsKey(fileName))
            {
                var copy = new byte[imageBytes.Length];
                Buffer.BlockCopy(imageBytes, 0, copy, 0, imageBytes.Length);
                Assets[fileName] = copy;
            }

            return fileName;
        }

        internal static string NormalizeAndValidateExtension(string? fileExtension)
        {
            if (string.IsNullOrWhiteSpace(fileExtension))
            {
                return ".png";
            }

            var trimmed = fileExtension!.Trim();
            if (trimmed.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || trimmed.Contains(".."))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "不支持或非法的图片扩展名。");
            }

            var normalized = trimmed.StartsWith(".", StringComparison.Ordinal)
                ? trimmed.ToLowerInvariant()
                : "." + trimmed.ToLowerInvariant();

            if (!AllowedImageExtensions.Contains(normalized))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "不支持的图片扩展名，仅允许常见位图格式。");
            }

            return normalized;
        }

        public static void ValidateSafeAssetFileName(string assetFileName)
        {
            if (string.IsNullOrWhiteSpace(assetFileName) ||
                assetFileName.Contains("..") ||
                assetFileName.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0' }) >= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板包含非法的内嵌资源文件名。");
            }

            for (var i = 0; i < assetFileName.Length; i++)
            {
                if (char.IsControl(assetFileName[i]))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        "模板包含非法的内嵌资源文件名。");
                }
            }

            var dotIndex = assetFileName.LastIndexOf('.');
            if (dotIndex <= 0 || dotIndex == assetFileName.Length - 1)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板内嵌资源缺少合法的图片扩展名。");
            }

            var ext = assetFileName.Substring(dotIndex);
            if (!AllowedImageExtensions.Contains(ext))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板包含不被允许的资源文件扩展名。");
            }
        }
    }
}
