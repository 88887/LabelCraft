using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;
using AutoLabel.Mcp.Protocol;
using AutoLabel.Mcp.Security;

namespace AutoLabel.Mcp.Services
{
    internal static class McpToolSchemas
    {
        public static IReadOnlyList<McpToolDefinition> CreateToolDefinitions()
        {
            return new List<McpToolDefinition>
            {
                new McpToolDefinition
                {
                    Name = "get_label_schema",
                    Description = "返回 AutoLabel .albl 标签模板的 JSON 结构、枚举值、字段与元素约束、增量修改补丁格式及稳定错误码清单。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {},
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "inspect_label",
                    Description = "只读检查工作区内的 .albl 模板结构、字段定义、画布元素、设计态指纹及当前运行态（上次输入与流水号进度）。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "templatePath": {
                          "type": "string",
                          "description": "工作区内的模板路径（相对工作区根目录或根内绝对路径）。"
                        }
                      },
                      "required": ["templatePath"],
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "create_label",
                    Description = "在工作区内创建并原子保存 .albl 模板，同时返回真实渲染的 PNG 预览图（标准 MCP image 内容块）。默认拒绝覆盖已有文件。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "templatePath": { "type": "string", "description": "工作区内的目标 .albl 路径。" },
                        "template": {
                          "type": "object",
                          "description": "LabelTemplate 结构（含 name、page、calibrationOffset、fields、elements）。"
                        },
                        "overwrite": { "type": "boolean", "default": false, "description": "是否允许覆盖已有文件，默认 false。" },
                        "previewDpi": { "type": "integer", "default": 203, "minimum": 1, "description": "返回预览图的渲染 DPI，默认 203。" },
                        "previewFieldValues": {
                          "type": "object",
                          "additionalProperties": { "type": "string" },
                          "description": "可选：仅用于初始预览渲染的字段传值，不写入运行态。"
                        }
                      },
                      "required": ["templatePath", "template"],
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "update_label",
                    Description = "在跨进程锁内增量调整既有 .albl 模板，自动保护磁盘最新运行态（流水号与上次输入）并支持设计态指纹冲突检测，原子保存后返回最新 PNG 预览图。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "templatePath": { "type": "string", "description": "工作区内的目标 .albl 路径。" },
                        "expectedDesignFingerprint": { "type": "string", "description": "必填：来自 inspect_label/create_label/update_label 的设计态指纹；若缺失或与磁盘不一致则拒绝覆盖。" },
                        "expectedTemplateId": { "type": "string", "description": "可选：期望的 TemplateId（GUID）。" },
                        "patch": {
                          "type": "object",
                          "description": "增量修改补丁：支持 name、page、calibrationOffset、upsertFields、removeFieldIds、upsertElements、patchElements、removeElementIds。"
                        },
                        "previewDpi": { "type": "integer", "default": 203, "minimum": 1, "description": "返回预览图的渲染 DPI，默认 203。" },
                        "previewFieldValues": {
                          "type": "object",
                          "additionalProperties": { "type": "string" },
                          "description": "可选：仅用于本次预览渲染的字段传值，不写入运行态。"
                        }
                      },
                      "required": ["templatePath", "expectedDesignFingerprint", "patch"],
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "render_label_preview",
                    Description = "只读渲染单张标签预览图（标准 MCP image PNG 内容块），不修改模板文件、不写回上次输入、不推进流水号进度。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "templatePath": { "type": "string", "description": "工作区内的模板路径。" },
                        "fieldValues": {
                          "type": "object",
                          "additionalProperties": { "type": "string" },
                          "description": "可选：按 SDK 字段名传入的临时预览字段值（大小写不敏感）。"
                        },
                        "dpi": { "type": "integer", "default": 203, "minimum": 1, "description": "渲染分辨率 DPI，默认 203。" },
                        "maxWidthPx": { "type": "integer", "minimum": 1, "description": "可选：缩略图最大宽度（像素），仅缩小不放大。" },
                        "maxHeightPx": { "type": "integer", "minimum": 1, "description": "可选：缩略图最大高度（像素），仅缩小不放大。" },
                        "use1bpp": { "type": "boolean", "default": false, "description": "是否按 1bpp 纯黑白打印模式渲染，默认 false。" },
                        "strictValidation": { "type": "boolean", "default": true, "description": "是否启用严格前置与渲染校验，默认 true。" }
                      },
                      "required": ["templatePath"],
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "list_printers",
                    Description = "枚举本机已安装的 Windows 打印机及其分辨率、纸张尺寸与就绪状态。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {},
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "print_label",
                    Description = "直接复用 PrintPipeline 执行前置校验、1:1 DPI 1bpp 渲染、流水号先原子落盘再提交队列（队列拒绝不回退）。不设额外份数上限或 confirm 参数。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "templatePath": { "type": "string", "description": "工作区内的模板路径。" },
                        "printerName": { "type": "string", "description": "目标本机打印机名称。" },
                        "mode": {
                          "type": "string",
                          "enum": ["FixedContent", "SerialIncrement", "SdkFixedSerial"],
                          "default": "FixedContent",
                          "description": "打印模式：FixedContent（固定内容）、SerialIncrement（流水号递增并落盘）、SdkFixedSerial（固定当前流水号不递增不写回）。"
                        },
                        "fixedQuantity": { "type": "integer", "default": 1, "minimum": 1, "description": "FixedContent / SdkFixedSerial 模式打印份数（正整数，无额外上限）。" },
                        "serialCount": { "type": "integer", "default": 1, "minimum": 1, "description": "SerialIncrement 模式流水号个数（正整数，无额外上限）。" },
                        "copiesPerSerial": { "type": "integer", "default": 1, "minimum": 1, "description": "SerialIncrement 模式每号份数（正整数，无额外上限）。" },
                        "fieldValues": {
                          "type": "object",
                          "additionalProperties": { "type": "string" },
                          "description": "可选：按 SDK 字段名传入的字段值（大小写不敏感）。"
                        },
                        "manualSerialStarts": {
                          "type": "object",
                          "additionalProperties": { "type": "integer" },
                          "description": "可选：按流水号字段 Id 指定本次手改起始号。"
                        },
                        "serialRuleConfirmations": {
                          "type": "object",
                          "description": "可选：按流水号字段 Id 提供与当前锁内规则与进度匹配的规则变更确认。"
                        },
                        "persistManualInputs": {
                          "type": "boolean",
                          "default": false,
                          "description": "可选：非 SdkFixedSerial 模式下是否写回本次人工输入至 lastManualValues，默认 false。"
                        }
                      },
                      "required": ["templatePath", "printerName"],
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "analyze_bartender_template",
                    Description = "只读分析工作区白名单内的 BarTender 模板副本（.btw 或 BTXML .xml），绝不修改源文件且绝不向工作区写入任何文件（本机 SDK 探测 .btw 时仅在工作区外的隔离临时目录创建只读副本并在完成后清理）；返回源 SHA-256、解析模式（btxml / bartender_sdk / fallback_unparsed）、dimensionsExtracted、extractedPage（未提取时为 null）、defaultDraftPage（80×50 mm）、命名数据源、文字/条码对象摘要及完整风险清单。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "sourcePath": {
                          "type": "string",
                          "description": "工作区内的 BarTender 源文件副本路径（.btw 或 BTXML .xml）。"
                        }
                      },
                      "required": ["sourcePath"],
                      "additionalProperties": false
                    }
                    """)
                },
                new McpToolDefinition
                {
                    Name = "convert_bartender_template",
                    Description = "只读解析工作区白名单内的 BarTender 模板副本（.btw 或 BTXML .xml），无需确认参数直接生成并原子保存 .albl 草稿，返回结构化摘要、源 SHA-256、设计态指纹、完整风险清单及真实渲染 PNG 预览图（标准 MCP image 内容块）。禁止覆盖源文件，默认拒绝覆盖已有目标文件。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "sourcePath": {
                          "type": "string",
                          "description": "工作区内的 BarTender 源文件副本路径（.btw 或 BTXML .xml，只读访问）。"
                        },
                        "outputPath": {
                          "type": "string",
                          "description": "工作区内的目标 .albl 输出路径（严禁与 sourcePath 相同）。"
                        },
                        "templateName": {
                          "type": "string",
                          "description": "可选：覆盖生成的模板名称。"
                        },
                        "labelWidthMm": {
                          "type": "number",
                          "exclusiveMinimum": 0,
                          "description": "可选：覆盖标签宽度（mm）。"
                        },
                        "labelHeightMm": {
                          "type": "number",
                          "exclusiveMinimum": 0,
                          "description": "可选：覆盖标签高度（mm）。"
                        },
                        "includeSerialField": {
                          "type": "boolean",
                          "description": "可选：是否在草稿中配置流水号字段（未显式传值但传入了任意流水号参数时自动启用）。"
                        },
                        "serialFieldName": {
                          "type": "string",
                          "description": "可选：流水号字段名称，默认 SN。"
                        },
                        "serialPrefix": {
                          "type": "string",
                          "description": "可选：流水号前缀，默认空字符串。"
                        },
                        "serialSuffix": {
                          "type": "string",
                          "description": "可选：流水号后缀，默认空字符串。"
                        },
                        "serialDigitLength": {
                          "type": "integer",
                          "minimum": 1,
                          "maximum": 18,
                          "description": "可选：流水号数字位数（1~18），默认 4。"
                        },
                        "initialSerialStart": {
                          "type": "integer",
                          "minimum": 0,
                          "description": "可选：流水号首批起始号（>=0 且不超过位数上限），默认 1。"
                        },
                        "overwrite": {
                          "type": "boolean",
                          "default": false,
                          "description": "是否允许覆盖已有目标 .albl 文件，默认 false。"
                        },
                        "previewDpi": {
                          "type": "integer",
                          "default": 203,
                          "minimum": 1,
                          "description": "返回预览图的渲染 DPI，默认 203。"
                        }
                      },
                      "required": ["sourcePath", "outputPath"],
                      "additionalProperties": false
                    }
                    """)
                }
            };
        }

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
                        text = "requires segments (list of DataSegment), fontFamily (installed Windows font), fontSizePt > 0",
                        barcode = "requires symbology, segments (list of DataSegment); 1D default xDimensionMm=0.30, 2D default xDimensionMm=0.40",
                        rect = "supports 18 ShapeKind geometries, 4 ShapeDashStyle, isFilled (1bpp solid black)"
                    }
                },
                enums = new
                {
                    fieldSourceType = Enum.GetNames(typeof(FieldSourceType)),
                    rotationDegrees = Enum.GetNames(typeof(RotationDegrees)),
                    textAlignment = Enum.GetNames(typeof(TextAlignment)),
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
                    segmentValueType = Enum.GetNames(typeof(SegmentValueType)),
                    segmentCharacterFilter = Enum.GetNames(typeof(SegmentCharacterFilter)),
                    textCaseMode = Enum.GetNames(typeof(TextCaseMode)),
                    truncateMode = Enum.GetNames(typeof(TruncateMode)),
                    suppressionMode = Enum.GetNames(typeof(SuppressionMode)),
                    paddingDirection = Enum.GetNames(typeof(PaddingDirection)),
                    serialResetPolicy = Enum.GetNames(typeof(SerialResetPolicy)),
                    printMode = Enum.GetNames(typeof(PrintMode))
                },
                updatePatchFields = new[]
                {
                    "name",
                    "page",
                    "calibrationOffset",
                    "upsertFields",
                    "removeFieldIds",
                    "upsertElements",
                    "patchElements",
                    "removeElementIds"
                },
                bartenderMigration = new
                {
                    tools = new[] { "analyze_bartender_template", "convert_bartender_template" },
                    supportedSourceExtensions = new[] { ".btw", ".xml" },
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
                errorCodes = Enum.GetValues(typeof(AutoLabelErrorCode))
                    .Cast<AutoLabelErrorCode>()
                    .Where(c => c != AutoLabelErrorCode.None)
                    .Select(c => new
                    {
                        code = McpErrorSanitizer.ToErrorCodeString(c),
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

        private static JsonElement ParseSchema(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
    }
}
