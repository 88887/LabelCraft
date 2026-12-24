using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;

namespace LabelCraft.Core.Editing
{
    public sealed class TemplateDiffSummary
    {
        public int AddedElements { get; set; }
        public int UpdatedElements { get; set; }
        public int RemovedElements { get; set; }
        public int AddedFields { get; set; }
        public int UpdatedFields { get; set; }
        public int RemovedFields { get; set; }
        public bool PageChanged { get; set; }
        public bool NameChanged { get; set; }
        public List<string> Items { get; set; } = new List<string>();
    }

    public static class TemplateEditingHelper
    {
        public static readonly JsonSerializerOptions ModelJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };

        public static readonly JsonSerializerOptions LenientInputJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            Converters = { new JsonStringEnumConverter() }
        };

        public static readonly JsonSerializerOptions InputJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly HashSet<string> PatchAllowedProperties = new HashSet<string>(
            new[] { "name", "page", "calibrationOffset", "layers", "upsertLayers", "removeLayerIds", "groups", "guides", "upsertFields", "removeFieldIds", "upsertElements", "patchElements", "removeElementIds" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> PatchPageAllowedProperties = new HashSet<string>(
            new[] { "labelWidthMm", "labelHeightMm", "columns", "columnGapMm", "rowGapMm" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> PatchCalibrationOffsetAllowedProperties = new HashSet<string>(
            new[] { "offsetXMm", "offsetYMm" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> CommonElementPatchProperties = new HashSet<string>(
            new[] { "id", "name", "xMm", "yMm", "widthMm", "heightMm", "zIndex", "rotation", "rotationAngleDeg", "anchorPoint", "layerId" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> TextElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[]
            {
                "fontFamily", "fontSizePt", "isBold", "isItalic", "alignment", "lineSpacing", "wordWrap", "text", "segments",
                "isUnderline", "isStrikethrough", "fontScaleXPercent", "letterSpacingMm", "invertColors",
                "verticalAlignment", "autoFitMode", "autoFitMinFontSizePt", "autoFitMinScaleXPercent",
                "borderEnabled", "borderWidthMm", "borderDashStyle", "borderCornerRadiusMm", "borderPaddingMm",
                "firstLineIndentMm", "leftIndentMm", "rightIndentMm", "paragraphSpacingMm", "overflowStrategy",
                "isVerticalText", "richTextEnabled", "arcText"
            }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> BarcodeElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "symbology", "showHumanReadableText", "hriPosition", "hriFontSizePt", "hriFontFamily", "xDimensionMm", "wideToNarrowRatio", "qrErrorCorrection", "textEncoding", "aztecErrorCorrectionPercent", "aztecLayers", "codabarStartChar", "codabarStopChar", "itfIncludeCheckDigit", "text", "segments" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> LineElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "strokeThicknessMm", "isHorizontal", "orientation" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> RectElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "strokeThicknessMm", "cornerRadiusMm", "shapeKind", "dashStyle", "isFilled", "innerRatio", "adjustRatio1", "adjustRatio2", "sides", "arcStartAngleDeg", "arcSweepAngleDeg", "arcClosure", "isDoubleArrow" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> ImageElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "keepAspectRatio", "assetFileName" }),
            StringComparer.Ordinal);

        public static string ToErrorCodeString(LabelCraftErrorCode code)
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

            var finalHash = sha.ComputeHash(ms.ToArray());
            return BitConverter.ToString(finalHash).Replace("-", string.Empty);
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
            if (source == null) throw new ArgumentNullException(nameof(source));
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
                    merged.SerialProgressMap[kv.Key] = kv.Value.Clone();
                }
            }

            return merged;
        }

        public static void NormalizeIdsAndFieldNames(LabelTemplate template)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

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

        public static void ApplyPatch(LabelTemplate target, JsonElement patch, bool allowUnmappedProperties = false)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (patch.ValueKind != JsonValueKind.Object)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch 必须为 JSON 对象。");
            }

            if (!allowUnmappedProperties)
            {
                ValidateAllowedProperties(patch, PatchAllowedProperties, "patch");
            }

            var jsonOpts = allowUnmappedProperties ? LenientInputJsonOptions : InputJsonOptions;
            var touched = false;

            if (TryGetPropertyCaseInsensitive(patch, "name", out var nameProp))
            {
                if (nameProp.ValueKind != JsonValueKind.String)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.name 必须为字符串。");
                }
                target.Name = nameProp.GetString() ?? string.Empty;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "page", out var pageProp))
            {
                if (pageProp.ValueKind != JsonValueKind.Object)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.page 必须为对象。");
                }
                ValidateAllowedProperties(pageProp, PatchPageAllowedProperties, "patch.page");
                if (TryGetDouble(pageProp, "labelWidthMm", out var lw)) target.Page.LabelWidthMm = lw;
                if (TryGetDouble(pageProp, "labelHeightMm", out var lh)) target.Page.LabelHeightMm = lh;
                if (TryGetInt(pageProp, "columns", out var cols)) target.Page.Columns = cols;
                if (TryGetDouble(pageProp, "columnGapMm", out var cg)) target.Page.ColumnGapMm = cg;
                if (TryGetDouble(pageProp, "rowGapMm", out var rg)) target.Page.RowGapMm = rg;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "calibrationOffset", out var offProp))
            {
                if (offProp.ValueKind != JsonValueKind.Object)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.calibrationOffset 必须为对象。");
                }
                ValidateAllowedProperties(offProp, PatchCalibrationOffsetAllowedProperties, "patch.calibrationOffset");
                if (TryGetDouble(offProp, "offsetXMm", out var ox)) target.CalibrationOffset.OffsetXMm = ox;
                if (TryGetDouble(offProp, "offsetYMm", out var oy)) target.CalibrationOffset.OffsetYMm = oy;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "layers", out var layersProp))
            {
                if (layersProp.ValueKind == JsonValueKind.Null)
                {
                    target.Layers = null;
                }
                else if (layersProp.ValueKind == JsonValueKind.Array)
                {
                    List<LabelLayer>? layers;
                    try
                    {
                        layers = JsonSerializer.Deserialize<List<LabelLayer>>(layersProp.GetRawText(), jsonOpts);
                    }
                    catch (JsonException ex)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"patch.layers 包含未知属性或非法图层字段类型（{ex.Path}）。");
                    }
                    if (layers == null || layers.Any(l => l == null))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.layers 包含空项。");
                    }
                    target.Layers = layers;
                }
                else
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.layers 必须为数组或 null。");
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeLayerIds", out var remLayersProp))
            {
                var ids = DeserializeStringList(remLayersProp, "patch.removeLayerIds");
                var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
                target.Layers?.RemoveAll(l => l != null && idSet.Contains(l.Id));
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertLayers", out var upsertLayersProp))
            {
                if (upsertLayersProp.ValueKind != JsonValueKind.Array)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertLayers 必须为数组。");
                }
                List<LabelLayer>? layers;
                try
                {
                    layers = JsonSerializer.Deserialize<List<LabelLayer>>(upsertLayersProp.GetRawText(), jsonOpts);
                }
                catch (JsonException ex)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"patch.upsertLayers 包含未知属性或非法图层字段类型（{ex.Path}）。");
                }
                if (layers == null || layers.Any(l => l == null))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertLayers 包含空项。");
                }

                target.Layers ??= new List<LabelLayer> { LabelLayer.CreateImplicitDefault() };
                foreach (var layer in layers)
                {
                    var idx = string.IsNullOrWhiteSpace(layer.Id)
                        ? -1
                        : target.Layers.FindIndex(l => l != null && string.Equals(l.Id, layer.Id, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        target.Layers[idx] = layer;
                    }
                    else
                    {
                        target.Layers.Add(layer);
                    }
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "groups", out var groupsProp))
            {
                if (groupsProp.ValueKind == JsonValueKind.Null)
                {
                    target.Groups = null;
                }
                else if (groupsProp.ValueKind == JsonValueKind.Array)
                {
                    List<ElementGroup>? parsedGroups;
                    try
                    {
                        parsedGroups = JsonSerializer.Deserialize<List<ElementGroup>>(groupsProp.GetRawText(), jsonOpts);
                    }
                    catch (JsonException ex)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"patch.groups 包含未知属性或非法字段类型（{ex.Path}）。");
                    }
                    target.Groups = parsedGroups != null && parsedGroups.Count > 0 ? parsedGroups : null;
                }
                else
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.groups 必须为数组或 null。");
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "guides", out var guidesProp))
            {
                if (guidesProp.ValueKind == JsonValueKind.Null)
                {
                    target.Guides = null;
                }
                else if (guidesProp.ValueKind == JsonValueKind.Array)
                {
                    List<CanvasGuide>? parsedGuides;
                    try
                    {
                        parsedGuides = JsonSerializer.Deserialize<List<CanvasGuide>>(guidesProp.GetRawText(), jsonOpts);
                    }
                    catch (JsonException ex)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"patch.guides 包含未知属性或非法字段类型（{ex.Path}）。");
                    }
                    target.Guides = parsedGuides != null && parsedGuides.Count > 0 ? parsedGuides : null;
                }
                else
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.guides 必须为数组或 null。");
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeFieldIds", out var remFieldsProp))
            {
                var ids = DeserializeStringList(remFieldsProp, "patch.removeFieldIds");
                var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
                target.Fields.RemoveAll(f => idSet.Contains(f.Id));
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertFields", out var upsertFieldsProp))
            {
                if (upsertFieldsProp.ValueKind != JsonValueKind.Array)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertFields 必须为数组。");
                }
                List<TemplateField>? fields;
                try
                {
                    fields = JsonSerializer.Deserialize<List<TemplateField>>(upsertFieldsProp.GetRawText(), jsonOpts);
                }
                catch (JsonException ex)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"patch.upsertFields 包含未知属性或非法字段类型（{ex.Path}）。");
                }
                if (fields == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "无法解析 patch.upsertFields。");
                }

                foreach (var field in fields)
                {
                    if (field == null)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertFields 包含空项。");
                    }
                    var idx = string.IsNullOrWhiteSpace(field.Id)
                        ? -1
                        : target.Fields.FindIndex(f => string.Equals(f.Id, field.Id, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        target.Fields[idx] = field;
                    }
                    else
                    {
                        target.Fields.Add(field);
                    }
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeElementIds", out var remElProp))
            {
                var ids = DeserializeStringList(remElProp, "patch.removeElementIds");
                var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
                target.Elements.RemoveAll(e => idSet.Contains(e.Id));
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertElements", out var upsertElProp))
            {
                if (upsertElProp.ValueKind != JsonValueKind.Array)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertElements 必须为数组。");
                }
                List<LabelElement>? elements;
                try
                {
                    elements = JsonSerializer.Deserialize<List<LabelElement>>(upsertElProp.GetRawText(), jsonOpts);
                }
                catch (JsonException ex)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"patch.upsertElements 包含未知属性或非法字段类型（{ex.Path}）。");
                }
                catch (NotSupportedException)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertElements 中的元素缺少有效的 type 类型标识（text/barcode/image/line/rect）。");
                }
                if (elements == null || elements.Any(e => e == null))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertElements 包含空项。");
                }

                foreach (var el in elements)
                {
                    var idx = string.IsNullOrWhiteSpace(el.Id)
                        ? -1
                        : target.Elements.FindIndex(e => string.Equals(e.Id, el.Id, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        target.Elements[idx] = el;
                    }
                    else
                    {
                        target.Elements.Add(el);
                    }
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "patchElements", out var patchElProp))
            {
                if (patchElProp.ValueKind != JsonValueKind.Array)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.patchElements 必须为数组。");
                }

                foreach (var item in patchElProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.patchElements 的每一项必须为对象。");
                    }

                    if (!TryGetPropertyCaseInsensitive(item, "id", out var idProp) ||
                        idProp.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(idProp.GetString()))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.patchElements 的每一项必须包含非空 id。");
                    }

                    var id = idProp.GetString()!;
                    var existing = target.Elements.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
                    if (existing == null)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"未找到要修改的画布元素：{id}。", elementId: id);
                    }

                    ApplyElementPatch(existing, item);
                }
                touched = true;
            }

            if (!touched)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch 未包含任何可识别的增量修改项。");
            }
        }

        public static TemplateDiffSummary BuildTemplateDiffSummary(LabelTemplate? before, LabelTemplate after)
        {
            if (after == null) throw new ArgumentNullException(nameof(after));

            var summary = new TemplateDiffSummary();
            if (before == null)
            {
                summary.NameChanged = !string.IsNullOrWhiteSpace(after.Name);
                summary.PageChanged = true;
                summary.AddedFields = after.Fields.Count;
                summary.AddedElements = after.Elements.Count;
                summary.Items.Add($"新建模板「{after.Name}」（{after.Page.LabelWidthMm:0.##}×{after.Page.LabelHeightMm:0.##} mm）");
                foreach (var field in after.Fields)
                {
                    summary.Items.Add($"新增数据源：{DescribeField(field)}（{field.SourceType}）");
                }
                foreach (var el in after.Elements)
                {
                    summary.Items.Add($"新增元素：{DescribeElement(el)}");
                }
                return summary;
            }

            if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
            {
                summary.NameChanged = true;
                summary.Items.Add($"模板名称：{before.Name} → {after.Name}");
            }

            if (Math.Abs(before.Page.LabelWidthMm - after.Page.LabelWidthMm) > 0.001 ||
                Math.Abs(before.Page.LabelHeightMm - after.Page.LabelHeightMm) > 0.001 ||
                before.Page.Columns != after.Page.Columns)
            {
                summary.PageChanged = true;
                summary.Items.Add($"页面规格：{before.Page.LabelWidthMm:0.##}×{before.Page.LabelHeightMm:0.##} mm（{before.Page.Columns}列）→ {after.Page.LabelWidthMm:0.##}×{after.Page.LabelHeightMm:0.##} mm（{after.Page.Columns}列）");
            }

            var beforeFields = before.Fields.ToDictionary(f => f.Id, StringComparer.Ordinal);
            var afterFields = after.Fields.ToDictionary(f => f.Id, StringComparer.Ordinal);

            foreach (var kv in afterFields)
            {
                if (!beforeFields.TryGetValue(kv.Key, out var oldField))
                {
                    summary.AddedFields++;
                    summary.Items.Add($"新增数据源：{DescribeField(kv.Value)}（{kv.Value.SourceType}）");
                }
                else
                {
                    var oldJson = JsonSerializer.Serialize(oldField, ModelJsonOptions);
                    var newJson = JsonSerializer.Serialize(kv.Value, ModelJsonOptions);
                    if (!string.Equals(oldJson, newJson, StringComparison.Ordinal))
                    {
                        summary.UpdatedFields++;
                        summary.Items.Add($"修改数据源：{kv.Value.DisplayName}");
                    }
                }
            }

            foreach (var kv in beforeFields)
            {
                if (!afterFields.ContainsKey(kv.Key))
                {
                    summary.RemovedFields++;
                    summary.Items.Add($"删除数据源：{kv.Value.DisplayName}");
                }
            }

            var beforeElements = before.Elements.ToDictionary(e => e.Id, StringComparer.Ordinal);
            var afterElements = after.Elements.ToDictionary(e => e.Id, StringComparer.Ordinal);

            foreach (var kv in afterElements)
            {
                if (!beforeElements.TryGetValue(kv.Key, out var oldEl))
                {
                    summary.AddedElements++;
                    summary.Items.Add($"新增元素：{DescribeElement(kv.Value)}");
                }
                else
                {
                    var oldJson = JsonSerializer.Serialize(oldEl, ModelJsonOptions);
                    var newJson = JsonSerializer.Serialize(kv.Value, ModelJsonOptions);
                    if (!string.Equals(oldJson, newJson, StringComparison.Ordinal))
                    {
                        summary.UpdatedElements++;
                        summary.Items.Add($"修改元素：{DescribeElement(kv.Value)}");
                    }
                }
            }

            foreach (var kv in beforeElements)
            {
                if (!afterElements.ContainsKey(kv.Key))
                {
                    summary.RemovedElements++;
                    summary.Items.Add($"删除元素：{DescribeElement(kv.Value)}");
                }
            }

            if (summary.Items.Count == 0)
            {
                summary.Items.Add("未检测到结构变更。");
            }

            return summary;
        }

        private static string DescribeField(TemplateField field)
        {
            if (field == null) return "未命名字段";
            if (!string.IsNullOrWhiteSpace(field.DisplayName)) return field.DisplayName!.Trim();
            if (!string.IsNullOrWhiteSpace(field.SdkFieldName)) return field.SdkFieldName!.Trim();
            if (!string.IsNullOrWhiteSpace(field.Id)) return field.Id!.Trim();
            return "未命名字段";
        }

        private static string DescribeElement(LabelElement el)
        {
            var typeLabel = el switch
            {
                TextElement => "文本",
                BarcodeElement bc => $"条码({bc.Symbology})",
                ImageElement => "图片",
                LineElement => "分隔线",
                RectElement rect => $"形状({rect.ShapeKind})",
                _ => "对象"
            };
            var name = string.IsNullOrWhiteSpace(el.Name) ? el.Id : el.Name;
            return $"{name} [{typeLabel}]";
        }

        private static void ApplyElementPatch(LabelElement el, JsonElement patch)
        {
            var allowed = el switch
            {
                TextElement => TextElementPatchProperties,
                BarcodeElement => BarcodeElementPatchProperties,
                LineElement => LineElementPatchProperties,
                RectElement => RectElementPatchProperties,
                ImageElement => ImageElementPatchProperties,
                _ => CommonElementPatchProperties
            };
            ValidateAllowedProperties(patch, allowed, $"patch.patchElements[{el.Id}]");

            if (TryGetString(patch, "name", out var name)) el.Name = name;
            if (TryGetDouble(patch, "xMm", out var x)) el.XMm = x;
            if (TryGetDouble(patch, "yMm", out var y)) el.YMm = y;
            if (TryGetDouble(patch, "widthMm", out var w)) el.WidthMm = w;
            if (TryGetDouble(patch, "heightMm", out var h)) el.HeightMm = h;
            if (TryGetInt(patch, "zIndex", out var z)) el.ZIndex = z;
            if (TryGetEnum<RotationDegrees>(patch, "rotation", out var rot))
            {
                el.Rotation = rot;
                el.RotationAngleDeg = null;
            }
            if (TryGetPropertyCaseInsensitive(patch, "rotationAngleDeg", out var rotDegProp))
            {
                if (rotDegProp.ValueKind == JsonValueKind.Null)
                {
                    el.RotationAngleDeg = null;
                }
                else if (rotDegProp.ValueKind == JsonValueKind.Number && rotDegProp.TryGetDouble(out var deg))
                {
                    if (!CanvasGeometryHelper.IsFinite(deg) || deg < 0.0 || deg >= 360.0)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"元素 {el.Id} 的 rotationAngleDeg 必须在 [0, 360) 范围内。");
                    }
                    CanvasGeometryHelper.SetRotationAngle(el, deg);
                }
                else
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"元素 {el.Id} 的 rotationAngleDeg 必须为数字或 null。");
                }
            }
            if (TryGetEnum<ElementAnchorPoint>(patch, "anchorPoint", out var anchor))
            {
                el.AnchorPoint = anchor;
            }
            if (TryGetPropertyCaseInsensitive(patch, "layerId", out var layerIdProp))
            {
                if (layerIdProp.ValueKind == JsonValueKind.Null)
                {
                    el.LayerId = null;
                }
                else if (layerIdProp.ValueKind == JsonValueKind.String)
                {
                    el.LayerId = layerIdProp.GetString();
                }
                else
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"元素 {el.Id} 的 layerId 必须为字符串或 null。", elementId: el.Id);
                }
            }

            switch (el)
            {
                case TextElement textEl:
                    if (TryGetString(patch, "fontFamily", out var ff)) textEl.FontFamily = ff;
                    if (TryGetDouble(patch, "fontSizePt", out var fs)) textEl.FontSizePt = fs;
                    if (TryGetBool(patch, "isBold", out var bold)) textEl.IsBold = bold;
                    if (TryGetBool(patch, "isItalic", out var italic)) textEl.IsItalic = italic;
                    if (TryGetEnum<TextAlignment>(patch, "alignment", out var align)) textEl.Alignment = align;
                    if (TryGetDouble(patch, "lineSpacing", out var ls)) textEl.LineSpacing = ls;
                    if (TryGetBool(patch, "wordWrap", out var wrap)) textEl.WordWrap = wrap;
                    if (TryGetBool(patch, "isUnderline", out var isUnderline)) textEl.IsUnderline = isUnderline;
                    if (TryGetBool(patch, "isStrikethrough", out var isStrike)) textEl.IsStrikethrough = isStrike;
                    if (TryGetDouble(patch, "fontScaleXPercent", out var scaleX)) textEl.FontScaleXPercent = scaleX;
                    if (TryGetDouble(patch, "letterSpacingMm", out var letterSp)) textEl.LetterSpacingMm = letterSp;
                    if (TryGetBool(patch, "invertColors", out var invert)) textEl.InvertColors = invert;
                    if (TryGetEnum<TextVerticalAlignment>(patch, "verticalAlignment", out var vAlign)) textEl.VerticalAlignment = vAlign;
                    if (TryGetEnum<TextAutoFitMode>(patch, "autoFitMode", out var autoFit)) textEl.AutoFitMode = autoFit;
                    if (TryGetNullableDouble(patch, "autoFitMinFontSizePt", out var minPt)) textEl.AutoFitMinFontSizePt = minPt;
                    if (TryGetNullableDouble(patch, "autoFitMinScaleXPercent", out var minScaleX)) textEl.AutoFitMinScaleXPercent = minScaleX;
                    if (TryGetBool(patch, "borderEnabled", out var bEn)) textEl.BorderEnabled = bEn;
                    if (TryGetDouble(patch, "borderWidthMm", out var bW)) textEl.BorderWidthMm = bW;
                    if (TryGetEnum<ShapeDashStyle>(patch, "borderDashStyle", out var bDash)) textEl.BorderDashStyle = bDash;
                    if (TryGetDouble(patch, "borderCornerRadiusMm", out var bRad)) textEl.BorderCornerRadiusMm = bRad;
                    if (TryGetDouble(patch, "borderPaddingMm", out var bPad)) textEl.BorderPaddingMm = bPad;
                    if (TryGetString(patch, "text", out var literalText))
                    {
                        textEl.Segments = new List<DataSegment> { DataSegment.Fixed(literalText) };
                    }
                    if (TryGetPropertyCaseInsensitive(patch, "segments", out var textSegs))
                    {
                        textEl.Segments = DeserializeSegments(textSegs);
                    }
                    break;

                case BarcodeElement bcEl:
                    if (TryGetEnum<BarcodeSymbology>(patch, "symbology", out var sym)) bcEl.Symbology = sym;
                    if (TryGetBool(patch, "showHumanReadableText", out var showHri)) bcEl.ShowHumanReadableText = showHri;
                    if (TryGetEnum<HriPosition>(patch, "hriPosition", out var hriPos)) bcEl.HriPosition = hriPos;
                    if (TryGetDouble(patch, "hriFontSizePt", out var hriFs)) bcEl.HriFontSizePt = hriFs;
                    if (TryGetString(patch, "hriFontFamily", out var hriFf)) bcEl.HriFontFamily = hriFf;
                    if (TryGetNullableDouble(patch, "xDimensionMm", out var xDim)) bcEl.XDimensionMm = xDim;
                    if (TryGetNullableDouble(patch, "wideToNarrowRatio", out var ratio)) bcEl.WideToNarrowRatio = ratio;
                    if (TryGetEnum<QrErrorCorrectionLevel>(patch, "qrErrorCorrection", out var qrEc)) bcEl.QrErrorCorrection = qrEc;
                    if (TryGetEnum<BarcodeTextEncoding>(patch, "textEncoding", out var enc)) bcEl.TextEncoding = enc;
                    if (TryGetInt(patch, "aztecErrorCorrectionPercent", out var azEc)) bcEl.AztecErrorCorrectionPercent = azEc;
                    if (TryGetPropertyCaseInsensitive(patch, "aztecLayers", out var azLayersProp))
                    {
                        if (azLayersProp.ValueKind == JsonValueKind.Null)
                        {
                            bcEl.AztecLayers = null;
                        }
                        else if (azLayersProp.ValueKind == JsonValueKind.Number && azLayersProp.TryGetInt32(out var azLayers))
                        {
                            bcEl.AztecLayers = azLayers;
                        }
                        else
                        {
                            throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"元素 {el.Id} 的 aztecLayers 必须为整数或 null。", elementId: el.Id);
                        }
                    }
                    if (TryGetString(patch, "codabarStartChar", out var cbStart)) bcEl.CodabarStartCharSerialized = cbStart;
                    if (TryGetString(patch, "codabarStopChar", out var cbStop)) bcEl.CodabarStopCharSerialized = cbStop;
                    if (TryGetBool(patch, "itfIncludeCheckDigit", out var itfCheck)) bcEl.ItfIncludeCheckDigit = itfCheck;
                    if (TryGetString(patch, "text", out var bcLiteral))
                    {
                        bcEl.Segments = new List<DataSegment> { DataSegment.Fixed(bcLiteral) };
                    }
                    if (TryGetPropertyCaseInsensitive(patch, "segments", out var bcSegs))
                    {
                        bcEl.Segments = DeserializeSegments(bcSegs);
                    }
                    break;

                case LineElement lineEl:
                    if (TryGetDouble(patch, "strokeThicknessMm", out var lStroke)) lineEl.StrokeThicknessMm = lStroke;
                    var hasExplicitOrientation = TryGetPropertyCaseInsensitive(patch, "orientation", out var orientationProp);
                    if (hasExplicitOrientation)
                    {
                        if (orientationProp.ValueKind == JsonValueKind.Null)
                        {
                            lineEl.Orientation = null;
                        }
                        else if (TryGetEnum<LineOrientation>(patch, "orientation", out var lineOrient) &&
                                 Enum.IsDefined(typeof(LineOrientation), lineOrient))
                        {
                            lineEl.SetOrientation(lineOrient);
                        }
                        else
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.InvalidArgument,
                                "patchElements 中的分隔线 orientation 枚举值无效（允许值：Horizontal/Vertical/DiagonalTopLeftToBottomRight/DiagonalBottomLeftToTopRight）。");
                        }
                    }
                    else if (TryGetBool(patch, "isHorizontal", out var isHoriz))
                    {
                        lineEl.SetOrientation(isHoriz ? LineOrientation.Horizontal : LineOrientation.Vertical);
                    }
                    break;

                case RectElement rectEl:
                    if (TryGetDouble(patch, "strokeThicknessMm", out var rStroke)) rectEl.StrokeThicknessMm = rStroke;
                    if (TryGetDouble(patch, "cornerRadiusMm", out var radius)) rectEl.CornerRadiusMm = radius;
                    if (TryGetEnum<ShapeKind>(patch, "shapeKind", out var kind)) rectEl.ShapeKind = kind;
                    if (TryGetEnum<ShapeDashStyle>(patch, "dashStyle", out var dash)) rectEl.DashStyle = dash;
                    if (TryGetBool(patch, "isFilled", out var filled)) rectEl.IsFilled = filled;
                    if (TryGetNullableDouble(patch, "innerRatio", out var inner)) rectEl.InnerRatio = inner;
                    if (TryGetNullableDouble(patch, "adjustRatio1", out var adj1)) rectEl.AdjustRatio1 = adj1;
                    if (TryGetNullableDouble(patch, "adjustRatio2", out var adj2)) rectEl.AdjustRatio2 = adj2;
                    if (TryGetNullableInt(patch, "sides", out var sides)) rectEl.Sides = sides;
                    if (TryGetNullableDouble(patch, "arcStartAngleDeg", out var arcStart)) rectEl.ArcStartAngleDeg = arcStart;
                    if (TryGetNullableDouble(patch, "arcSweepAngleDeg", out var arcSweep)) rectEl.ArcSweepAngleDeg = arcSweep;
                    if (TryGetEnum<ShapeArcClosure>(patch, "arcClosure", out var closure)) rectEl.ArcClosure = closure;
                    if (TryGetBool(patch, "isDoubleArrow", out var dblArrow)) rectEl.IsDoubleArrow = dblArrow;
                    break;

                case ImageElement imgEl:
                    if (TryGetBool(patch, "keepAspectRatio", out var keepAspect)) imgEl.KeepAspectRatio = keepAspect;
                    if (TryGetString(patch, "assetFileName", out var assetFileName)) imgEl.AssetFileName = assetFileName;
                    break;
            }
        }

        private static List<DataSegment> DeserializeSegments(JsonElement segProp)
        {
            if (segProp.ValueKind != JsonValueKind.Array)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "segments 必须为数组。");
            }
            var segments = JsonSerializer.Deserialize<List<DataSegment>>(segProp.GetRawText(), InputJsonOptions);
            if (segments == null || segments.Any(s => s == null))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "segments 包含无效空项。");
            }
            return segments;
        }

        private static List<string> DeserializeStringList(JsonElement prop, string context)
        {
            if (prop.ValueKind != JsonValueKind.Array)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"{context} 必须为字符串数组。");
            }

            var list = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"{context} 的每一项必须为字符串。");
                }
                var val = item.GetString();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    list.Add(val!);
                }
            }
            return list;
        }

        private static void ValidateAllowedProperties(JsonElement obj, HashSet<string> allowedProperties, string context)
        {
            if (obj.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (!allowedProperties.Contains(prop.Name))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"参数 {context} 包含未声明的未知属性：{prop.Name}。");
                }
            }
        }

        private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }

            value = default;
            return false;
        }

        private static bool TryGetString(JsonElement obj, string name, out string value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.String)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为字符串。");
                }
                value = prop.GetString() ?? string.Empty;
                return true;
            }
            value = string.Empty;
            return false;
        }

        private static bool TryGetBool(JsonElement obj, string name, out bool value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.True && prop.ValueKind != JsonValueKind.False)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为布尔值。");
                }
                value = prop.GetBoolean();
                return true;
            }
            value = false;
            return false;
        }

        private static bool TryGetInt(JsonElement obj, string name, out int value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out value))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为整数。");
                }
                return true;
            }
            value = 0;
            return false;
        }

        private static bool TryGetNullableInt(JsonElement obj, string name, out int? value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Null)
                {
                    value = null;
                    return true;
                }
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var v))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为整数或 null。");
                }
                value = v;
                return true;
            }
            value = null;
            return false;
        }

        private static bool TryGetDouble(JsonElement obj, string name, out double value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out value))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为数值。");
                }
                return true;
            }
            value = 0;
            return false;
        }

        private static bool TryGetNullableDouble(JsonElement obj, string name, out double? value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Null)
                {
                    value = null;
                    return true;
                }
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out var v))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为数值或 null。");
                }
                value = v;
                return true;
            }
            value = null;
            return false;
        }

        private static bool TryGetEnum<TEnum>(JsonElement obj, string name, out TEnum value) where TEnum : struct, Enum
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<TEnum>(prop.GetString(), ignoreCase: true, out value))
                {
                    return true;
                }
                if (prop.ValueKind == JsonValueKind.Number &&
                    prop.TryGetInt32(out var intVal) &&
                    Enum.IsDefined(typeof(TEnum), intVal))
                {
                    value = (TEnum)Enum.ToObject(typeof(TEnum), intVal);
                    return true;
                }
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 包含不支持的枚举值。");
            }
            value = default;
            return false;
        }
    }
}
