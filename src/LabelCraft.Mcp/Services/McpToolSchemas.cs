using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;

namespace LabelCraft.Mcp.Services
{
    internal static class McpToolSchemas
    {
        private const string RelativePathGuidance = "直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。";

        public static IReadOnlyList<McpToolDefinition> CreateToolDefinitions()
        {
            return new List<McpToolDefinition>
            {
                new McpToolDefinition
                {
                    Name = "get_label_schema",
                    Description = "返回 LabelCraft .albl 标签模板的完整 JSON 结构、5 类元素全部可编辑属性清单、枚举值、字段与子字符串约束、增量修改补丁格式、路径使用引导及稳定错误码清单。",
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
                          "description": "工作区内的目标 .albl 模板路径。直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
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
                        "templatePath": {
                          "type": "string",
                          "description": "工作区内的目标 .albl 路径。直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
                        },
                        "template": {
                          "type": "object",
                          "description": "LabelTemplate 结构（含 name、page、calibrationOffset、fields、elements）。不确定的属性名可先调用 get_label_schema 查询。",
                          "required": ["page", "elements"],
                          "properties": {
                            "name": { "type": "string", "description": "模板显示名称。" },
                            "page": {
                              "type": "object",
                              "description": "页面与纸张规格（mm）。totalRowWidthMm 为只读计算属性，传入时自动忽略。",
                              "required": ["labelWidthMm", "labelHeightMm"],
                              "properties": {
                                "labelWidthMm": { "type": "number", "exclusiveMinimum": 0, "description": "单枚标签宽度（mm，> 0）。" },
                                "labelHeightMm": { "type": "number", "exclusiveMinimum": 0, "description": "单枚标签高度（mm，> 0）。" },
                                "columns": { "type": "integer", "minimum": 1, "default": 1, "description": "多排/多列排数（>= 1）。" },
                                "columnGapMm": { "type": "number", "minimum": 0, "default": 0, "description": "列间距（mm，>= 0）。" },
                                "rowGapMm": { "type": "number", "minimum": 0, "default": 0, "description": "行间距（mm，>= 0）。" }
                              }
                            },
                            "calibrationOffset": {
                              "type": "object",
                              "description": "打印偏移微调（mm）。",
                              "properties": {
                                "offsetXMm": { "type": "number", "default": 0, "description": "水平偏移（mm）。" },
                                "offsetYMm": { "type": "number", "default": 0, "description": "垂直偏移（mm）。" }
                              }
                            },
                            "layers": {
                              "type": ["array", "null"],
                              "description": "可选：有序标签层列表（索引 0 为最底层，索引越大越靠顶层；启用多层/非默认属性/显式 layerId 时按需升至 Schema v11）。",
                              "items": {
                                "type": "object",
                                "properties": {
                                  "id": { "type": "string" },
                                  "name": { "type": "string" },
                                  "isVisible": { "type": "boolean", "default": true },
                                  "isLocked": { "type": "boolean", "default": false },
                                  "printMode": { "type": "string", "enum": ["Always", "Never", "Conditional"], "default": "Always" },
                                  "designOpacity": { "type": "number", "minimum": 0.1, "maximum": 1.0, "default": 1.0 },
                                  "notes": { "type": ["string", "null"] },
                                  "printWhen": {
                                    "type": ["object", "null"],
                                    "properties": {
                                      "logicalOperator": { "type": "string", "enum": ["And", "Or"] },
                                      "rules": {
                                        "type": "array",
                                        "items": {
                                          "type": "object",
                                          "properties": {
                                            "sourceName": { "type": "string" },
                                            "operator": { "type": "string", "enum": ["Equals", "NotEquals", "Contains", "NotContains", "IsEmpty", "IsNotEmpty", "GreaterThan", "GreaterThanOrEqual", "LessThan", "LessThanOrEqual"] },
                                            "compareValue": { "type": ["string", "null"] },
                                            "ignoreCase": { "type": "boolean" }
                                          }
                                        }
                                      }
                                    }
                                  }
                                }
                              }
                            },
                            "fields": {
                              "type": "array",
                              "description": "命名数据源/字段定义列表。",
                              "items": {
                                "type": "object",
                                "properties": {
                                  "id": { "type": "string", "description": "字段唯一 ID（如 f_pn、f_sn），供 segments 引用。" },
                                  "displayName": { "type": "string", "description": "字段显示名称。" },
                                  "description": { "type": ["string", "null"], "description": "可选：数据源描述/备注（纯空白归一化为 null）。" },
                                  "sourceType": { "type": "string", "enum": ["ManualInput", "CurrentDate", "CurrentTime", "SerialNumber"], "description": "数据源类型。" },
                                  "sdkFieldName": { "type": "string", "description": "ManualInput 的 SDK 外部传参字段名。" },
                                  "isRequired": { "type": "boolean", "description": "是否必填。" },
                                  "fixedLength": { "type": ["integer", "null"], "description": "可选：固定字符长度校验。" },
                                  "defaultValue": { "type": ["string", "null"], "description": "可选：默认值。" },
                                  "dateTimeFormat": { "type": ["string", "null"], "description": "CurrentDate/CurrentTime 的 .NET 日期时间格式串（如 yyyy-MM-dd）。" },
                                  "serialRule": {
                                    "type": ["object", "null"],
                                    "description": "SerialNumber 的流水号规则。",
                                    "properties": {
                                      "prefix": { "type": "string" },
                                      "suffix": { "type": "string" },
                                      "digitLength": { "type": "integer", "minimum": 1, "maximum": 18 },
                                      "initialStart": { "type": "integer", "minimum": 0 },
                                      "step": { "type": ["integer", "null"], "minimum": 1 },
                                      "disableZeroPadding": { "type": "boolean" },
                                      "resetPolicy": { "type": "string", "enum": ["None", "Daily", "Monthly"] },
                                      "direction": { "type": "string", "enum": ["Ascending", "Descending"] },
                                      "radix": { "type": ["integer", "null"], "description": "10 / 34 / 36。" },
                                      "resetAt": { "type": ["integer", "null"] },
                                      "copiesPerNumber": { "type": ["integer", "null"], "minimum": 1 }
                                    }
                                  }
                                }
                              }
                            },
                            "elements": {
                              "type": "array",
                              "description": "画布元素列表，每项必须通过 type 鉴别符指定类型：text / barcode / line / rect / image。",
                              "items": {
                                "oneOf": [
                                  {
                                    "type": "object",
                                    "description": "文字元素（type=text）。",
                                    "required": ["type", "xMm", "yMm", "widthMm", "heightMm", "segments"],
                                    "properties": {
                                      "type": { "const": "text" },
                                      "id": { "type": "string" },
                                      "name": { "type": "string" },
                                      "xMm": { "type": "number" },
                                      "yMm": { "type": "number" },
                                      "widthMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "heightMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "rotation": { "type": "string", "enum": ["Deg0", "Deg90", "Deg180", "Deg270"] },
                                      "zIndex": { "type": "integer" },
                                      "layerId": { "type": ["string", "null"] },
                                      "fontFamily": { "type": "string", "default": "Arial" },
                                      "fontSizePt": { "type": "number", "exclusiveMinimum": 0, "default": 9.0 },
                                      "isBold": { "type": "boolean" },
                                      "isItalic": { "type": "boolean" },
                                      "alignment": { "type": "string", "enum": ["Left", "Center", "Right"] },
                                      "lineSpacing": { "type": "number", "default": 1.0 },
                                      "wordWrap": { "type": "boolean", "default": true },
                                      "isUnderline": { "type": "boolean", "default": false },
                                      "isStrikethrough": { "type": "boolean", "default": false },
                                      "fontScaleXPercent": { "type": "number", "minimum": 25, "maximum": 400, "default": 100 },
                                      "letterSpacingMm": { "type": "number", "minimum": -5, "maximum": 20, "default": 0 },
                                      "invertColors": { "type": "boolean", "default": false },
                                      "verticalAlignment": { "type": "string", "enum": ["Top", "Center", "Bottom"], "default": "Top" },
                                      "autoFitMode": { "type": "string", "enum": ["None", "ShrinkFontSize", "ShrinkScaleX", "ShrinkFontSizeThenScaleX"], "default": "None" },
                                      "autoFitMinFontSizePt": { "type": ["number", "null"], "exclusiveMinimum": 0 },
                                      "autoFitMinScaleXPercent": { "type": ["number", "null"], "minimum": 25, "maximum": 100 },
                                      "borderEnabled": { "type": "boolean", "default": false },
                                      "borderWidthMm": { "type": "number", "minimum": 0, "default": 0 },
                                      "borderDashStyle": { "type": "string", "enum": ["Solid", "Dash", "Dot", "DashDot"], "default": "Solid" },
                                      "borderCornerRadiusMm": { "type": "number", "minimum": 0, "default": 0 },
                                      "borderPaddingMm": { "type": "number", "minimum": 0, "default": 0 },
                                      "segments": {
                                        "type": "array",
                                        "description": "子字符串列表：固定文本 {isFieldReference:false, value:'...'}、字段引用 {isFieldReference:true, value:'fieldId'}、对象引用 {isObjectReference:true, value:'elementId'}、全局数据源 {isGlobalDataSourceReference:true, value:'globalId'}，可选 transform / dataType / serialRule / hriVisible。",
                                        "items": {
                                          "type": "object",
                                          "properties": {
                                            "isFieldReference": { "type": "boolean" },
                                            "isObjectReference": { "type": "boolean" },
                                            "isGlobalDataSourceReference": { "type": "boolean" },
                                            "globalDataSourceNameSnapshot": { "type": ["string", "null"] },
                                            "value": { "type": "string" },
                                            "hriVisible": { "type": ["boolean", "null"] },
                                            "transform": { "type": ["object", "null"] },
                                            "dataType": { "type": ["object", "null"] },
                                            "serialRule": { "type": ["object", "null"] }
                                          }
                                        }
                                      }
                                    }
                                  },
                                  {
                                    "type": "object",
                                    "description": "条码/二维码元素（type=barcode）。",
                                    "required": ["type", "xMm", "yMm", "widthMm", "heightMm", "symbology", "segments"],
                                    "properties": {
                                      "type": { "const": "barcode" },
                                      "id": { "type": "string" },
                                      "name": { "type": "string" },
                                      "xMm": { "type": "number" },
                                      "yMm": { "type": "number" },
                                      "widthMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "heightMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "rotation": { "type": "string", "enum": ["Deg0", "Deg90", "Deg180", "Deg270"] },
                                      "zIndex": { "type": "integer" },
                                      "layerId": { "type": ["string", "null"] },
                                      "symbology": { "type": "string", "enum": ["Code128", "Code39", "Ean13", "Ean8", "UpcA", "UpcE", "Itf14", "Gs1_128", "QrCode", "DataMatrix", "Gs1DataMatrix", "Pdf417", "Gs1QrCode", "Aztec", "Interleaved2Of5", "Code93", "Codabar", "Msi", "Plessey"] },
                                      "segments": { "type": "array", "items": { "type": "object" }, "description": "条码数据子字符串列表（同 text.segments，支持 hriVisible）。" },
                                      "showHumanReadableText": { "type": "boolean", "default": true },
                                      "hriPosition": { "type": "string", "enum": ["Bottom", "Top"] },
                                      "hriFontSizePt": { "type": "number", "default": 8.0 },
                                      "hriFontFamily": { "type": "string", "default": "Arial" },
                                      "hriAlignment": { "type": "string", "enum": ["Center", "Left", "Right"] },
                                      "hriOffsetXMm": { "type": "number" },
                                      "hriOffsetYMm": { "type": "number" },
                                      "hriIsBold": { "type": "boolean" },
                                      "hriIsItalic": { "type": "boolean" },
                                      "hriHideCheckDigit": { "type": "boolean" },
                                      "hriShowStartStop": { "type": "boolean" },
                                      "hriGs1Parentheses": { "type": "boolean" },
                                      "xDimensionMm": { "type": ["number", "null"] },
                                      "wideToNarrowRatio": { "type": ["number", "null"] },
                                      "code128CodeSet": { "type": "string", "enum": ["Auto", "CodeSetA", "CodeSetB", "CodeSetC"] },
                                      "code39FullAscii": { "type": "boolean" },
                                      "code39IncludeCheckDigit": { "type": "boolean" },
                                      "itf14BearerBar": { "type": "string", "enum": ["None", "TopBottom", "Rectangle"] },
                                      "eanUpcExtendGuardBars": { "type": "boolean" },
                                      "aztecErrorCorrectionPercent": { "type": "integer", "minimum": 5, "maximum": 95 },
                                      "aztecLayers": { "type": ["integer", "null"] },
                                      "codabarStartChar": { "type": "string", "enum": ["A", "B", "C", "D"] },
                                      "codabarStopChar": { "type": "string", "enum": ["A", "B", "C", "D"] },
                                      "itfIncludeCheckDigit": { "type": "boolean" },
                                      "qrVersion": { "type": ["integer", "null"] },
                                      "qrModel": { "type": ["integer", "null"] },
                                      "qrMaskPattern": { "type": ["integer", "null"] },
                                      "qrStartMode": { "type": "string", "enum": ["Auto", "Numeric", "Alphanumeric", "Binary", "Kanji"] },
                                      "qrErrorCorrection": { "type": "string", "enum": ["M", "L", "Q", "H"] },
                                      "textEncoding": { "type": "string", "enum": ["Utf8", "Gb2312", "ShiftJis", "Iso8859_1"] },
                                      "dataMatrixShape": { "type": "string", "enum": ["AutoSquare", "AutoRectangle", "FixedSize"] },
                                      "dataMatrixFixedWidth": { "type": ["integer", "null"] },
                                      "dataMatrixFixedHeight": { "type": ["integer", "null"] },
                                      "dataMatrixPrefix": { "type": "string", "enum": ["None", "Macro05", "Macro06", "Gs1Fnc1", "ReaderProgramming"] },
                                      "pdf417ErrorCorrectionLevel": { "type": ["integer", "null"] },
                                      "pdf417Columns": { "type": ["integer", "null"] },
                                      "pdf417Rows": { "type": ["integer", "null"] },
                                      "pdf417RowHeightMultiplier": { "type": ["integer", "null"] },
                                      "pdf417Compact": { "type": "boolean" },
                                      "invertColors": { "type": "boolean" },
                                      "barWidthReductionDots": { "type": "integer" },
                                      "borderEnabled": { "type": "boolean" },
                                      "borderWidthMm": { "type": "number" },
                                      "borderDashStyle": { "type": "string", "enum": ["Solid", "Dash", "Dot", "DashDot"] },
                                      "borderCornerRadiusMm": { "type": "number" },
                                      "borderPaddingMm": { "type": "number" },
                                      "printMethod": { "type": "string", "enum": ["Raster1Bpp", "Native"] }
                                    }
                                  },
                                  {
                                    "type": "object",
                                    "description": "线条/分隔线元素（type=line）。线宽属性名为 strokeThicknessMm（不是 strokeWidthMm）。",
                                    "required": ["type", "xMm", "yMm", "widthMm", "heightMm"],
                                    "properties": {
                                      "type": { "const": "line" },
                                      "id": { "type": "string" },
                                      "name": { "type": "string" },
                                      "xMm": { "type": "number" },
                                      "yMm": { "type": "number" },
                                      "widthMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "heightMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "rotation": { "type": "string", "enum": ["Deg0", "Deg90", "Deg180", "Deg270"] },
                                      "zIndex": { "type": "integer" },
                                      "layerId": { "type": ["string", "null"] },
                                      "strokeThicknessMm": { "type": "number", "exclusiveMinimum": 0, "default": 0.2 },
                                      "isHorizontal": { "type": "boolean", "default": true }
                                    }
                                  },
                                  {
                                    "type": "object",
                                    "description": "矩形与扩展形状元素（type=rect）。线宽属性名为 strokeThicknessMm，圆角为 cornerRadiusMm，多边形/星形边数为 sides。",
                                    "required": ["type", "xMm", "yMm", "widthMm", "heightMm"],
                                    "properties": {
                                      "type": { "const": "rect" },
                                      "id": { "type": "string" },
                                      "name": { "type": "string" },
                                      "xMm": { "type": "number" },
                                      "yMm": { "type": "number" },
                                      "widthMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "heightMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "rotation": { "type": "string", "enum": ["Deg0", "Deg90", "Deg180", "Deg270"] },
                                      "zIndex": { "type": "integer" },
                                      "layerId": { "type": ["string", "null"] },
                                      "strokeThicknessMm": { "type": "number", "exclusiveMinimum": 0, "default": 0.2 },
                                      "cornerRadiusMm": { "type": "number", "minimum": 0, "default": 0.0 },
                                      "shapeKind": { "type": "string", "enum": ["Rectangle", "RoundedRectangle", "ChamferedRectangle", "Ellipse", "Ring", "IsoscelesTriangle", "RightTriangle", "Trapezoid", "Parallelogram", "Cross", "Prohibition", "CornerBrackets", "LineArrow", "BlockArrow", "Arc", "Diamond", "RegularPolygon", "Star"] },
                                      "dashStyle": { "type": "string", "enum": ["Solid", "Dash", "Dot", "DashDot"] },
                                      "isFilled": { "type": "boolean" },
                                      "innerRatio": { "type": ["number", "null"] },
                                      "adjustRatio1": { "type": ["number", "null"] },
                                      "adjustRatio2": { "type": ["number", "null"] },
                                      "sides": { "type": ["integer", "null"], "description": "RegularPolygon/Star 的边数或顶点数。" },
                                      "arcStartAngleDeg": { "type": ["number", "null"] },
                                      "arcSweepAngleDeg": { "type": ["number", "null"] },
                                      "arcClosure": { "type": "string", "enum": ["Chord", "Pie", "Open"] },
                                      "isDoubleArrow": { "type": "boolean" }
                                    }
                                  },
                                  {
                                    "type": "object",
                                    "description": "图片元素（type=image）。",
                                    "required": ["type", "xMm", "yMm", "widthMm", "heightMm", "assetFileName"],
                                    "properties": {
                                      "type": { "const": "image" },
                                      "id": { "type": "string" },
                                      "name": { "type": "string" },
                                      "xMm": { "type": "number" },
                                      "yMm": { "type": "number" },
                                      "widthMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "heightMm": { "type": "number", "exclusiveMinimum": 0 },
                                      "rotation": { "type": "string", "enum": ["Deg0", "Deg90", "Deg180", "Deg270"] },
                                      "zIndex": { "type": "integer" },
                                      "layerId": { "type": ["string", "null"] },
                                      "assetFileName": { "type": "string", "description": "模板内已登记的图片资源文件名（如 logo.png），必须在顶层 assets（或 overwrite=true 时的既有资源）中提供对应图片。" },
                                      "keepAspectRatio": { "type": "boolean", "default": true }
                                    }
                                  }
                                ]
                              }
                            }
                          }
                        },
                        "assets": {
                          "type": "object",
                          "description": "可选：要内嵌到 .albl 的图片资源映射表（键为安全文件名，如 logo.png，支持 .png/.jpg/.jpeg/.bmp/.gif/.webp，单张上限 10 MB）。每个值支持三种格式：① 纯 Base64 或 data:image/...;base64,<data> 字符串；② {\"base64\": \"...\"}；③ {\"filePath\": \"logos/rohs.png\"}（仅允许工作区允许目录内只读文件，禁止越界、重解析点或硬链接）。模板含 image 元素时，其引用的 assetFileName 必须存在。",
                          "additionalProperties": {
                            "oneOf": [
                              { "type": "string", "description": "纯 Base64 字符串或 data:image/...;base64,<data>。" },
                              {
                                "type": "object",
                                "required": ["base64"],
                                "properties": {
                                  "base64": { "type": "string", "description": "纯 Base64 字符串或 data:image/...;base64,<data>。" }
                                },
                                "additionalProperties": false
                              },
                              {
                                "type": "object",
                                "required": ["filePath"],
                                "properties": {
                                  "filePath": { "type": "string", "description": "工作区允许目录内的图片文件相对路径（如 logos/rohs.png），以句柄绑定只读方式加载。" }
                                },
                                "additionalProperties": false
                              }
                            ]
                          }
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
                        "templatePath": {
                          "type": "string",
                          "description": "工作区内的目标 .albl 路径。直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
                        },
                        "expectedDesignFingerprint": { "type": "string", "description": "必填：来自 inspect_label/create_label/update_label 的设计态指纹；若缺失或与磁盘不一致则拒绝覆盖。" },
                        "expectedTemplateId": { "type": "string", "description": "可选：期望的 TemplateId（GUID）。" },
                        "patch": {
                          "type": "object",
                          "description": "增量修改补丁：支持 name、page、calibrationOffset、upsertFields、removeFieldIds、upsertElements、patchElements、removeElementIds、upsertAssets、removeAssetNames。",
                          "properties": {
                            "name": { "type": "string", "description": "更新模板名称。" },
                            "page": {
                              "type": "object",
                              "description": "局部更新页面尺寸（labelWidthMm、labelHeightMm、columns、columnGapMm、rowGapMm；totalRowWidthMm 自动忽略）。"
                            },
                            "calibrationOffset": {
                              "type": "object",
                              "description": "局部更新打印偏移（offsetXMm、offsetYMm）。"
                            },
                            "layers": { "type": ["array", "null"], "items": { "type": "object" }, "description": "整体替换标签层列表（索引 0 为最底层），传 null 恢复隐式默认单层。" },
                            "upsertLayers": { "type": "array", "items": { "type": "object" }, "description": "按 id 新增或更新标签层定义。" },
                            "removeLayerIds": { "type": "array", "items": { "type": "string" }, "description": "按图层 id 删除标签层。" },
                            "upsertFields": { "type": "array", "items": { "type": "object" }, "description": "按 id 新增或替换数据源字段定义。" },
                            "removeFieldIds": { "type": "array", "items": { "type": "string" }, "description": "按字段 id 删除数据源字段。" },
                            "upsertElements": { "type": "array", "items": { "type": "object" }, "description": "按 id 新增或整项替换画布元素（须含 type）。" },
                            "patchElements": {
                              "type": "array",
                              "items": { "type": "object", "required": ["id"] },
                              "description": "按元素 id 局部修改目标元素的任意合法属性（包括 text/barcode/line/rect/image 的全部属性，如 hriIsBold、code128CodeSet、shapeKind、dashStyle、isFilled、lineSpacing、segments 等；禁止修改 type，文字/条码亦支持 text 快捷属性）。"
                            },
                            "removeElementIds": { "type": "array", "items": { "type": "string" }, "description": "按元素 id 删除画布元素。" },
                            "upsertAssets": {
                              "type": "object",
                              "description": "新增或替换模板内嵌图片资源（格式同 create_label.assets：键为安全文件名如 logo.png，值为纯 Base64 / data URI 字符串、{\"base64\": \"...\"} 或工作区只读 {\"filePath\": \"logos/rohs.png\"}，单张上限 10 MB）。",
                              "additionalProperties": {
                                "oneOf": [
                                  { "type": "string", "description": "纯 Base64 字符串或 data:image/...;base64,<data>。" },
                                  {
                                    "type": "object",
                                    "required": ["base64"],
                                    "properties": {
                                      "base64": { "type": "string", "description": "纯 Base64 字符串或 data:image/...;base64,<data>。" }
                                    },
                                    "additionalProperties": false
                                  },
                                  {
                                    "type": "object",
                                    "required": ["filePath"],
                                    "properties": {
                                      "filePath": { "type": "string", "description": "工作区允许目录内的图片文件相对路径（如 logos/rohs.png），以句柄绑定只读方式加载。" }
                                    },
                                    "additionalProperties": false
                                  }
                                ]
                              }
                            },
                            "removeAssetNames": {
                              "type": "array",
                              "items": { "type": "string" },
                              "description": "删除不再使用的内嵌图片资源文件名列表；若资源仍被模板内任意 image 元素的 assetFileName 引用，将拒绝删除。"
                            }
                          },
                          "additionalProperties": false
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
                        "templatePath": {
                          "type": "string",
                          "description": "工作区内的模板路径。直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
                        },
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
                        "templatePath": {
                          "type": "string",
                          "description": "工作区内的模板路径。直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
                        },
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
                          "description": "工作区内的 BarTender 源文件副本路径（.btw 或 BTXML .xml）。直接传相对文件名（如 sample.btw 或 sub/sample.xml）即可自动读取已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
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
                          "description": "工作区内的 BarTender 源文件副本路径（.btw 或 BTXML .xml，只读访问）。直接传相对文件名（如 sample.btw 或 sub/sample.xml）即可自动读取已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
                        },
                        "outputPath": {
                          "type": "string",
                          "description": "工作区内的目标 .albl 输出路径（严禁与 sourcePath 相同）。直接传相对文件名（如 demo.albl 或 sub/demo.albl）即可自动读写已配置的允许目录，无需探测本机绝对路径，严禁手工在外部临时目录打包 .albl。"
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
                },
                new McpToolDefinition
                {
                    Name = "export_albl_to_bartender",
                    Description = "只读加载工作区白名单内的 .albl 模板，通过纯托管 MFC CArchive 序列化器离线导出原生可编辑的 BarTender .btw 文档（支持 2016R1 [ArchiveVersion=88734] 与 10.1 [ArchiveVersion=88634] 双版本原生输出，无需本机安装 BarTender 或外部种子模板），可选输出同目录设计规格 JSON。绝不修改源 .albl 或推进流水号；禁止覆盖源文件，默认拒绝覆盖已有目标文件。",
                    InputSchema = ParseSchema("""
                    {
                      "type": "object",
                      "properties": {
                        "sourcePath": {
                          "type": "string",
                          "description": "工作区内的源 .albl 模板路径（只读访问）。"
                        },
                        "outputPath": {
                          "type": "string",
                          "description": "工作区内的目标 .btw 输出路径（严禁与 sourcePath 相同）。"
                        },
                        "targetVersion": {
                          "type": "string",
                          "enum": ["2016R1", "10.1"],
                          "default": "2016R1",
                          "description": "目标 BarTender 兼容版本：2016R1（BarTender 2016 R1 和更高版本）或 10.1（BarTender 10.1 和更高版本），默认 2016R1。"
                        },
                        "renderDpi": {
                          "type": "integer",
                          "default": 300,
                          "minimum": 72,
                          "maximum": 1200,
                          "description": "可选向后兼容参数：分辨率 DPI（72~1200），默认 300；纯托管原生可编辑导出模式下不执行整页栅格化。"
                        },
                        "exportSpecJson": {
                          "type": "boolean",
                          "default": false,
                          "description": "是否同时导出同目录 .albl-spec.json 设计规格清单，默认 false。"
                        },
                        "overwrite": {
                          "type": "boolean",
                          "default": false,
                          "description": "是否允许覆盖已有目标 .btw 文件，默认 false。"
                        },
                        "fieldValues": {
                          "type": "object",
                          "additionalProperties": { "type": "string" },
                          "description": "可选：仅用于本次只读渲染的字段传值，不写入运行态。"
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
                pathUsageGuidance = RelativePathGuidance,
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
                        rowGapMm = ">= 0 (finite double)",
                        totalRowWidthMm = "read-only computed property (automatically stripped/ignored if passed in input)"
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
                        text = "requires segments (list of DataSegment), fontFamily (installed Windows font), fontSizePt > 0; optional T2.22 P0 (schemaVersion=10): isUnderline, isStrikethrough, fontScaleXPercent (25..400, default 100), letterSpacingMm (-5..20, default 0), invertColors, verticalAlignment (Top/Center/Bottom), autoFitMode (None/ShrinkFontSize/ShrinkScaleX/ShrinkFontSizeThenScaleX), autoFitMinFontSizePt (>0 and <=fontSizePt), autoFitMinScaleXPercent (25..100 and <=fontScaleXPercent), borderEnabled, borderWidthMm, borderDashStyle, borderCornerRadiusMm, borderPaddingMm",
                        barcode = "requires symbology, segments (list of DataSegment); 1D default xDimensionMm=0.30, 2D default xDimensionMm=0.40",
                        line = "uses strokeThicknessMm (> 0), isHorizontal (bool), and optional orientation (Horizontal | Vertical | DiagonalTopLeftToBottomRight | DiagonalBottomLeftToTopRight; diagonal triggers schemaVersion=7)",
                        rect = "uses strokeThicknessMm (> 0), cornerRadiusMm (>= 0), supports 18 ShapeKind geometries, 4 ShapeDashStyle, isFilled (1bpp solid black), sides (for RegularPolygon/Star)",
                        image = "uses assetFileName (safe file name embedded via create_label.assets or update_label.patch.upsertAssets; supports Base64/data URI or workspace-relative filePath; max 10 MB; missing referenced asset is rejected fail-closed) and keepAspectRatio (bool)"
                    }
                },
                editableProperties = new
                {
                    page = new[] { "labelWidthMm", "labelHeightMm", "columns", "columnGapMm", "rowGapMm" },
                    calibrationOffset = new[] { "offsetXMm", "offsetYMm" },
                    fields = new
                    {
                        properties = new[] { "id", "displayName", "description", "sourceType", "sdkFieldName", "isRequired", "fixedLength", "defaultValue", "dateTimeFormat", "serialRule" },
                        serialRule = new[] { "prefix", "suffix", "digitLength", "initialStart", "step", "disableZeroPadding", "resetPolicy", "direction", "radix", "resetAt", "copiesPerNumber" }
                    },
                    segments = new
                    {
                        properties = new[] { "isFieldReference", "isObjectReference", "isGlobalDataSourceReference", "globalDataSourceNameSnapshot", "value", "transform", "dataType", "serialRule", "hriVisible" },
                        transform = new[] { "defaultValue", "searchReplace", "caseMode", "truncateMode", "truncateLength", "prefix", "suffix", "suppressionMode", "dateTimeOffsetAmount", "dateTimeOffsetUnit", "characterFilter", "trimLeft", "trimRight", "discardLeftCount", "discardRightCount", "minLength", "maxLength", "paddingDirection", "paddingChar", "conditionalSuppression", "dateTimeOffsetFieldId", "positionEdits" },
                        dataType = new[] { "valueType", "characterFilter", "decimalPlaces", "useThousandsSeparator", "suppressLeadingZero", "negativeFormat", "dateTimeSource", "dateTimeFormat", "timeZone", "characterTemplate", "customCharacterSet", "inputMask" }
                    },
                    elements = new
                    {
                        common = new[] { "type", "id", "name", "xMm", "yMm", "widthMm", "heightMm", "rotation", "zIndex", "layerId" },
                        text = new[]
                        {
                            "segments", "fontFamily", "fontSizePt", "isBold", "isItalic", "alignment", "lineSpacing", "wordWrap",
                            "isUnderline", "isStrikethrough", "fontScaleXPercent", "letterSpacingMm", "invertColors",
                            "verticalAlignment", "autoFitMode", "autoFitMinFontSizePt", "autoFitMinScaleXPercent",
                            "borderEnabled", "borderWidthMm", "borderDashStyle", "borderCornerRadiusMm", "borderPaddingMm"
                        },
                        barcode = new[]
                        {
                            "symbology", "segments", "showHumanReadableText", "hriPosition", "hriFontSizePt", "hriFontFamily",
                            "xDimensionMm", "wideToNarrowRatio",
                            "qrVersion", "qrModel", "qrMaskPattern", "qrStartMode", "qrErrorCorrection", "textEncoding",
                            "dataMatrixShape", "dataMatrixFixedWidth", "dataMatrixFixedHeight", "dataMatrixPrefix",
                            "pdf417ErrorCorrectionLevel", "pdf417Columns", "pdf417Rows", "pdf417RowHeightMultiplier", "pdf417Compact",
                            "code128CodeSet", "code39FullAscii", "code39IncludeCheckDigit", "itf14BearerBar", "eanUpcExtendGuardBars",
                            "hriAlignment", "hriOffsetXMm", "hriOffsetYMm", "hriIsBold", "hriIsItalic", "hriHideCheckDigit", "hriShowStartStop", "hriGs1Parentheses",
                            "invertColors", "barWidthReductionDots", "borderEnabled", "borderWidthMm", "borderDashStyle", "borderCornerRadiusMm", "borderPaddingMm", "printMethod"
                        },
                        line = new[] { "strokeThicknessMm", "isHorizontal", "orientation" },
                        rect = new[] { "strokeThicknessMm", "cornerRadiusMm", "shapeKind", "dashStyle", "isFilled", "innerRatio", "adjustRatio1", "adjustRatio2", "sides", "arcStartAngleDeg", "arcSweepAngleDeg", "arcClosure", "isDoubleArrow" },
                        image = new[] { "assetFileName", "keepAspectRatio" },
                        patchElementsNotes = "patchElements supports patching ANY real property of the target element type (no restricted whitelist); include 'id' plus fields to update. Changing 'type' is forbidden. For text/barcode elements, 'text' is also accepted as a shorthand to set a single fixed-text segment."
                    }
                },
                enums = new
                {
                    layerPrintMode = Enum.GetNames(typeof(LayerPrintMode)),
                    layerConditionLogicalOperator = Enum.GetNames(typeof(LayerConditionLogicalOperator)),
                    layerConditionOperator = Enum.GetNames(typeof(LayerConditionOperator)),
                    fieldSourceType = Enum.GetNames(typeof(FieldSourceType)),
                    rotationDegrees = Enum.GetNames(typeof(RotationDegrees)),
                    textAlignment = Enum.GetNames(typeof(TextAlignment)),
                    textVerticalAlignment = Enum.GetNames(typeof(TextVerticalAlignment)),
                    textAutoFitMode = Enum.GetNames(typeof(TextAutoFitMode)),
                    barcodeSymbology = Enum.GetNames(typeof(BarcodeSymbology)),
                    hriPosition = Enum.GetNames(typeof(HriPosition)),
                    barcodeHriAlignment = Enum.GetNames(typeof(BarcodeHriAlignment)),
                    barcodePrintMethod = Enum.GetNames(typeof(BarcodePrintMethod)),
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
                    segmentSourceKind = Enum.GetNames(typeof(SegmentSourceKind)),
                    segmentValueType = Enum.GetNames(typeof(SegmentValueType)),
                    segmentCharacterFilter = Enum.GetNames(typeof(SegmentCharacterFilter)),
                    textCaseMode = Enum.GetNames(typeof(TextCaseMode)),
                    truncateMode = Enum.GetNames(typeof(TruncateMode)),
                    suppressionMode = Enum.GetNames(typeof(SuppressionMode)),
                    paddingDirection = Enum.GetNames(typeof(PaddingDirection)),
                    dateTimeSourceMode = Enum.GetNames(typeof(DateTimeSourceMode)),
                    dateTimeTimeZoneMode = Enum.GetNames(typeof(DateTimeTimeZoneMode)),
                    dateTimeOffsetUnit = Enum.GetNames(typeof(DateTimeOffsetUnit)),
                    negativeNumberFormat = Enum.GetNames(typeof(NegativeNumberFormat)),
                    conditionalSuppressionOperator = Enum.GetNames(typeof(ConditionalSuppressionOperator)),
                    positionEditKind = Enum.GetNames(typeof(PositionEditKind)),
                    serialResetPolicy = Enum.GetNames(typeof(SerialResetPolicy)),
                    serialDirection = Enum.GetNames(typeof(SerialDirection)),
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
                    "removeElementIds",
                    "upsertAssets",
                    "removeAssetNames"
                },
                imageAssets = new
                {
                    createParameter = "assets",
                    updatePatchParameters = new[] { "upsertAssets", "removeAssetNames" },
                    allowedExtensions = new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" },
                    maxAssetSizeBytes = 10 * 1024 * 1024,
                    supportedValueFormats = new[]
                    {
                        "string: pure Base64 or data:image/<type>;base64,<data>",
                        "object { \"base64\": \"...\" }",
                        "object { \"filePath\": \"logos/rohs.png\" } (read-only inside configured workspace root; symlinks/reparse points/hard links/outside paths rejected)"
                    },
                    examples = new
                    {
                        createWithBase64AndFilePath = new
                        {
                            assets = new Dictionary<string, object>
                            {
                                ["logo.png"] = new { base64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=" },
                                ["rohs.png"] = new { filePath = "logos/rohs.png" },
                                ["ce.png"] = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
                            }
                        },
                        updatePatchAssets = new
                        {
                            patch = new
                            {
                                upsertAssets = new Dictionary<string, object>
                                {
                                    ["logo.png"] = new { filePath = "logos/new_logo.png" }
                                },
                                removeAssetNames = new[] { "unused_old.png" }
                            }
                        }
                    }
                },
                bartenderMigration = new
                {
                    tools = new[] { "analyze_bartender_template", "convert_bartender_template", "export_albl_to_bartender" },
                    supportedSourceExtensions = new[] { ".btw", ".xml" },
                    exportTargetVersions = new[] { "2016R1", "10.1" },
                    exportSupportedNativeFormatVersions = new[] { "2016 R1", "10.1" },
                    exportDefaultDpi = 300,
                    exportIsStaticRasterImageOnly = false,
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
                        code = McpErrorSanitizer.ToErrorCodeString(c),
                        name = c.ToString()
                    })
                    .ToArray(),
                elementExamples = new
                {
                    text = new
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
                        alignment = "Left",
                        lineSpacing = 1.15,
                        wordWrap = true,
                        segments = new object[]
                        {
                            new { isFieldReference = false, value = "PN: " },
                            new { isFieldReference = true, value = "f_pn" }
                        }
                    },
                    barcode = new
                    {
                        type = "barcode",
                        id = "el_bc",
                        name = "条码 1",
                        xMm = 4.0,
                        yMm = 16.0,
                        widthMm = 72.0,
                        heightMm = 20.0,
                        symbology = "Code128",
                        xDimensionMm = 0.30,
                        code128CodeSet = "Auto",
                        showHumanReadableText = true,
                        hriPosition = "Bottom",
                        hriFontFamily = "Arial",
                        hriFontSizePt = 8.0,
                        hriIsBold = true,
                        segments = new object[]
                        {
                            new { isFieldReference = true, value = "f_pn" }
                        }
                    },
                    line = new
                    {
                        type = "line",
                        id = "el_line",
                        name = "分隔线 1",
                        xMm = 4.0,
                        yMm = 14.5,
                        widthMm = 72.0,
                        heightMm = 0.5,
                        strokeThicknessMm = 0.2,
                        isHorizontal = true
                    },
                    rect = new
                    {
                        type = "rect",
                        id = "el_rect",
                        name = "形状 1",
                        xMm = 2.0,
                        yMm = 2.0,
                        widthMm = 76.0,
                        heightMm = 46.0,
                        strokeThicknessMm = 0.2,
                        cornerRadiusMm = 1.5,
                        shapeKind = "RoundedRectangle",
                        dashStyle = "Solid",
                        isFilled = false
                    },
                    image = new
                    {
                        type = "image",
                        id = "el_img",
                        name = "图片 1",
                        xMm = 60.0,
                        yMm = 4.0,
                        widthMm = 14.0,
                        heightMm = 10.0,
                        assetFileName = "logo.png",
                        keepAspectRatio = true
                    }
                },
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
