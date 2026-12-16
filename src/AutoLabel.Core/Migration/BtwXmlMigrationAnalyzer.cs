using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;

namespace AutoLabel.Core.Migration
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
        public LoadedTemplate DraftTemplate { get; set; } = new LoadedTemplate();
        public List<string> ExtractedNamedDataSources { get; } = new List<string>();
        public List<MigrationRiskItem> Risks { get; } = new List<MigrationRiskItem>();
        public int TextObjectCount { get; set; }
        public int BarcodeObjectCount { get; set; }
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
            bool presetDimensionsExtracted = false)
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
                    presetDimensionsExtracted);
            }
        }

        public BtwMigrationDraftResult AnalyzeBtxmlResponseStream(
            Stream xmlStream,
            string sourceFileName,
            double defaultWidthMm = 80.0,
            double defaultHeightMm = 50.0,
            bool presetDimensionsExtracted = false)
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

            // Try to extract actual label dimensions from BTXML <Summary><LabelWidth>/<LabelHeight> (units: 1/1000 inch)
            var summary = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Summary");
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
                        Page = new PageSetup { LabelWidthMm = labelWidthMm, LabelHeightMm = labelHeightMm, Columns = 1 }
                    }
                }
            };

            var seenNamed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var objects = doc.Descendants().Where(e => e.Name.LocalName == "Object").ToList();
            double xCursor = 3.0;
            double yCursor = 3.0;
            var maxColWidth = Math.Max(20.0, (labelWidthMm / 2.0) - 4.0);

            foreach (var obj in objects)
            {
                var objName = obj.Attribute("Name")?.Value ?? "UnnamedObject";
                var objType = obj.Attribute("Type")?.Value ?? string.Empty;
                var subStrings = obj.Descendants().Where(e => e.Name.LocalName == "SubString").ToList();

                var segments = new List<DataSegment>();
                var hasVbScript = false;
                var hasObjectRef = false;

                foreach (var ss in subStrings)
                {
                    var ssType = ss.Attribute("Type")?.Value ?? string.Empty;
                    var ssName = ss.Attribute("Sharename")?.Value ?? ss.Attribute("Name")?.Value;
                    var ssValue = ss.Descendants().FirstOrDefault(e => e.Name.LocalName == "Value")?.Value ?? string.Empty;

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
                        var fieldId = "f_" + ssName!.ToLowerInvariant();
                        if (seenNamed.Add(ssName!))
                        {
                            result.ExtractedNamedDataSources.Add(ssName!);
                            result.DraftTemplate.Template.Fields.Add(new TemplateField
                            {
                                Id = fieldId,
                                DisplayName = ssName,
                                SourceType = FieldSourceType.ManualInput,
                                SdkFieldName = ssName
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

                if (hasVbScript)
                {
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = objName,
                        RiskType = "VBScript",
                        Description = $"对象「{objName}」包含 VBScript 数据源，需人工复核并改为 AutoLabel 字段组合规则。"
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
                    var is2D = symbology == BarcodeSymbology.QrCode ||
                               symbology == BarcodeSymbology.DataMatrix ||
                               symbology == BarcodeSymbology.Gs1DataMatrix;
                    var elW = is2D ? Math.Min(16.0, maxColWidth) : Math.Min(36.0, maxColWidth);
                    var elH = is2D ? 16.0 : 8.0;

                    if (yCursor + elH > labelHeightMm - 2.0 && xCursor < labelWidthMm / 2.0)
                    {
                        xCursor = Math.Round((labelWidthMm / 2.0) + 2.0, 2);
                        yCursor = 3.0;
                    }

                    result.DraftTemplate.Template.Elements.Add(new BarcodeElement
                    {
                        XMm = xCursor,
                        YMm = yCursor,
                        WidthMm = elW,
                        HeightMm = elH,
                        Symbology = symbology,
                        ShowHumanReadableText = !is2D,
                        Segments = segments
                    });
                    yCursor = Math.Round(yCursor + elH + 2.0, 2);
                }
                else if (objType.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.TextObjectCount++;
                    var elW = Math.Min(36.0, maxColWidth);
                    var elH = 4.5;

                    if (yCursor + elH > labelHeightMm - 2.0 && xCursor < labelWidthMm / 2.0)
                    {
                        xCursor = Math.Round((labelWidthMm / 2.0) + 2.0, 2);
                        yCursor = 3.0;
                    }

                    result.DraftTemplate.Template.Elements.Add(new TextElement
                    {
                        XMm = xCursor,
                        YMm = yCursor,
                        WidthMm = elW,
                        HeightMm = elH,
                        FontFamily = "Arial",
                        FontSizePt = 8,
                        Segments = segments
                    });
                    yCursor = Math.Round(yCursor + elH + 1.2, 2);
                }
            }

            return result;
        }

        private static BarcodeSymbology MapSymbology(string? subType)
        {
            if (string.IsNullOrWhiteSpace(subType)) return BarcodeSymbology.Code128;
            var s = subType!.Trim();
            if (s.IndexOf("GS1 DataMatrix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("GS1 Data Matrix", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Gs1DataMatrix;
            if (s.IndexOf("Data Matrix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("DataMatrix", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.DataMatrix;
            if (s.IndexOf("QR", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.QrCode;
            if (s.IndexOf("PDF417", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Pdf417;
            if (s.IndexOf("GS1-128", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("EAN-128", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Gs1_128;
            if (s.IndexOf("Code 39", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Code39", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Code39;
            if (s.IndexOf("EAN-13", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Ean13;
            if (s.IndexOf("EAN-8", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Ean8;
            if (s.IndexOf("UPC-A", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.UpcA;
            if (s.IndexOf("UPC-E", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.UpcE;
            if (s.IndexOf("ITF-14", StringComparison.OrdinalIgnoreCase) >= 0) return BarcodeSymbology.Itf14;
            return BarcodeSymbology.Code128;
        }
    }
}
