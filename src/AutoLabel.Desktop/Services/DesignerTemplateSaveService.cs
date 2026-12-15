using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;

namespace AutoLabel.Desktop.Services
{
    internal static class DesignerTemplateSaveService
    {
        private static readonly JsonSerializerOptions CanonicalJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string ComputeDesignFingerprint(
            LabelTemplate template,
            IReadOnlyDictionary<string, byte[]>? assets)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var templateJson = JsonSerializer.Serialize(template, CanonicalJsonOptions);
            using var sha = SHA256.Create();
            using var ms = new MemoryStream();

            var tplBytes = Encoding.UTF8.GetBytes(templateJson);
            ms.Write(tplBytes, 0, tplBytes.Length);

            if (assets != null && assets.Count > 0)
            {
                foreach (var kv in assets.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var nameBytes = Encoding.UTF8.GetBytes("\nASSET:" + kv.Key.ToLowerInvariant() + ":");
                    ms.Write(nameBytes, 0, nameBytes.Length);
                    var content = kv.Value ?? Array.Empty<byte>();
                    var contentHash = sha.ComputeHash(content);
                    ms.Write(contentHash, 0, contentHash.Length);
                }
            }

            return Convert.ToHexString(sha.ComputeHash(ms.ToArray()));
        }

        public static bool AreSameTemplatePath(string? pathA, string? pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB))
            {
                return false;
            }

            return string.Equals(
                TryNormalizePathForComparison(pathA),
                TryNormalizePathForComparison(pathB),
                StringComparison.OrdinalIgnoreCase);
        }

        public static Guid ResolveTemplateId(LoadedTemplate loaded)
        {
            if (loaded.Manifest.TemplateId != Guid.Empty)
            {
                return loaded.Manifest.TemplateId;
            }

            return loaded.Template.TemplateId;
        }

        public static TemplateRuntimeState ReconcileRuntimeState(
            LabelTemplate targetTemplate,
            TemplateRuntimeState? authoritativeState)
        {
            var merged = new TemplateRuntimeState();
            if (targetTemplate == null || authoritativeState == null)
            {
                return merged;
            }

            var manualFieldIds = new HashSet<string>(
                targetTemplate.Fields
                    .Where(f => f.SourceType == FieldSourceType.ManualInput && !string.IsNullOrEmpty(f.Id))
                    .Select(f => f.Id),
                StringComparer.Ordinal);

            foreach (var kv in authoritativeState.LastManualValues)
            {
                if (manualFieldIds.Contains(kv.Key))
                {
                    merged.LastManualValues[kv.Key] = kv.Value ?? string.Empty;
                }
            }

            var serialFieldIds = new HashSet<string>(
                targetTemplate.Fields
                    .Where(f => f.SourceType == FieldSourceType.SerialNumber && f.SerialRule != null && !string.IsNullOrEmpty(f.Id))
                    .Select(f => f.Id),
                StringComparer.Ordinal);

            foreach (var kv in authoritativeState.SerialProgressMap)
            {
                if (serialFieldIds.Contains(kv.Key) && kv.Value != null)
                {
                    merged.SerialProgressMap[kv.Key] = new SerialProgress
                    {
                        LastUsedNumber = kv.Value.LastUsedNumber,
                        RulePrefixSnapshot = kv.Value.RulePrefixSnapshot ?? string.Empty,
                        RuleSuffixSnapshot = kv.Value.RuleSuffixSnapshot ?? string.Empty,
                        RuleDigitLengthSnapshot = kv.Value.RuleDigitLengthSnapshot,
                        RequiresManualConfirmation = kv.Value.RequiresManualConfirmation,
                        LastUsedDateLocal = kv.Value.LastUsedDateLocal
                    };
                }
            }

            return merged;
        }

        public static LoadedTemplate BuildMergedOverwritePayload(
            LoadedTemplate working,
            LoadedTemplate diskLoaded,
            string? expectedDesignFingerprint)
        {
            if (working == null) throw new ArgumentNullException(nameof(working));
            if (diskLoaded == null) throw new ArgumentNullException(nameof(diskLoaded));

            var expectedId = ResolveTemplateId(working);
            var diskId = ResolveTemplateId(diskLoaded);
            if (expectedId != Guid.Empty && diskId != expectedId)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.SerialStateWriteFailed,
                    "目标模板文件已被外部替换为其他模板，已阻止覆盖保存以防丢失进度；请重新打开模板或另存为新文件。");
            }

            if (!string.IsNullOrEmpty(expectedDesignFingerprint))
            {
                var diskDesignFingerprint = ComputeDesignFingerprint(diskLoaded.Template, diskLoaded.Assets);
                if (!string.Equals(diskDesignFingerprint, expectedDesignFingerprint, StringComparison.Ordinal))
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.SerialStateWriteFailed,
                        "目标模板文件已被外部修改，已阻止覆盖保存以防覆盖他人改动；请重新打开模板或另存为新文件。");
                }
            }

            var effectiveId = expectedId != Guid.Empty ? expectedId : (diskId != Guid.Empty ? diskId : Guid.NewGuid());
            var clonedTemplate = UndoRedoManager.CloneTemplate(working.Template);
            clonedTemplate.TemplateId = effectiveId;

            var mergedRuntime = ReconcileRuntimeState(clonedTemplate, diskLoaded.RuntimeState);
            var clonedAssets = CloneAssets(working.Assets);

            return new LoadedTemplate
            {
                Manifest = new TemplateManifest
                {
                    SchemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(clonedTemplate),
                    TemplateId = effectiveId,
                    CreatedAtUtc = diskLoaded.Manifest.CreatedAtUtc,
                    UpdatedAtUtc = DateTime.UtcNow
                },
                Template = clonedTemplate,
                RuntimeState = mergedRuntime,
                Assets = clonedAssets,
                PreviewPng = working.PreviewPng != null ? (byte[])working.PreviewPng.Clone() : null
            };
        }

        public static LoadedTemplate BuildIndependentSaveAsCopy(
            LoadedTemplate working,
            TemplateRuntimeState? authoritativeRuntimeState)
        {
            if (working == null) throw new ArgumentNullException(nameof(working));

            var newId = Guid.NewGuid();
            var clonedTemplate = UndoRedoManager.CloneTemplate(working.Template);
            clonedTemplate.TemplateId = newId;

            var reconciledRuntime = ReconcileRuntimeState(
                clonedTemplate,
                authoritativeRuntimeState ?? working.RuntimeState);

            return new LoadedTemplate
            {
                Manifest = new TemplateManifest
                {
                    SchemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(clonedTemplate),
                    TemplateId = newId,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                },
                Template = clonedTemplate,
                RuntimeState = reconciledRuntime,
                Assets = CloneAssets(working.Assets),
                PreviewPng = working.PreviewPng != null ? (byte[])working.PreviewPng.Clone() : null
            };
        }

        private static Dictionary<string, byte[]> CloneAssets(Dictionary<string, byte[]>? source)
        {
            var cloned = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (source == null)
            {
                return cloned;
            }

            foreach (var kv in source)
            {
                cloned[kv.Key] = kv.Value != null ? (byte[])kv.Value.Clone() : Array.Empty<byte>();
            }

            return cloned;
        }

        private static string TryNormalizePathForComparison(string path)
        {
            try
            {
                return CrossProcessTemplateLockProvider.NormalizeAndValidatePath(path);
            }
            catch
            {
                try
                {
                    return Path.GetFullPath(path);
                }
                catch
                {
                    return path.Trim();
                }
            }
        }
    }
}
