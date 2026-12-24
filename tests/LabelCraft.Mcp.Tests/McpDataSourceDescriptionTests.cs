using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpDataSourceDescriptionTests
    {
        [Fact]
        public async Task TC_GDS_12_McpCreateAndInspectLabel_ExposesAndNormalizesFieldDescription()
        {
            using var ws = new TempWorkspace();
            var guard = new WorkspacePathGuard(ws.Root);
            var dispatcher = new McpLabelToolDispatcher(guard);
            var tplPath = ws.PathInRoot("mcp_desc.albl");

            var createArgs = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                templatePath = tplPath,
                overwrite = true,
                template = new
                {
                    name = "McpDesc",
                    page = new { labelWidthMm = 60, labelHeightMm = 40, columns = 1 },
                    fields = new object[]
                    {
                        new
                        {
                            id = "f_lot",
                            displayName = "LOTNO",
                            description = "产线批次号\n扫码核验用",
                            sourceType = "ManualInput",
                            sdkFieldName = "LOTNO",
                            defaultValue = "L01"
                        },
                        new
                        {
                            id = "f_blank",
                            displayName = "REMARK",
                            description = "   \t  ",
                            sourceType = "ManualInput",
                            sdkFieldName = "REMARK"
                        }
                    },
                    elements = new object[]
                    {
                        new
                        {
                            type = "text",
                            id = "t1",
                            xMm = 4,
                            yMm = 4,
                            widthMm = 50,
                            heightMm = 10,
                            segments = new object[] { new { isFieldReference = true, value = "f_lot" } }
                        }
                    }
                }
            })).RootElement;

            var createRes = await dispatcher.CallToolAsync("create_label", createArgs, CancellationToken.None);
            Assert.False(createRes.IsError, createRes.Content.FirstOrDefault()?.Text);

            var inspectArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { templatePath = tplPath })).RootElement;
            var inspectRes = await dispatcher.CallToolAsync("inspect_label", inspectArgs, CancellationToken.None);
            Assert.False(inspectRes.IsError, inspectRes.Content.FirstOrDefault()?.Text);

            using var payload = JsonDocument.Parse(inspectRes.Content.First(c => c.Type == "text").Text!);
            var fields = payload.RootElement.GetProperty("template").GetProperty("fields").EnumerateArray().ToList();
            Assert.Equal(2, fields.Count);

            var lot = fields.Single(f => f.GetProperty("id").GetString() == "f_lot");
            Assert.True(lot.TryGetProperty("description", out var descProp));
            Assert.Equal("产线批次号\n扫码核验用", descProp.GetString());

            var blank = fields.Single(f => f.GetProperty("id").GetString() == "f_blank");
            Assert.False(blank.TryGetProperty("description", out _));
        }
    }
}
