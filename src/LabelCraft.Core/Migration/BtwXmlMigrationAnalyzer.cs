using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;

namespace LabelCraft.Core.Migration
{
    public sealed class MigrationRiskItem
    {
        public string ObjectName { get; set; } = string.Empty;
        public string RiskType { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public sealed class BtwMigrationDraftResult
    {
        public string SourceFileName { get; set; } = string.Empty;
        public bool DimensionsExtracted { get; set; }
        public bool LayoutExtracted { get; set; }
        public LoadedTemplate DraftTemplate { get; set; } = new LoadedTemplate();
        public List<string> ExtractedNamedDataSources { get; } = new List<string>();
        public List<MigrationRiskItem> Risks { get; } = new List<MigrationRiskItem>();
        public int TextObjectCount { get; set; }
        public int BarcodeObjectCount { get; set; }

        /// <summary>
        /// Element IDs whose BarTender source was a dynamic Label Object String or VBScript expression,
        /// eligible for automatic field/object-reference segment reconstruction after all named fields are merged.
        /// </summary>
        internal HashSet<string> DynamicSourceElementIds { get; } = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Read-only BarTender 2016 BTXML probe analyzer (T4.3 / REQ-MIG-01).
    /// Extracts named data sources, text/barcode objects, and flags VBScript / multi-segment risks
    /// without modifying any original .btw or probe XML files.
    /// </summary>
    public sealed class BtwXmlMigrationAnalyzer
    {
        public BtwMigrationDraftResult AnalyzeBtxmlResponseFile(
            string xmlFilePath,
            double labelWidthMm = 80.0,
            double labelHeightMm = 50.0,
            bool presetDimensionsExtracted = false,
            EmfLayoutExtractionResult? emfLayout = null,
            bool reconstructDynamicBindings = true)
        {
            if (string.IsNullOrWhiteSpace(xmlFilePath) || !File.Exists(xmlFilePath))
            {
                throw new FileNotFoundException("BTXML 探测响应文件不存在。", xmlFilePath);
            }

            using (var fs = new FileStream(xmlFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return AnalyzeBtxmlResponseStream(
                    fs,
                    Path.GetFileName(xmlFilePath),
                    labelWidthMm,
                    labelHeightMm,
                    presetDimensionsExtracted,
                    emfLayout,
                    reconstructDynamicBindings);
            }
        }

        public BtwMigrationDraftResult AnalyzeBtxmlResponseStream(
            Stream xmlStream,
            string sourceFileName,
            double defaultWidthMm = 80.0,
            double defaultHeightMm = 50.0,
            bool presetDimensionsExtracted = false,
            EmfLayoutExtractionResult? emfLayout = null,
            bool reconstructDynamicBindings = true)
        {
            if (xmlStream == null)
            {
                throw new ArgumentNullException(nameof(xmlStream));
            }

            var doc = XDocument.Load(xmlStream);

            var labelWidthMm = defaultWidthMm;
            var labelHeightMm = defaultHeightMm;
            var hasSummaryW = false;
            var hasSummaryH = false;
            var rows = 1;
            var columns = 1;
            var marginLeftMm = 0.0;
            var marginRightMm = 0.0;
            var marginTopMm = 0.0;
            var marginBottomMm = 0.0;
            var columnGapMm = 0.0;
            var rowGapMm = 0.0;
            var orientation = PageOrientation.Portrait;
            var labelShape = LabelPageShape.Rectangle;
            var cornerRadiusMm = 0.0;
            var hasRowsExtracted = false;
            var hasColsExtracted = false;
            var hasMarginsExtracted = false;
            var hasColGapExtracted = false;
            var hasRowGapExtracted = false;
            var hasOrientationExtracted = false;
            var hasShapeExtracted = false;

            static bool TryParseXmlMilliInchOrMm(XElement? container, string[] names, out double mmValue)
            {
                mmValue = 0;
                if (container == null) return false;
                foreach (var name in names)
                {
                    var el = container.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
                    if (el == null) continue;
                    var unit = el.Attribute("Units")?.Value ?? el.Attribute("Unit")?.Value ?? string.Empty;
                    if (double.TryParse(el.Value?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var raw) && !double.IsNaN(raw) && !double.IsInfinity(raw) && raw >= 0)
                    {
                        if (unit.IndexOf("mm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            unit.IndexOf("millimeter", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            mmValue = Math.Round(raw, 3, MidpointRounding.AwayFromZero);
                        }
                        else if (unit.IndexOf("in", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            mmValue = Math.Round(raw * 25.4, 3, MidpointRounding.AwayFromZero);
                        }
                        else
                        {
                            // BTXML default length unit in Summary/PageSetup is 1/1000 inch unless Units="Millimeters"
                            mmValue = Math.Round((raw / 1000.0) * 25.4, 3, MidpointRounding.AwayFromZero);
                        }
                        return true;
                    }
                }
                return false;
            }

            // Try to extract actual label dimensions and page layout metadata from BTXML <Summary> / <PageSetup>
            var summary = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Summary");
            var pageSetupEl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "PageSetup") ?? summary;
            if (summary != null)
            {
                var wText = summary.Elements().FirstOrDefault(e => e.Name.LocalName == "LabelWidth")?.Value;
                var hText = summary.Elements().FirstOrDefault(e => e.Name.LocalName == "LabelHeight")?.Value;
                if (double.TryParse(wText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var wMilliInch) && wMilliInch > 0)
                {
                    labelWidthMm = Math.Round((wMilliInch / 1000.0) * 25.4, 2, MidpointRounding.AwayFromZero);
                    hasSummaryW = true;
                }
                if (double.TryParse(hText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hMilliInch) && hMilliInch > 0)
                {
                    labelHeightMm = Math.Round((hMilliInch / 1000.0) * 25.4, 2, MidpointRounding.AwayFromZero);
                    hasSummaryH = true;
                }
            }

            if (pageSetupEl != null)
            {
                var rowsText = pageSetupEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "LabelRows", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name.LocalName, "Rows", StringComparison.OrdinalIgnoreCase))?.Value;
                if (int.TryParse(rowsText?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedRows) && parsedRows >= 1)
                {
                    rows = parsedRows;
                    hasRowsExtracted = true;
                }

                var colsText = pageSetupEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "LabelColumns", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name.LocalName, "Columns", StringComparison.OrdinalIgnoreCase))?.Value;
                if (int.TryParse(colsText?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedCols) && parsedCols >= 1)
                {
                    columns = parsedCols;
                    hasColsExtracted = true;
                }

                var gotL = TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "MarginLeft", "LeftMargin" }, out var mL);
                var gotR = TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "MarginRight", "RightMargin" }, out var mR);
                var gotT = TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "MarginTop", "TopMargin" }, out var mT);
                var gotB = TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "MarginBottom", "BottomMargin" }, out var mB);
                if (gotL) marginLeftMm = mL;
                if (gotR) marginRightMm = mR;
                if (gotT) marginTopMm = mT;
                if (gotB) marginBottomMm = mB;
                hasMarginsExtracted = gotL && gotR && gotT && gotB;

                if (TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "HorizontalGap", "ColumnGap" }, out var gCol))
                {
                    columnGapMm = gCol;
                    hasColGapExtracted = true;
                }
                if (TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "VerticalGap", "RowGap" }, out var gRow))
                {
                    rowGapMm = gRow;
                    hasRowGapExtracted = true;
                }

                var orientText = pageSetupEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Orientation", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(orientText))
                {
                    if (orientText!.IndexOf("Landscape", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        orientation = PageOrientation.Landscape;
                        hasOrientationExtracted = true;
                    }
                    else if (orientText.IndexOf("Portrait", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        orientation = PageOrientation.Portrait;
                        hasOrientationExtracted = true;
                    }
                }

                var shapeText = pageSetupEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "LabelShape", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name.LocalName, "Shape", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(shapeText))
                {
                    if (shapeText!.IndexOf("Ellipse", StringComparison.OrdinalIgnoreCase) >= 0 || shapeText.IndexOf("Circle", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        labelShape = LabelPageShape.Ellipse;
                        hasShapeExtracted = true;
                    }
                    else if (shapeText.IndexOf("Round", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        labelShape = LabelPageShape.RoundedRectangle;
                        hasShapeExtracted = true;
                        if (TryParseXmlMilliInchOrMm(pageSetupEl, new[] { "CornerRadius" }, out var parsedRadius))
                        {
                            cornerRadiusMm = Math.Min(parsedRadius, Math.Min(labelWidthMm, labelHeightMm) / 2.0);
                        }
                    }
                    else if (shapeText.IndexOf("Rect", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        labelShape = LabelPageShape.Rectangle;
                        hasShapeExtracted = true;
                    }
                }
            }

            var safeFileName = string.IsNullOrWhiteSpace(sourceFileName) ? "MigratedDraft.xml" : Path.GetFileName(sourceFileName);
            var result = new BtwMigrationDraftResult
            {
                SourceFileName = safeFileName,
                DimensionsExtracted = (hasSummaryW && hasSummaryH) || presetDimensionsExtracted,
                DraftTemplate = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = Path.GetFileNameWithoutExtension(safeFileName),
                        Page = new PageSetup
                        {
                            LabelWidthMm = labelWidthMm,
                            LabelHeightMm = labelHeightMm,
                            Rows = rows,
                            Columns = columns,
                            ColumnGapMm = columnGapMm,
                            RowGapMm = rowGapMm,
                            MarginLeftMm = marginLeftMm,
                            MarginRightMm = marginRightMm,
                            MarginTopMm = marginTopMm,
                            MarginBottomMm = marginBottomMm,
                            Orientation = orientation,
                            LabelShape = labelShape,
                            CornerRadiusMm = labelShape == LabelPageShape.RoundedRectangle ? cornerRadiusMm : 0.0
                        }
                    }
                }
            };

            if (!hasRowsExtracted || !hasColsExtracted || !hasMarginsExtracted || !hasColGapExtracted || !hasRowGapExtracted || !hasOrientationExtracted || !hasShapeExtracted)
            {
                result.Risks.Add(new MigrationRiskItem
                {
                    ObjectName = safeFileName,
                    RiskType = "PageLayoutDefaulted",
                    Description = "BTXML 未完整提供行列数、四周边距、行列间距、方向或标签形状，缺失项已保留安全默认值（1行×1列/0边距与间距/纵向/矩形），请在「页面设置」中核对。"
                });
            }

            var seenNamed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Surface BTXML response errors (e.g., missing printer/database/prompt failure) so callers never fail silently with a blank template.
            var responseMessages = doc.Descendants()
                .Where(e => e.Name.LocalName == "Message")
                .ToList();
            foreach (var msgEl in responseMessages)
            {
                var severity = msgEl.Attribute("Severity")?.Value ?? string.Empty;
                var text = msgEl.Elements().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value?.Trim()
                           ?? msgEl.Value?.Trim()
                           ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(text) &&
                    (severity.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     severity.IndexOf("Fail", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = safeFileName,
                        RiskType = "BtxmlError",
                        Description = $"BTXML 导出返回错误（{severity}）：{text}"
                    });
                }
            }

            // REQ-DES-12 / T2.23-e: Read-only extract layer structure from BTXML <Layers>/<Layer> nodes
            var extractedLayers = new List<LabelLayer>();
            var layerIdByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var layerIdByXmlId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var layerElements = doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "Layer", StringComparison.OrdinalIgnoreCase)).ToList();
            for (var li = 0; li < layerElements.Count; li++)
            {
                var layerEl = layerElements[li];
                // Skip simple reference tags like <Layer>Layer 1</Layer> inside an <Object>
                if (layerEl.Parent != null && string.Equals(layerEl.Parent.Name.LocalName, "Object", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var xmlLayerName = layerEl.Attribute("Name")?.Value
                    ?? layerEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Name", StringComparison.OrdinalIgnoreCase))?.Value
                    ?? $"层 {extractedLayers.Count + 1}";
                xmlLayerName = xmlLayerName.Trim();
                if (string.IsNullOrWhiteSpace(xmlLayerName))
                {
                    xmlLayerName = $"层 {extractedLayers.Count + 1}";
                }

                var xmlLayerId = layerEl.Attribute("Id")?.Value
                    ?? layerEl.Attribute("ID")?.Value
                    ?? $"layer_{extractedLayers.Count + 1}";
                var safeLayerId = string.IsNullOrWhiteSpace(xmlLayerId) ? $"layer_{extractedLayers.Count + 1}" : xmlLayerId.Trim();
                while (extractedLayers.Any(l => string.Equals(l.Id, safeLayerId, StringComparison.Ordinal)))
                {
                    safeLayerId = $"{safeLayerId}_{extractedLayers.Count + 1}";
                }

                bool isVisible = ParseXmlBoolAttrOrElement(layerEl, new[] { "Visible", "IsVisible" }, defaultValue: true);
                bool isLocked = ParseXmlBoolAttrOrElement(layerEl, new[] { "Locked", "IsLocked" }, defaultValue: false);
                double opacity = 1.0;
                var opacityText = layerEl.Attribute("Opacity")?.Value
                    ?? layerEl.Attribute("DesignOpacity")?.Value
                    ?? layerEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Opacity", StringComparison.OrdinalIgnoreCase))?.Value;
                if (double.TryParse(opacityText?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedOpacity) &&
                    !double.IsNaN(parsedOpacity) && !double.IsInfinity(parsedOpacity))
                {
                    if (parsedOpacity > 1.0 && parsedOpacity <= 100.0)
                    {
                        parsedOpacity /= 100.0;
                    }
                    opacity = Math.Max(LabelLayer.MinDesignOpacity, Math.Min(LabelLayer.MaxDesignOpacity, Math.Round(parsedOpacity, 2)));
                }

                var printMode = LayerPrintMode.Always;
                var printAttr = layerEl.Attribute("PrintMode")?.Value
                    ?? layerEl.Attribute("Print")?.Value
                    ?? layerEl.Attribute("PrintOption")?.Value
                    ?? layerEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "PrintOption", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name.LocalName, "PrintMode", StringComparison.OrdinalIgnoreCase))?.Value;
                var printWhenEl = layerEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "PrintWhen", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name.LocalName, "Condition", StringComparison.OrdinalIgnoreCase));

                bool conditionRiskRecorded = false;
                if (!string.IsNullOrWhiteSpace(printAttr))
                {
                    if (printAttr!.IndexOf("Never", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        string.Equals(printAttr.Trim(), "false", StringComparison.OrdinalIgnoreCase) ||
                        printAttr.IndexOf("Preprinted", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        printMode = LayerPrintMode.Never;
                    }
                    else if (printAttr.IndexOf("Condition", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             printAttr.IndexOf("Script", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        printMode = LayerPrintMode.Always;
                        conditionRiskRecorded = true;
                        result.Risks.Add(new MigrationRiskItem
                        {
                            ObjectName = xmlLayerName,
                            RiskType = "LayerPrintConditionUnsupported",
                            Description = $"图层「{xmlLayerName}」包含 BarTender 条件/脚本打印选项（{printAttr}），已安全降级为「始终打印」，请在图层属性中重新配置条件规则。"
                        });
                    }
                }

                if (!conditionRiskRecorded && printWhenEl != null)
                {
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = xmlLayerName,
                        RiskType = "LayerPrintConditionUnsupported",
                        Description = $"图层「{xmlLayerName}」包含未自动转换的条件打印脚本，已安全降级处理，请在图层属性中人工核对打印条件。"
                    });
                }

                var notes = layerEl.Attribute("Notes")?.Value
                    ?? layerEl.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Notes", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name.LocalName, "Comment", StringComparison.OrdinalIgnoreCase))?.Value;

                var labelLayer = new LabelLayer
                {
                    Id = safeLayerId,
                    Name = xmlLayerName,
                    IsVisible = isVisible,
                    IsLocked = isLocked,
                    PrintMode = printMode,
                    DesignOpacity = opacity,
                    Notes = string.IsNullOrWhiteSpace(notes) ? null : notes!.Trim()
                };
                extractedLayers.Add(labelLayer);
                layerIdByName[xmlLayerName] = safeLayerId;
                layerIdByXmlId[safeLayerId] = safeLayerId;
                if (!string.IsNullOrWhiteSpace(xmlLayerId))
                {
                    layerIdByXmlId[xmlLayerId.Trim()] = safeLayerId;
                }
            }

            if (extractedLayers.Count > 1 || (extractedLayers.Count == 1 && extractedLayers[0].HasNonDefaultProperties))
            {
                result.DraftTemplate.Template.Layers = extractedLayers;
            }

            string? ResolveObjectLayerId(XElement objElement)
            {
                if (result.DraftTemplate.Template.Layers == null || result.DraftTemplate.Template.Layers.Count == 0)
                {
                    return null;
                }

                var refAttr = objElement.Attribute("LayerId")?.Value
                    ?? objElement.Attribute("Layer")?.Value
                    ?? objElement.Attribute("LayerName")?.Value
                    ?? objElement.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Layer", StringComparison.OrdinalIgnoreCase))?.Value;

                if (string.IsNullOrWhiteSpace(refAttr))
                {
                    // Check ancestor <Layer> node if <Object> is nested inside <Layer>
                    var parentLayer = objElement.Ancestors().FirstOrDefault(a => string.Equals(a.Name.LocalName, "Layer", StringComparison.OrdinalIgnoreCase));
                    if (parentLayer != null)
                    {
                        refAttr = parentLayer.Attribute("Id")?.Value
                            ?? parentLayer.Attribute("ID")?.Value
                            ?? parentLayer.Attribute("Name")?.Value;
                    }
                }

                var fallbackLayer = result.DraftTemplate.Template.Layers.FirstOrDefault(l => l.PrintMode == LayerPrintMode.Always)
                    ?? result.DraftTemplate.Template.Layers[0];

                if (!string.IsNullOrWhiteSpace(refAttr))
                {
                    var key = refAttr!.Trim();
                    if (layerIdByXmlId.TryGetValue(key, out var matchedById)) return matchedById;
                    if (layerIdByName.TryGetValue(key, out var matchedByName)) return matchedByName;

                    var objNameForRisk = objElement.Attribute("Name")?.Value
                        ?? objElement.Attribute("ID")?.Value
                        ?? "未命名对象";
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = objNameForRisk,
                        RiskType = "LayerReferenceUnmatched",
                        Description = $"对象「{objNameForRisk}」引用的图层「{key}」在 BTXML 图层列表中未找到，已暂归入「{fallbackLayer.Name}」，请人工核对图层归属。"
                    });
                }

                return fallbackLayer.Id;
            }

            var objects = doc.Descendants().Where(e => e.Name.LocalName == "Object").ToList();
            double xCursor = 3.0;
            double yCursor = 3.0;
            var maxColWidth = Math.Max(20.0, (labelWidthMm / 2.0) - 4.0);

            var emfItems = emfLayout?.Items ?? new List<EmfLayoutItem>();
            var emfConsumed = new bool[emfItems.Count];
            var matchedEmfCount = 0;

            foreach (var obj in objects)
            {
                var objName = obj.Attribute("Name")?.Value ?? "UnnamedObject";
                var objType = obj.Attribute("Type")?.Value ?? string.Empty;
                var objLayerId = ResolveObjectLayerId(obj);
                var objDatasourceValue = obj.Attribute("DatasourceValue")?.Value ?? string.Empty;
                var objHumanReadableValue = obj.Attribute("HumanReadableValue")?.Value ?? string.Empty;
                var subStrings = obj.Descendants().Where(e => e.Name.LocalName == "SubString").ToList();

                var segments = new List<DataSegment>();
                var hasVbScript = false;
                var hasObjectRef = false;
                var hasNamedSource = false;
                var combinedValueBuilder = new System.Text.StringBuilder();

                foreach (var ss in subStrings)
                {
                    var ssType = ss.Attribute("Type")?.Value ?? string.Empty;
                    var ssName = ss.Attribute("Sharename")?.Value ?? ss.Attribute("Name")?.Value;
                    var ssValue = ss.Descendants().FirstOrDefault(e => e.Name.LocalName == "Value")?.Value ?? string.Empty;
                    combinedValueBuilder.Append(ssValue);

                    if (ssType.IndexOf("Visual Basic Script", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        ssType.IndexOf("VBScript", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hasVbScript = true;
                    }
                    if (ssType.IndexOf("Label Object String", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        ssType.IndexOf("ObjectValue", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hasObjectRef = true;
                    }

                    if (!string.IsNullOrWhiteSpace(ssName))
                    {
                        hasNamedSource = true;
                        var fieldId = "f_" + ssName!.ToLowerInvariant();
                        if (seenNamed.Add(ssName!))
                        {
                            result.ExtractedNamedDataSources.Add(ssName!);
                            result.DraftTemplate.Template.Fields.Add(new TemplateField
                            {
                                Id = fieldId,
                                DisplayName = ssName,
                                SourceType = FieldSourceType.ManualInput,
                                SdkFieldName = ssName,
                                DefaultValue = string.IsNullOrEmpty(ssValue) ? null : ssValue
                            });
                        }
                        if (!string.IsNullOrEmpty(ssValue) &&
                            !result.DraftTemplate.RuntimeState.LastManualValues.ContainsKey(fieldId))
                        {
                            result.DraftTemplate.RuntimeState.LastManualValues[fieldId] = ssValue;
                        }
                        segments.Add(DataSegment.Field(fieldId));
                    }
                    else
                    {
                        segments.Add(DataSegment.Fixed(ssValue));
                    }
                }

                var renderedValue = !string.IsNullOrEmpty(objDatasourceValue)
                    ? objDatasourceValue
                    : combinedValueBuilder.ToString();

                if (hasVbScript)
                {
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = objName,
                        RiskType = "VBScript",
                        Description = $"对象「{objName}」包含 VBScript 数据源，需人工复核并改为 LabelCraft 字段组合规则。"
                    });
                }

                if (subStrings.Count > 1 || hasObjectRef)
                {
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = objName,
                        RiskType = "MultiSegment",
                        Description = $"对象「{objName}」包含 {subStrings.Count} 段数据源组合（含对象引用={hasObjectRef}），请在设计器核对拼接顺序。"
                    });
                }

                if (objType.IndexOf("Barcode", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.BarcodeObjectCount++;
                    var subType = obj.Attribute("Subtype")?.Value ?? objName;
                    var symbology = MapSymbology(subType);
                    var is2D = BarcodeElement.Is2DSymbology(symbology);

                    if (TryMatchEmfBarcode(
                        emfItems,
                        emfConsumed,
                        is2D,
                        string.IsNullOrEmpty(objHumanReadableValue) ? renderedValue : objHumanReadableValue,
                        out var matchedBar,
                        out var matchedHri))
                    {
                        matchedEmfCount++;
                        var xMm = matchedBar.XMm;
                        var yMm = matchedBar.YMm;
                        var wMm = Math.Max(2.0, matchedBar.WidthMm);
                        var hMm = Math.Max(2.0, matchedBar.HeightMm);

                        // Preserve exact left-edge XMm and WidthMm from EMF; for 1D barcodes also transfer
                        // the exact narrow-bar X-dimension measured from EMF BitBlt bars so SkiaLabelRenderer
                        // renders identical module width and aligns the left edge pixel-accurately.
                        double? xDimMm = null;
                        if (!is2D && matchedBar.MinBarWidthMm.HasValue &&
                            matchedBar.MinBarWidthMm.Value >= 0.08 &&
                            matchedBar.MinBarWidthMm.Value <= 2.0)
                        {
                            xDimMm = matchedBar.MinBarWidthMm.Value;
                        }

                        var bc = new BarcodeElement
                        {
                            Name = objName,
                            LayerId = objLayerId,
                            XMm = xMm,
                            YMm = yMm,
                            WidthMm = wMm,
                            HeightMm = hMm,
                            Symbology = symbology,
                            XDimensionMm = xDimMm,
                            ShowHumanReadableText = matchedHri != null,
                            Segments = segments
                        };

                        if (matchedHri != null)
                        {
                            bc.HriFontFamily = matchedHri.FontFamily;
                            bc.HriFontSizePt = matchedHri.FontSizePt;
                            bc.HriIsBold = matchedHri.IsBold;
                            bc.HriIsItalic = matchedHri.IsItalic;
                            bc.HriPosition = matchedHri.YMm < matchedBar.YMm ? HriPosition.Top : HriPosition.Bottom;
                            var topY = Math.Min(matchedBar.YMm, matchedHri.YMm);
                            var bottomY = Math.Max(matchedBar.YMm + matchedBar.HeightMm, matchedHri.YMm + matchedHri.HeightMm);
                            bc.YMm = Math.Round(topY, 2, MidpointRounding.AwayFromZero);
                            bc.HeightMm = Math.Round(Math.Max(2.0, bottomY - topY), 2, MidpointRounding.AwayFromZero);
                        }

                        result.DraftTemplate.Template.Elements.Add(bc);
                        if ((hasObjectRef || hasVbScript) && !hasNamedSource)
                        {
                            result.DynamicSourceElementIds.Add(bc.Id);
                        }
                    }
                    else
                    {
                        var elW = is2D ? Math.Min(16.0, maxColWidth) : Math.Min(36.0, maxColWidth);
                        var elH = is2D ? 16.0 : 8.0;

                        AdvanceFallbackCursorIfNeeded(ref xCursor, ref yCursor, elW, elH, labelWidthMm, labelHeightMm);

                        var fallbackBc = new BarcodeElement
                        {
                            Name = objName,
                            LayerId = objLayerId,
                            XMm = xCursor,
                            YMm = yCursor,
                            WidthMm = elW,
                            HeightMm = elH,
                            Symbology = symbology,
                            ShowHumanReadableText = !is2D,
                            Segments = segments
                        };
                        result.DraftTemplate.Template.Elements.Add(fallbackBc);
                        if ((hasObjectRef || hasVbScript) && !hasNamedSource)
                        {
                            result.DynamicSourceElementIds.Add(fallbackBc.Id);
                        }
                        yCursor = Math.Round(yCursor + elH + 2.0, 2);
                    }
                }
                else if (objType.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Skip invisible/empty VBScript-only placeholder text objects when EMF layout is present
                    if (emfItems.Count > 0 && string.IsNullOrWhiteSpace(renderedValue) && !hasNamedSource)
                    {
                        continue;
                    }

                    result.TextObjectCount++;

                    if (TryMatchEmfText(emfItems, emfConsumed, renderedValue, out var matchedText))
                    {
                        matchedEmfCount++;
                        var xMm = matchedText.XMm;
                        var yMm = matchedText.YMm;
                        var widthPad = matchedText.IsMultiLine ? 1.0 : Math.Max(1.5, matchedText.WidthMm * 0.08);
                        var wMm = Math.Round(Math.Max(2.0, Math.Min(Math.Max(2.0, labelWidthMm - xMm), matchedText.WidthMm + widthPad)), 2, MidpointRounding.AwayFromZero);
                        var minFontH = matchedText.FontSizePt * 0.3528 * (matchedText.IsMultiLine ? 1.25 : 1.35);
                        var hMm = Math.Round(Math.Max(matchedText.HeightMm + 0.5, minFontH), 2, MidpointRounding.AwayFromZero);
                        if (yMm + hMm > labelHeightMm && labelHeightMm - yMm >= 2.0)
                        {
                            hMm = Math.Round(labelHeightMm - yMm, 2, MidpointRounding.AwayFromZero);
                        }

                        var matchedTe = new TextElement
                        {
                            Name = objName,
                            LayerId = objLayerId,
                            XMm = xMm,
                            YMm = yMm,
                            WidthMm = wMm,
                            HeightMm = hMm,
                            FontFamily = matchedText.FontFamily,
                            FontSizePt = matchedText.FontSizePt,
                            IsBold = matchedText.IsBold,
                            IsItalic = matchedText.IsItalic,
                            Rotation = matchedText.Rotation,
                            WordWrap = matchedText.IsMultiLine,
                            Segments = segments
                        };
                        result.DraftTemplate.Template.Elements.Add(matchedTe);
                        if ((hasObjectRef || hasVbScript) && !hasNamedSource)
                        {
                            result.DynamicSourceElementIds.Add(matchedTe.Id);
                        }
                    }
                    else
                    {
                        var elW = Math.Min(36.0, maxColWidth);
                        var elH = 4.5;

                        AdvanceFallbackCursorIfNeeded(ref xCursor, ref yCursor, elW, elH, labelWidthMm, labelHeightMm);

                        var fallbackTe = new TextElement
                        {
                            Name = objName,
                            LayerId = objLayerId,
                            XMm = xCursor,
                            YMm = yCursor,
                            WidthMm = elW,
                            HeightMm = elH,
                            FontFamily = "Arial",
                            FontSizePt = 8,
                            Segments = segments
                        };
                        result.DraftTemplate.Template.Elements.Add(fallbackTe);
                        if ((hasObjectRef || hasVbScript) && !hasNamedSource)
                        {
                            result.DynamicSourceElementIds.Add(fallbackTe.Id);
                        }
                        yCursor = Math.Round(yCursor + elH + 1.2, 2);
                    }
                }
            }

            result.LayoutExtracted = matchedEmfCount > 0;
            if (reconstructDynamicBindings)
            {
                ReconstructDynamicVariableBindings(result);
            }
            return result;
        }

        /// <summary>
        /// Reconstructs FieldReference / ObjectValue segments for elements whose BarTender source was a
        /// Label Object String or VBScript expression (which BTXML evaluates to a literal string without
        /// exposing the underlying reference graph). Safe to re-run after SDK named substrings are merged.
        /// </summary>
        public static void ReconstructDynamicVariableBindings(BtwMigrationDraftResult result)
        {
            if (result == null || result.DynamicSourceElementIds.Count == 0)
            {
                return;
            }

            var template = result.DraftTemplate.Template;
            var lastValues = result.DraftTemplate.RuntimeState.LastManualValues;

            // Build candidate tokens sorted longest-first to avoid partial/short false matches
            var candidates = new List<(string Sample, DataSegment Segment, string? SourceElementId)>();

            // 1. Named data source fields (minimum length 3 to avoid matching single digits like "1" inside unrelated strings)
            foreach (var field in template.Fields)
            {
                if (field == null || string.IsNullOrWhiteSpace(field.Id)) continue;
                var val = !string.IsNullOrEmpty(field.DefaultValue)
                    ? field.DefaultValue!
                    : (lastValues.TryGetValue(field.Id, out var lv) ? lv : string.Empty);
                if (!string.IsNullOrEmpty(val) && val.Length >= 3)
                {
                    candidates.Add((val, DataSegment.Field(field.Id), null));
                }
            }

            // 2. Non-field text elements (e.g. VBScript-derived PN display text) for ObjectValue references (min length 4)
            foreach (var el in template.Elements)
            {
                if (el is TextElement te && te.Segments.Count == 1 && !te.Segments[0].IsFieldReference && !te.Segments[0].IsObjectReference)
                {
                    var val = te.Segments[0].Value;
                    if (!string.IsNullOrEmpty(val) && val.Length >= 4 &&
                        !val.EndsWith(":", StringComparison.Ordinal) &&
                        !candidates.Any(c => string.Equals(c.Sample, val, StringComparison.Ordinal)))
                    {
                        candidates.Add((val, DataSegment.ObjectRef(te.Id), te.Id));
                    }
                }
            }

            if (candidates.Count == 0)
            {
                return;
            }

            candidates.Sort((a, b) => b.Sample.Length.CompareTo(a.Sample.Length));

            foreach (var el in template.Elements)
            {
                if (!result.DynamicSourceElementIds.Contains(el.Id))
                {
                    continue;
                }

                List<DataSegment>? segs = el switch
                {
                    TextElement te => te.Segments,
                    BarcodeElement be => be.Segments,
                    _ => null
                };
                if (segs == null || segs.Count != 1 || segs[0].IsFieldReference || segs[0].IsObjectReference)
                {
                    continue;
                }

                var raw = segs[0].Value;
                if (string.IsNullOrEmpty(raw))
                {
                    continue;
                }

                var rebuilt = SplitByCandidates(raw, el.Id, candidates);
                if (rebuilt != null && rebuilt.Any(s => s.IsFieldReference || s.IsObjectReference))
                {
                    segs.Clear();
                    segs.AddRange(rebuilt);
                }
            }
        }

        private static List<DataSegment>? SplitByCandidates(
            string raw,
            string selfElementId,
            List<(string Sample, DataSegment Segment, string? SourceElementId)> candidates)
        {
            var matches = new List<(int Start, int Length, DataSegment Segment)>();
            var occupied = new bool[raw.Length];

            foreach (var cand in candidates)
            {
                if (cand.SourceElementId != null && string.Equals(cand.SourceElementId, selfElementId, StringComparison.Ordinal))
                {
                    continue;
                }

                int searchFrom = 0;
                while (searchFrom < raw.Length)
                {
                    int idx = raw.IndexOf(cand.Sample, searchFrom, StringComparison.Ordinal);
                    if (idx < 0) break;

                    bool overlaps = false;
                    for (int k = idx; k < idx + cand.Sample.Length; k++)
                    {
                        if (occupied[k]) { overlaps = true; break; }
                    }

                    if (!overlaps)
                    {
                        for (int k = idx; k < idx + cand.Sample.Length; k++) occupied[k] = true;
                        matches.Add((idx, cand.Sample.Length, cand.Segment.Clone()));
                    }

                    searchFrom = idx + cand.Sample.Length;
                }
            }

            if (matches.Count == 0)
            {
                return null;
            }

            matches.Sort((a, b) => a.Start.CompareTo(b.Start));
            var rebuilt = new List<DataSegment>();
            int cursor = 0;
            foreach (var m in matches)
            {
                if (m.Start > cursor)
                {
                    rebuilt.Add(DataSegment.Fixed(raw.Substring(cursor, m.Start - cursor)));
                }
                rebuilt.Add(m.Segment);
                cursor = m.Start + m.Length;
            }

            if (cursor < raw.Length)
            {
                rebuilt.Add(DataSegment.Fixed(raw.Substring(cursor)));
            }

            return rebuilt;
        }

        private static void AdvanceFallbackCursorIfNeeded(
            ref double xCursor,
            ref double yCursor,
            double elW,
            double elH,
            double labelWidthMm,
            double labelHeightMm)
        {
            if (yCursor + elH > labelHeightMm - 2.0)
            {
                var nextX = Math.Round(xCursor + elW + 2.0, 2);
                if (nextX + Math.Min(elW, 12.0) <= labelWidthMm - 1.0)
                {
                    xCursor = nextX;
                    yCursor = 3.0;
                }
                else
                {
                    yCursor = Math.Round(Math.Max(1.0, labelHeightMm - elH - 1.0), 2);
                }
            }
        }

        private static bool TryMatchEmfText(
            List<EmfLayoutItem> items,
            bool[] consumed,
            string expectedText,
            out EmfLayoutItem matched)
        {
            matched = null!;
            if (items.Count == 0 || string.IsNullOrWhiteSpace(expectedText))
            {
                return false;
            }

            var normExpected = expectedText.Trim();

            // Pass 1: exact text match on an unconsumed Text run
            for (int i = 0; i < items.Count; i++)
            {
                if (consumed[i] || items[i].Kind != EmfLayoutItemKind.Text) continue;
                if (string.Equals(items[i].Text.Trim(), normExpected, StringComparison.Ordinal))
                {
                    consumed[i] = true;
                    matched = items[i];
                    return true;
                }
            }

            // Pass 2: multi-line wrapped text (contiguous unconsumed Text runs that concatenate to expectedText)
            var compactExpected = RemoveWhitespace(normExpected);
            for (int i = 0; i < items.Count; i++)
            {
                if (consumed[i] || items[i].Kind != EmfLayoutItemKind.Text) continue;
                var firstCompact = RemoveWhitespace(items[i].Text);
                if (firstCompact.Length == 0 || !compactExpected.StartsWith(firstCompact, StringComparison.Ordinal))
                {
                    continue;
                }

                var sb = new System.Text.StringBuilder(firstCompact);
                int endIdx = i;
                while (sb.Length < compactExpected.Length && endIdx + 1 < items.Count)
                {
                    var next = items[endIdx + 1];
                    if (consumed[endIdx + 1] || next.Kind != EmfLayoutItemKind.Text)
                    {
                        break;
                    }

                    var nextCompact = RemoveWhitespace(next.Text);
                    if (!compactExpected.StartsWith(sb.ToString() + nextCompact, StringComparison.Ordinal))
                    {
                        break;
                    }

                    sb.Append(nextCompact);
                    endIdx++;
                }

                if (string.Equals(sb.ToString(), compactExpected, StringComparison.Ordinal))
                {
                    double minX = double.MaxValue, minY = double.MaxValue, maxR = double.MinValue, maxB = double.MinValue;
                    for (int k = i; k <= endIdx; k++)
                    {
                        consumed[k] = true;
                        minX = Math.Min(minX, items[k].XMm);
                        minY = Math.Min(minY, items[k].YMm);
                        maxR = Math.Max(maxR, items[k].XMm + items[k].WidthMm);
                        maxB = Math.Max(maxB, items[k].YMm + items[k].HeightMm);
                    }

                    matched = new EmfLayoutItem
                    {
                        Kind = EmfLayoutItemKind.Text,
                        Text = expectedText,
                        XMm = Math.Round(minX, 2, MidpointRounding.AwayFromZero),
                        YMm = Math.Round(minY, 2, MidpointRounding.AwayFromZero),
                        WidthMm = Math.Round(Math.Max(1.0, maxR - minX), 2, MidpointRounding.AwayFromZero),
                        HeightMm = Math.Round(Math.Max(1.0, maxB - minY), 2, MidpointRounding.AwayFromZero),
                        FontFamily = items[i].FontFamily,
                        FontSizePt = items[i].FontSizePt,
                        IsBold = items[i].IsBold,
                        IsItalic = items[i].IsItalic,
                        Rotation = items[i].Rotation,
                        IsMultiLine = endIdx > i
                    };
                    return true;
                }
            }

            return false;
        }

        private static bool TryMatchEmfBarcode(
            List<EmfLayoutItem> items,
            bool[] consumed,
            bool is2D,
            string expectedHri,
            out EmfLayoutItem matchedBar,
            out EmfLayoutItem? matchedHri)
        {
            matchedBar = null!;
            matchedHri = null;
            if (items.Count == 0)
            {
                return false;
            }

            // Prefer matching 2D vs 1D aspect ratio first, then fall back to next available barcode block
            int chosenIdx = -1;
            for (int pass = 0; pass < 2 && chosenIdx < 0; pass++)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (consumed[i] || items[i].Kind != EmfLayoutItemKind.Barcode) continue;
                    if (pass == 0)
                    {
                        double ratio = items[i].HeightMm > 0 ? items[i].WidthMm / items[i].HeightMm : 1.0;
                        bool looks2D = ratio >= 0.65 && ratio <= 1.55;
                        if (is2D != looks2D) continue;
                    }

                    chosenIdx = i;
                    break;
                }
            }

            if (chosenIdx < 0)
            {
                return false;
            }

            consumed[chosenIdx] = true;
            matchedBar = items[chosenIdx];

            // Detect whether an immediately following (or nearby) Text run is this barcode's Human Readable Text
            if (!is2D && !string.IsNullOrWhiteSpace(expectedHri))
            {
                var normHri = RemoveWhitespace(expectedHri);
                var barL = matchedBar.XMm;
                var barR = matchedBar.XMm + matchedBar.WidthMm;
                var barT = matchedBar.YMm;
                var barB = matchedBar.YMm + matchedBar.HeightMm;

                for (int j = 0; j < items.Count; j++)
                {
                    if (consumed[j] || items[j].Kind != EmfLayoutItemKind.Text) continue;
                    var cand = items[j];
                    if (!string.Equals(RemoveWhitespace(cand.Text), normHri, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    bool horizontalOverlap = cand.XMm <= barR + 3.0 && (cand.XMm + cand.WidthMm) >= barL - 3.0;
                    bool verticalClose = (cand.YMm >= barB - 1.0 && cand.YMm <= barB + 5.0) ||
                                         ((cand.YMm + cand.HeightMm) <= barT + 1.0 && (cand.YMm + cand.HeightMm) >= barT - 5.0);
                    if (horizontalOverlap && verticalClose)
                    {
                        consumed[j] = true;
                        matchedHri = cand;
                        break;
                    }
                }
            }

            return true;
        }

        private static string RemoveWhitespace(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (!char.IsWhiteSpace(s[i])) sb.Append(s[i]);
            }
            return sb.ToString();
        }

        private static BarcodeSymbology MapSymbology(string? subType)
        {
            if (string.IsNullOrWhiteSpace(subType)) return BarcodeSymbology.Code128;
            var s = subType!.Trim();
            if (s.IndexOf("GS1 DataMatrix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("GS1 Data Matrix", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Gs1DataMatrix;
            if (s.IndexOf("Data Matrix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("DataMatrix", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.DataMatrix;
            if (s.IndexOf("GS1 QR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("GS1-QR", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Gs1QrCode;
            if (s.IndexOf("QR", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.QrCode;
            if (s.IndexOf("Aztec", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Aztec;
            if (s.IndexOf("PDF417", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Pdf417;
            if (s.IndexOf("GS1-128", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("EAN-128", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Gs1_128;
            if (s.IndexOf("Code 93", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Code93", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Code93;
            if (s.IndexOf("Code 39", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Code39", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Code39;
            if (s.IndexOf("Codabar", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Codabar;
            if (s.IndexOf("MSI", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Msi;
            if (s.IndexOf("Plessey", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Plessey;
            if (s.IndexOf("EAN-13", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Ean13;
            if (s.IndexOf("EAN-8", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Ean8;
            if (s.IndexOf("UPC-A", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.UpcA;
            if (s.IndexOf("UPC-E", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.UpcE;
            if (s.IndexOf("ITF-14", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Itf14;
            if (s.IndexOf("Interleaved 2-of-5", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Interleaved 2 of 5", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.Equals(s, "ITF", StringComparison.OrdinalIgnoreCase)) return BarcodeSymbology.Interleaved2Of5;
            return BarcodeSymbology.Code128;
        }

        private static bool ParseXmlBoolAttrOrElement(XElement container, string[] names, bool defaultValue)
        {
            foreach (var name in names)
            {
                var raw = container.Attribute(name)?.Value
                    ?? container.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var trimmed = raw!.Trim();
                if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) || trimmed == "1" || string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) || trimmed == "0" || string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return defaultValue;
        }
    }
}
