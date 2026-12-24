using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpLayerContractTests
    {
        [Fact]
        public async Task TC_LYR_08_McpSchemaCreateUpdateAndAiCompactSchema_SupportLayersAndFailClosed()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), $"labelcraft-mcp-lyr-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);
            try
            {
                // 1. Compact AI schema includes layers
                var compactJson = LabelSchemaBuilder.BuildCompactAiSchemaJson();
                Assert.Contains("layerPrintMode", compactJson, StringComparison.Ordinal);
                Assert.Contains("layerConditionOperator", compactJson, StringComparison.Ordinal);
                Assert.Contains("upsertLayers", compactJson, StringComparison.Ordinal);

                var guard = new WorkspacePathGuard(tempRoot);
                var dispatcher = new McpLabelToolDispatcher(guard);

                // 2. get_label_schema exposes maxSupportedSchemaVersion=11 and layer enums
                var schemaRes = await dispatcher.CallToolAsync("get_label_schema", JsonDocument.Parse("{}").RootElement, CancellationToken.None);
                Assert.False(schemaRes.IsError);
                var schemaText = schemaRes.Content[0].Text!;
                Assert.Contains($"\"maxSupportedSchemaVersion\":{TemplateManifest.MaxSupportedSchemaVersion}", schemaText, StringComparison.Ordinal);
                Assert.Contains("layerPrintMode", schemaText, StringComparison.Ordinal);

                // 3. create_label with Never + Conditional layers
                var createArgs = JsonDocument.Parse("""
                {
                  "templatePath": "layered.albl",
                  "template": {
                    "name": "Layered MCP",
                    "page": { "labelWidthMm": 80, "labelHeightMm": 50 },
                    "fields": [
                      { "id": "f_vip", "displayName": "VIP", "sourceType": "ManualInput", "sdkFieldName": "VIP", "defaultValue": "YES" }
                    ],
                    "layers": [
                      { "id": "l_pre", "name": "预印", "printMode": "Never", "designOpacity": 0.5 },
                      {
                        "id": "l_vip", "name": "VIP层", "printMode": "Conditional",
                        "printWhen": {
                          "logicalOperator": "And",
                          "rules": [{ "sourceName": "VIP", "operator": "Equals", "compareValue": "YES" }]
                        }
                      }
                    ],
                    "elements": [
                      {
                        "type": "text", "id": "el_1", "layerId": "l_vip",
                        "xMm": 4, "yMm": 4, "widthMm": 50, "heightMm": 10,
                        "fontFamily": "Arial", "fontSizePt": 10,
                        "segments": [{ "isFieldReference": false, "value": "VIP ONLY" }]
                      }
                    ]
                  }
                }
                """).RootElement;

                var createRes = await dispatcher.CallToolAsync("create_label", createArgs, CancellationToken.None);
                Assert.False(createRes.IsError, createRes.Content[0].Text);

                var createPayload = JsonDocument.Parse(createRes.Content[0].Text!).RootElement;
                var fp = createPayload.GetProperty("designFingerprint").GetString()!;

                // 4. update_label with upsertLayers + patchElements.layerId
                var updateArgs = JsonDocument.Parse($$"""
                {
                  "templatePath": "layered.albl",
                  "expectedDesignFingerprint": "{{fp}}",
                  "patch": {
                    "upsertLayers": [
                      { "id": "l_main", "name": "主层", "printMode": "Always" }
                    ],
                    "patchElements": [
                      { "id": "el_1", "layerId": "l_main" }
                    ]
                  }
                }
                """).RootElement;

                var updateRes = await dispatcher.CallToolAsync("update_label", updateArgs, CancellationToken.None);
                Assert.False(updateRes.IsError, updateRes.Content[0].Text);

                var repo = new AlblTemplateRepository();
                var loaded = await repo.LoadAsync(Path.Combine(tempRoot, "layered.albl"));
                Assert.Equal(11, loaded.Manifest.SchemaVersion);
                Assert.Equal(3, loaded.Template.Layers!.Count);
                Assert.Equal("l_main", loaded.Template.Elements[0].LayerId);

                // 5. Invalid layer reference rejected fail-closed
                var badArgs = JsonDocument.Parse("""
                {
                  "templatePath": "bad_layer.albl",
                  "template": {
                    "name": "Bad",
                    "page": { "labelWidthMm": 80, "labelHeightMm": 50 },
                    "layers": [{ "id": "l1", "name": "层 1" }],
                    "elements": [
                      {
                        "type": "text", "id": "el_bad", "layerId": "ghost_layer",
                        "xMm": 4, "yMm": 4, "widthMm": 50, "heightMm": 10,
                        "fontFamily": "Arial", "fontSizePt": 10,
                        "segments": [{ "isFieldReference": false, "value": "BAD" }]
                      }
                    ]
                  }
                }
                """).RootElement;
                var badRes = await dispatcher.CallToolAsync("create_label", badArgs, CancellationToken.None);
                Assert.True(badRes.IsError);
                Assert.Contains("TEMPLATE_CORRUPTED", badRes.Content[0].Text!, StringComparison.Ordinal);
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }
    }
}
