using System;
using System.Linq;
using System.Text.Json;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Editing
{
    public static class LabelSchemaBuilder
    {
        public static object BuildLabelSchemaDocument()
        {
            return new
            {
                maxSupportedSchemaVersion = TemplateManifest.MaxSupportedSchemaVersion,
                elementTypeDiscriminator = "type",
                elementTypes = new[] { "text", "barcode", "image", "line", "rect" },
                constraints = new
                {
                    page = new
                    {
                        labelWidthMm = "> 0 (finite double)",
                        labelHeightMm = "> 0 (finite double)",
                        columns = ">= 1 (integer)",
                        columnGapMm = ">= 0 (finite double)",
                        rowGapMm = ">= 0 (finite double)"
                    },
                    calibrationOffset = new
                    {
                        offsetXMm = "finite double",
                        offsetYMm = "finite double"
                    },
                    elements = new
                    {
                        widthMm = "> 0 (finite double)",
                        heightMm = "> 0 (finite double)",
                        layerId = "optional owning layer ID (schemaVersion=11 when explicitly set; omitted maps to bottommost default layer)",
                        text = "requires segments (list of DataSegment), fontFamily (installed Windows font), fontSizePt > 0; optional T2.22 P0 (schemaVersion=10): isUnderline, isStrikethrough, fontScaleXPercent (25..400, default 100), letterSpacingMm (-5..20, default 0), invertColors, verticalAlignment (Top/Center/Bottom), autoFitMode (None/ShrinkFontSize/ShrinkScaleX/ShrinkFontSizeThenScaleX), autoFitMinFontSizePt, autoFitMinScaleXPercent (25..100), borderEnabled, borderWidthMm, borderDashStyle, borderCornerRadiusMm, borderPaddingMm",
                        barcode = "requires symbology, segments (list of DataSegment); 1D default xDimensionMm=0.30, 2D default xDimensionMm=0.40",
                        line = "uses strokeThicknessMm (> 0), isHorizontal (bool), optional orientation (Horizontal/Vertical/DiagonalTopLeftToBottomRight/DiagonalBottomLeftToTopRight; diagonal requires schemaVersion=7)",
                        rect = "supports 18 ShapeKind geometries, 4 ShapeDashStyle, isFilled (1bpp solid black)"
                    },
                    layers = new
                    {
                        ordering = "index 0 is bottommost, higher index is topmost; layer order takes precedence over element zIndex",
                        schemaVersion = "schemaVersion=11 when multiple layers, non-default layer properties, or explicit element layerId are used",
                        designOpacity = "0.1..1.0 (design canvas preview only; ignored during printing)",
                        printMode = "Always / Never (pre-printed reference) / Conditional (requires non-empty printWhen rules)"
                    }
                },
                textProperties = new[]
                {
                    "segments", "fontFamily", "fontSizePt", "isBold", "isItalic", "alignment", "lineSpacing", "wordWrap",
                    "isUnderline", "isStrikethrough", "fontScaleXPercent", "letterSpacingMm", "invertColors",
                    "verticalAlignment", "autoFitMode", "autoFitMinFontSizePt", "autoFitMinScaleXPercent",
                    "borderEnabled", "borderWidthMm", "borderDashStyle", "borderCornerRadiusMm", "borderPaddingMm"
                },
                enums = new
                {
                    fieldSourceType = Enum.GetNames(typeof(FieldSourceType)),
                    rotationDegrees = Enum.GetNames(typeof(RotationDegrees)),
                    textAlignment = Enum.GetNames(typeof(TextAlignment)),
                    textVerticalAlignment = Enum.GetNames(typeof(TextVerticalAlignment)),
                    textAutoFitMode = Enum.GetNames(typeof(TextAutoFitMode)),
                    barcodeSymbology = Enum.GetNames(typeof(BarcodeSymbology)),
                    hriPosition = Enum.GetNames(typeof(HriPosition)),
                    barcodeHriAlignment = Enum.GetNames(typeof(BarcodeHriAlignment)),
                    qrStartMode = Enum.GetNames(typeof(QrStartMode)),
                    qrErrorCorrectionLevel = Enum.GetNames(typeof(QrErrorCorrectionLevel)),
                    barcodeTextEncoding = Enum.GetNames(typeof(BarcodeTextEncoding)),
                    dataMatrixShapeMode = Enum.GetNames(typeof(DataMatrixShapeMode)),
                    dataMatrixPrefixMode = Enum.GetNames(typeof(DataMatrixPrefixMode)),
                    code128CodeSetMode = Enum.GetNames(typeof(Code128CodeSetMode)),
                    itf14BearerBarMode = Enum.GetNames(typeof(Itf14BearerBarMode)),
                    shapeKind = Enum.GetNames(typeof(ShapeKind)),
                    shapeDashStyle = Enum.GetNames(typeof(ShapeDashStyle)),
                    shapeArcClosure = Enum.GetNames(typeof(ShapeArcClosure)),
                    lineOrientation = Enum.GetNames(typeof(LineOrientation)),
                    segmentValueType = Enum.GetNames(typeof(SegmentValueType)),
                    segmentCharacterFilter = Enum.GetNames(typeof(SegmentCharacterFilter)),
                    textCaseMode = Enum.GetNames(typeof(TextCaseMode)),
                    truncateMode = Enum.GetNames(typeof(TruncateMode)),
                    suppressionMode = Enum.GetNames(typeof(SuppressionMode)),
                    paddingDirection = Enum.GetNames(typeof(PaddingDirection)),
                    serialResetPolicy = Enum.GetNames(typeof(SerialResetPolicy)),
                    printMode = Enum.GetNames(typeof(PrintMode)),
                    layerPrintMode = Enum.GetNames(typeof(LayerPrintMode)),
                    layerConditionLogicalOperator = Enum.GetNames(typeof(LayerConditionLogicalOperator)),
                    layerConditionOperator = Enum.GetNames(typeof(LayerConditionOperator))
                },
                layerProperties = new[]
                {
                    "id", "name", "isVisible", "isLocked", "printMode", "designOpacity", "notes", "printWhen"
                },
                updatePatchFields = new[]
                {
                    "name",
                    "page",
                    "calibrationOffset",
                    "layers",
                    "upsertLayers",
                    "removeLayerIds",
                    "upsertFields",
                    "removeFieldIds",
                    "upsertElements",
                    "patchElements",
                    "removeElementIds"
                },
                bartenderMigration = new
                {
                    tools = new[] { "analyze_bartender_template", "convert_bartender_template", "export_albl_to_bartender" },
                    supportedSourceExtensions = new[] { ".btw", ".xml" },
                    exportTargetVersions = new[] { "2016R1", "10.1" },
                    exportDefaultDpi = 300,
                    exportIsStaticRasterImageOnly = true,
                    parseModes = new[] { "btxml", "bartender_sdk", "fallback_unparsed" },
                    requiresConfirmationParameter = false,
                    forbidsSameSourceAndOutputPath = true,
                    defaultOverwrite = false,
                    defaultPreviewDpi = 203,
                    defaultDraftPageMm = new { labelWidthMm = 80.0, labelHeightMm = 50.0 },
                    convertOptionalParameters = new[]
                    {
                        "templateName",
                        "labelWidthMm",
                        "labelHeightMm",
                        "includeSerialField",
                        "serialFieldName",
                        "serialPrefix",
                        "serialSuffix",
                        "serialDigitLength",
                        "initialSerialStart",
                        "overwrite",
                        "previewDpi"
                    }
                },
                errorCodes = Enum.GetValues(typeof(LabelCraftErrorCode))
                    .Cast<LabelCraftErrorCode>()
                    .Where(c => c != LabelCraftErrorCode.None)
                    .Select(c => new
                    {
                        code = TemplateEditingHelper.ToErrorCodeString(c),
                        name = c.ToString()
                    })
                    .ToArray(),
                minimalCreateExample = new
                {
                    templatePath = "demo.albl",
                    template = new
                    {
                        name = "Demo Label",
                        page = new { labelWidthMm = 80.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                        calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                        fields = new object[]
                        {
                            new { id = "f_pn", displayName = "PN", sourceType = "ManualInput", sdkFieldName = "PN", isRequired = true, defaultValue = "P12345" }
                        },
                        elements = new object[]
                        {
                            new
                            {
                                type = "text",
                                id = "el_title",
                                name = "文本 1",
                                xMm = 4.0,
                                yMm = 4.0,
                                widthMm = 72.0,
                                heightMm = 10.0,
                                fontFamily = "Arial",
                                fontSizePt = 11.0,
                                isBold = true,
                                segments = new object[]
                                {
                                    new { isFieldReference = false, value = "PN: " },
                                    new { isFieldReference = true, value = "f_pn" }
                                }
                            },
                            new
                            {
                                type = "barcode",
                                id = "el_bc",
                                name = "条码 1",
                                xMm = 4.0,
                                yMm = 18.0,
                                widthMm = 72.0,
                                heightMm = 20.0,
                                symbology = "Code128",
                                showHumanReadableText = true,
                                segments = new object[]
                                {
                                    new { isFieldReference = true, value = "f_pn" }
                                }
                            }
                        }
                    }
                }
            };
        }

        public static string BuildCompactAiSchemaJson()
        {
            var compact = new
            {
                elementTypeDiscriminator = "type",
                elementTypes = new[] { "text", "barcode", "image", "line", "rect" },
                patchFields = new[]
                {
                    "name",
                    "page",
                    "calibrationOffset",
                    "layers",
                    "upsertLayers",
                    "removeLayerIds",
                    "upsertFields",
                    "removeFieldIds",
                    "upsertElements",
                    "patchElements",
                    "removeElementIds"
                },
                layerProperties = new[]
                {
                    "id", "name", "isVisible", "isLocked", "printMode", "designOpacity", "notes", "printWhen"
                },
                textProperties = new[]
                {
                    "segments", "fontFamily", "fontSizePt", "isBold", "isItalic", "alignment", "lineSpacing", "wordWrap",
                    "isUnderline", "isStrikethrough", "fontScaleXPercent", "letterSpacingMm", "invertColors",
                    "verticalAlignment", "autoFitMode", "autoFitMinFontSizePt", "autoFitMinScaleXPercent",
                    "borderEnabled", "borderWidthMm", "borderDashStyle", "borderCornerRadiusMm", "borderPaddingMm"
                },
                enums = new
                {
                    fieldSourceType = Enum.GetNames(typeof(FieldSourceType)),
                    rotationDegrees = Enum.GetNames(typeof(RotationDegrees)),
                    textAlignment = Enum.GetNames(typeof(TextAlignment)),
                    textVerticalAlignment = Enum.GetNames(typeof(TextVerticalAlignment)),
                    textAutoFitMode = Enum.GetNames(typeof(TextAutoFitMode)),
                    barcodeSymbology = Enum.GetNames(typeof(BarcodeSymbology)),
                    hriPosition = Enum.GetNames(typeof(HriPosition)),
                    shapeKind = Enum.GetNames(typeof(ShapeKind)),
                    shapeDashStyle = Enum.GetNames(typeof(ShapeDashStyle)),
                    layerPrintMode = Enum.GetNames(typeof(LayerPrintMode)),
                    layerConditionLogicalOperator = Enum.GetNames(typeof(LayerConditionLogicalOperator)),
                    layerConditionOperator = Enum.GetNames(typeof(LayerConditionOperator))
                },
                rules = new[]
                {
                    "All coordinates (xMm, yMm, widthMm, heightMm) are in millimeters and must stay within page bounds (labelWidthMm x labelHeightMm).",
                    "TextElement uses segments: [{ isFieldReference: false, value: 'literal' }, { isFieldReference: true, value: 'fieldId' }].",
                    "BarcodeElement uses symbology (e.g., Code128, QRCode, DataMatrix, EAN13) and segments.",
                    "ImageElement references pre-registered assetFileName (assetId) only; NEVER output base64 image data.",
                    "Use fonts from the provided installedFonts list (default Arial / Microsoft YaHei)."
                }
            };

            return JsonSerializer.Serialize(compact, TemplateEditingHelper.ModelJsonOptions);
        }
    }
}
