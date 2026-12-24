using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpTextFormattingP0ContractTests
    {
        [Fact]
        public async Task TC_TXT_08_McpSchema_CreateAndPatchTextP0_RoundTripsSchemaV10()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_McpTxtP0_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var guard = new WorkspacePathGuard(tempDir);
                var dispatcher = new McpLabelToolDispatcher(guard);

                // 1. get_label_schema & BuildCompactAiSchemaJson expose maxSupportedSchemaVersion=10, new enums, and all 14 P0 fields
                var p0Fields = new[]
                {
                    "isUnderline", "isStrikethrough", "fontScaleXPercent", "letterSpacingMm", "invertColors",
                    "verticalAlignment", "autoFitMode", "autoFitMinFontSizePt", "autoFitMinScaleXPercent",
                    "borderEnabled", "borderWidthMm", "borderDashStyle", "borderCornerRadiusMm", "borderPaddingMm"
                };
                var schemaRes = await dispatcher.CallToolAsync("get_label_schema", null, TestContext.Current.CancellationToken);
                Assert.False(schemaRes.IsError);
                using (var doc = McpTestHelpers.ParseToolTextPayload(schemaRes))
                {
                    var schema = doc.RootElement.GetProperty("schema");
                    Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, schema.GetProperty("maxSupportedSchemaVersion").GetInt32());
                    var enums = schema.GetProperty("enums");
                    Assert.Contains("Center", enums.GetProperty("textVerticalAlignment").ToString());
                    Assert.Contains("ShrinkFontSizeThenScaleX", enums.GetProperty("textAutoFitMode").ToString());
                    var textPropsText = schema.GetProperty("editableProperties").GetProperty("elements").GetProperty("text").ToString();
                    foreach (var f in p0Fields)
                    {
                        Assert.Contains(f, textPropsText, StringComparison.Ordinal);
                    }
                }
                var compactAi = LabelSchemaBuilder.BuildCompactAiSchemaJson();
                foreach (var f in p0Fields)
                {
                    Assert.Contains(f, compactAi, StringComparison.Ordinal);
                }

                // 2. create_label with Text P0 properties -> schemaVersion=10
                var tplPath = Path.Combine(tempDir, "text_p0.albl");
                var createArgs = JsonDocument.Parse($$"""
                {
                  "templatePath": {{JsonSerializer.Serialize(tplPath)}},
                  "template": {
                    "name": "TextP0Mcp",
                    "page": { "labelWidthMm": 60, "labelHeightMm": 30 },
                    "fields": [
                      { "id": "keep_key", "displayName": "Keep", "sourceType": "ManualInput" }
                    ],
                    "elements": [
                      {
                        "type": "text",
                        "id": "t1",
                        "name": "文本 1",
                        "xMm": 3,
                        "yMm": 3,
                        "widthMm": 50,
                        "heightMm": 14,
                        "fontFamily": "Arial",
                        "fontSizePt": 11,
                        "isUnderline": true,
                        "fontScaleXPercent": 85,
                        "letterSpacingMm": 0.4,
                        "invertColors": true,
                        "verticalAlignment": "Center",
                        "autoFitMode": "ShrinkFontSizeThenScaleX",
                        "autoFitMinFontSizePt": 5,
                        "autoFitMinScaleXPercent": 40,
                        "borderEnabled": true,
                        "borderWidthMm": 0.4,
                        "borderDashStyle": "Dash",
                        "borderCornerRadiusMm": 1.0,
                        "borderPaddingMm": 0.6,
                        "segments": [{ "isFieldReference": false, "value": "MCP-P0" }]
                      }
                    ]
                  }
                }
                """).RootElement;

                var createRes = await dispatcher.CallToolAsync("create_label", createArgs, TestContext.Current.CancellationToken);
                Assert.False(createRes.IsError);
                string designFp;
                using (var createDoc = McpTestHelpers.ParseToolTextPayload(createRes))
                {
                    designFp = createDoc.RootElement.GetProperty("designFingerprint").GetString()!;
                }

                // Seed runtime state to verify update_label preserves LastManualValues
                var repo = new AlblTemplateRepository();
                var loaded = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal(10, loaded.Manifest.SchemaVersion);
                loaded.RuntimeState.LastManualValues["keep_key"] = "KEEP_VAL";
                await repo.SaveRuntimeStateAtomicAsync(tplPath, loaded.RuntimeState, TestContext.Current.CancellationToken);

                // 3. MCP update_label patches P0 text fields and preserves runtime state
                var updateArgs = JsonDocument.Parse($$"""
                {
                  "templatePath": {{JsonSerializer.Serialize(tplPath)}},
                  "expectedDesignFingerprint": {{JsonSerializer.Serialize(designFp)}},
                  "patch": {
                    "patchElements": [
                      {
                        "id": "t1",
                        "isStrikethrough": true,
                        "verticalAlignment": "Bottom",
                        "fontScaleXPercent": 70
                      }
                    ]
                  }
                }
                """).RootElement;
                var updateRes = await dispatcher.CallToolAsync("update_label", updateArgs, TestContext.Current.CancellationToken);
                Assert.False(updateRes.IsError);

                var afterUpdate = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal("KEEP_VAL", afterUpdate.RuntimeState.LastManualValues["keep_key"]);
                var txt = Assert.IsType<TextElement>(afterUpdate.Template.Elements[0]);
                Assert.True(txt.IsUnderline);
                Assert.True(txt.IsStrikethrough);
                Assert.Equal(TextVerticalAlignment.Bottom, txt.VerticalAlignment);
                Assert.Equal(70.0, txt.FontScaleXPercent, 6);
                Assert.Equal(TextAutoFitMode.ShrinkFontSizeThenScaleX, txt.AutoFitMode);
                Assert.True(txt.BorderEnabled);

                // 4. Out-of-range fontScaleXPercent rejected cleanly
                string latestFp;
                using (var updDoc = McpTestHelpers.ParseToolTextPayload(updateRes))
                {
                    latestFp = updDoc.RootElement.GetProperty("designFingerprint").GetString()!;
                }
                var badUpdateArgs = JsonDocument.Parse($$"""
                {
                  "templatePath": {{JsonSerializer.Serialize(tplPath)}},
                  "expectedDesignFingerprint": {{JsonSerializer.Serialize(latestFp)}},
                  "patch": {
                    "patchElements": [
                      { "id": "t1", "fontScaleXPercent": 10 }
                    ]
                  }
                }
                """).RootElement;
                var badRes = await dispatcher.CallToolAsync("update_label", badUpdateArgs, TestContext.Current.CancellationToken);
                Assert.True(badRes.IsError);

                // 5. render_label_preview(strictValidation=false) returns image + deduplicated TextOverflow warning when AutoFit floor exceeded
                var ovPath = Path.Combine(tempDir, "text_p0_ov.albl");
                var ovTpl = new LabelTemplate
                {
                    Name = "OvMcp",
                    Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t_ov",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 10,
                            HeightMm = 5,
                            FontFamily = "Arial",
                            FontSizePt = 14,
                            WordWrap = false,
                            AutoFitMode = TextAutoFitMode.ShrinkFontSize,
                            AutoFitMinFontSizePt = 12,
                            Segments = new List<DataSegment> { DataSegment.Fixed("OVERFLOW-LONG-TEXT") }
                        }
                    }
                };
                await repo.SaveTemplateAsync(ovPath, new LoadedTemplate { Template = ovTpl }, null, TestContext.Current.CancellationToken);
                var previewArgs = JsonDocument.Parse($$"""
                {
                  "templatePath": {{JsonSerializer.Serialize(ovPath)}},
                  "strictValidation": false,
                  "dpi": 203,
                  "use1bpp": true
                }
                """).RootElement;
                var previewRes = await dispatcher.CallToolAsync("render_label_preview", previewArgs, TestContext.Current.CancellationToken);
                Assert.False(previewRes.IsError);
                Assert.Contains(previewRes.Content, c => c.Type == "image" && !string.IsNullOrEmpty(c.Data));
                using (var prevDoc = McpTestHelpers.ParseToolTextPayload(previewRes))
                {
                    var issues = prevDoc.RootElement.GetProperty("validationErrors");
                    Assert.Equal(1, issues.GetArrayLength());
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
