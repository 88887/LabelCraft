using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;

namespace AutoLabel.Mcp.Services
{
    public static class TemplateMergeHelper
    {
        internal static readonly JsonSerializerOptions ModelJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string ComputeDesignFingerprint(
            LabelTemplate template,
            IReadOnlyDictionary<string, byte[]>? assets)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var templateJson = JsonSerializer.Serialize(template, ModelJsonOptions);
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

        public static Guid ResolveTemplateId(LoadedTemplate loaded)
        {
            if (loaded.Manifest.TemplateId != Guid.Empty)
            {
                return loaded.Manifest.TemplateId;
            }

            return loaded.Template.TemplateId;
        }

        public static LabelTemplate CloneTemplate(LabelTemplate source)
        {
            var json = JsonSerializer.Serialize(source, ModelJsonOptions);
            return JsonSerializer.Deserialize<LabelTemplate>(json, ModelJsonOptions)
                ?? throw new InvalidOperationException("Failed to clone template.");
        }

        public static Dictionary<string, byte[]> CloneAssets(IReadOnlyDictionary<string, byte[]>? source)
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

        /// <summary>
        /// Prunes and preserves authoritative disk runtime state against the updated template fields,
        /// matching architecture.md §2.2 and DesignerTemplateSaveService.ReconcileRuntimeState.
        /// </summary>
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
                    .Where(f => f != null && f.SourceType == FieldSourceType.ManualInput && !string.IsNullOrEmpty(f.Id))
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
                    .Where(f => f != null && f.SourceType == FieldSourceType.SerialNumber && f.SerialRule != null && !string.IsNullOrEmpty(f.Id))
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

        public static void NormalizeIdsAndFieldNames(LabelTemplate template)
        {
            var usedFieldIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in template.Fields)
            {
                if (string.IsNullOrWhiteSpace(field.Id) || !usedFieldIds.Add(field.Id))
                {
                    field.Id = Guid.NewGuid().ToString("N");
                    usedFieldIds.Add(field.Id);
                }

                if (field.SourceType == FieldSourceType.ManualInput &&
                    string.IsNullOrWhiteSpace(field.SdkFieldName) &&
                    !string.IsNullOrWhiteSpace(field.DisplayName))
                {
                    field.SdkFieldName = field.DisplayName;
                }
            }

            var usedElementIds = new HashSet<string>(StringComparer.Ordinal);
            var usedNames = new HashSet<string>(
                template.Elements
                    .Where(e => !string.IsNullOrWhiteSpace(e.Name))
                    .Select(e => e.Name!),
                StringComparer.OrdinalIgnoreCase);

            foreach (var el in template.Elements)
            {
                if (string.IsNullOrWhiteSpace(el.Id) || !usedElementIds.Add(el.Id))
                {
                    el.Id = Guid.NewGuid().ToString("N");
                    usedElementIds.Add(el.Id);
                }

                if (string.IsNullOrWhiteSpace(el.Name))
                {
                    var prefix = el switch
                    {
                        TextElement => "文本",
                        BarcodeElement => "条码",
                        ImageElement => "图片",
                        LineElement => "分隔线",
                        RectElement => "形状",
                        _ => "对象"
                    };

                    var idx = 1;
                    while (usedNames.Contains($"{prefix} {idx}"))
                    {
                        idx++;
                    }
                    el.Name = $"{prefix} {idx}";
                    usedNames.Add(el.Name);
                }
            }
        }
    }
}
