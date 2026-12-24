using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class AiConfigAndEditingTests
    {
        [Fact]
        public void TC_AI_07_LocalAppConfig_BackwardCompatibleWithLegacyConfigAndPreservesAiNode()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftCoreAiCfg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var cfgPath = Path.Combine(tempDir, "config.json");
                // Legacy config.json without "ai" node
                const string legacyJson = """
                {
                  "templatePrinterBindings": { "tpl1": "Zebra ZT411" },
                  "recentTemplates": [ "demo.albl" ],
                  "mcp": { "enabled": false, "autoStart": false, "port": 18765, "workspaceRoot": "" }
                }
                """;
                File.WriteAllText(cfgPath, legacyJson, new UTF8Encoding(false));

                var service = new LocalAppConfigService(cfgPath);
                var loaded = service.Load();
                Assert.NotNull(loaded.Ai);
                Assert.False(loaded.Ai.IsConfigured);
                Assert.Equal(AiAssistantSettings.DefaultTimeoutSeconds, loaded.Ai.TimeoutSeconds);
                Assert.Equal("Zebra ZT411", loaded.TemplatePrinterBindings["tpl1"]);

                // Save AI settings & verify existing nodes are preserved
                service.SaveAiSettings(new AiAssistantSettings
                {
                    EndpointUrl = "http://127.0.0.1:11434/v1",
                    Model = "qwen2.5-vl:7b",
                    ProtectedApiKey = "dpapi:v1:FAKE_CIPHER",
                    TimeoutSeconds = 90,
                    IncludeCanvasSnapshotDefault = false
                });

                // Updating another node (printer binding) must preserve AI settings
                service.RememberPrinterForTemplate("tpl2", "TSC TE244");

                var reloaded = service.Load();
                Assert.Equal("http://127.0.0.1:11434/v1", reloaded.Ai.EndpointUrl);
                Assert.Equal("qwen2.5-vl:7b", reloaded.Ai.Model);
                Assert.Equal("dpapi:v1:FAKE_CIPHER", reloaded.Ai.ProtectedApiKey);
                Assert.Equal(90, reloaded.Ai.TimeoutSeconds);
                Assert.False(reloaded.Ai.IncludeCanvasSnapshotDefault);
                Assert.Equal("Zebra ZT411", reloaded.TemplatePrinterBindings["tpl1"]);
                Assert.Equal("TSC TE244", reloaded.TemplatePrinterBindings["tpl2"]);

                // Invalid URL / timeout rejected
                Assert.Throws<LabelCraftException>(() => service.SaveAiSettings(new AiAssistantSettings
                {
                    EndpointUrl = "ftp://invalid-host/v1",
                    TimeoutSeconds = 60
                }));
                Assert.Throws<LabelCraftException>(() => service.SaveAiSettings(new AiAssistantSettings
                {
                    EndpointUrl = "http://127.0.0.1:11434/v1",
                    TimeoutSeconds = 2
                }));

                // Corrupted config still fail-closed
                File.WriteAllText(cfgPath, "{ corrupted-json", new UTF8Encoding(false));
                var ex = Assert.Throws<LabelCraftException>(() => service.Load());
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TC_AI_08_SharedEditingHelper_AppliesPatchAndBuildsDiffSummary()
        {
            var before = new LabelTemplate
            {
                Name = "旧标签",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_1",
                        Name = "标题",
                        XMm = 4,
                        YMm = 4,
                        WidthMm = 50,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("OLD") }
                    }
                }
            };

            var after = TemplateEditingHelper.CloneTemplate(before);
            using var patchDoc = JsonDocument.Parse("""
            {
              "name": "新标签",
              "patchElements": [
                { "id": "el_1", "text": "NEW", "fontSizePt": 14 }
              ],
              "upsertFields": [
                { "id": "f_sn", "displayName": "SN", "sourceType": "ManualInput", "sdkFieldName": "SN" }
              ]
            }
            """);

            TemplateEditingHelper.ApplyPatch(after, patchDoc.RootElement);
            var diff = TemplateEditingHelper.BuildTemplateDiffSummary(before, after);

            Assert.Equal("新标签", after.Name);
            Assert.True(diff.NameChanged);
            Assert.Equal(1, diff.UpdatedElements);
            Assert.Equal(1, diff.AddedFields);
            Assert.NotEmpty(diff.Items);

            var schema = LabelSchemaBuilder.BuildLabelSchemaDocument();
            Assert.NotNull(schema);
            var compactJson = LabelSchemaBuilder.BuildCompactAiSchemaJson();
            Assert.Contains("patchElements", compactJson);
            Assert.Contains("assetFileName", compactJson);
        }
    }
}
