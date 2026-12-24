#pragma warning disable xUnit1051
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpDiagonalLineContractTests : IDisposable
    {
        private readonly string _tempDir;

        public McpDiagonalLineContractTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T216_Mcp_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        [Fact]
        public async Task TC_DRAW_08_McpSchema_CreateAndPatchDiagonalLine_AndRejectInvalidOrientation()
        {
            var logDir = Path.Combine(_tempDir, "logs");
            Directory.CreateDirectory(logDir);
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(_tempDir), logger: new FileDiagnosticLogger(logDir));

            // 1) get_label_schema exposes maxSupportedSchemaVersion = 7 and lineOrientation enum
            var schemaRes = await dispatcher.CallToolAsync("get_label_schema", null, CancellationToken.None);
            Assert.False(schemaRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(schemaRes))
            {
                var schema = doc.RootElement.GetProperty("schema");
                Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, schema.GetProperty("maxSupportedSchemaVersion").GetInt32());
                Assert.Equal(4, schema.GetProperty("enums").GetProperty("lineOrientation").GetArrayLength());
            }

            // 2) create_label with a horizontal line, then patch to DiagonalTopLeftToBottomRight
            var createArgs = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "diag_mcp.albl",
                template = new
                {
                    name = "MCP Diag",
                    page = new { labelWidthMm = 60.0, labelHeightMm = 40.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    elements = new object[]
                    {
                        new
                        {
                            type = "line",
                            id = "ln_1",
                            name = "斜线1",
                            xMm = 6.0,
                            yMm = 6.0,
                            widthMm = 30.0,
                            heightMm = 18.0,
                            strokeThicknessMm = 0.4,
                            isHorizontal = true
                        }
                    }
                }
            });
            var createRes = await dispatcher.CallToolAsync("create_label", createArgs, CancellationToken.None);
            Assert.False(createRes.IsError);
            string fp1;
            using (var cdoc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                fp1 = cdoc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            var patchArgs = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "diag_mcp.albl",
                expectedDesignFingerprint = fp1,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new { id = "ln_1", orientation = "DiagonalTopLeftToBottomRight" }
                    }
                }
            });
            var patchRes = await dispatcher.CallToolAsync("update_label", patchArgs, CancellationToken.None);
            Assert.False(patchRes.IsError);
            string fp2;
            using (var pdoc = McpTestHelpers.ParseToolTextPayload(patchRes))
            {
                fp2 = pdoc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            var repo = new AlblTemplateRepository();
            var loaded = await repo.LoadAsync(Path.Combine(_tempDir, "diag_mcp.albl"));
            Assert.Equal(7, loaded.Manifest.SchemaVersion);
            var ln = Assert.IsType<LineElement>(loaded.Template.Elements[0]);
            Assert.Equal(LineOrientation.DiagonalTopLeftToBottomRight, ln.EffectiveOrientation);

            // 3) Invalid orientation enum must be rejected cleanly without corrupting saved template
            var badPatch = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "diag_mcp.albl",
                expectedDesignFingerprint = fp2,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new { id = "ln_1", orientation = "NotARealOrientation" }
                    }
                }
            });
            var badRes = await dispatcher.CallToolAsync("update_label", badPatch, CancellationToken.None);
            Assert.True(badRes.IsError);

            // 3b) Undefined numeric enum string ("999") must also be rejected cleanly as InvalidArgument (no ArgumentOutOfRangeException)
            var badNumPatch = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "diag_mcp.albl",
                expectedDesignFingerprint = fp2,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new { id = "ln_1", orientation = "999" }
                    }
                }
            });
            var badNumRes = await dispatcher.CallToolAsync("update_label", badNumPatch, CancellationToken.None);
            Assert.True(badNumRes.IsError);

            var stillLoaded = await repo.LoadAsync(Path.Combine(_tempDir, "diag_mcp.albl"));
            Assert.Equal(LineOrientation.DiagonalTopLeftToBottomRight, ((LineElement)stillLoaded.Template.Elements[0]).EffectiveOrientation);
        }
    }
}
