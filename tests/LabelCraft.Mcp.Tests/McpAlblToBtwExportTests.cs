using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpAlblToBtwExportTests : IDisposable
    {
        private readonly string _workspaceRoot;
        private readonly AlblTemplateRepository _repository = new AlblTemplateRepository();

        public McpAlblToBtwExportTests()
        {
            _workspaceRoot = Path.Combine(Path.GetTempPath(), "albl_t44_mcp_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_workspaceRoot);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_workspaceRoot))
                {
                    Directory.Delete(_workspaceRoot, recursive: true);
                }
            }
            catch
            {
            }
        }

        private sealed class FakeMcpBtwExporter : IBarTenderBtwExporter
        {
            public BarTenderBtwExportCommand? LastCommand { get; private set; }
            public bool ShouldFail { get; set; }

            public BarTenderBtwExportOutcome ExportFromRenderedPng(
                BarTenderBtwExportCommand command,
                Action<string>? diagnosticLog = null)
            {
                LastCommand = command;
                if (ShouldFail)
                {
                    return new BarTenderBtwExportOutcome(
                        false,
                        null,
                        LabelCraftErrorCode.InternalError,
                        "未检测到本机 BarTender 2016 环境，无法生成 .btw 文件。");
                }

                var payload = Encoding.ASCII.GetBytes(
                    $"  Bar Tender Format File\r\nDocument: CompatibleVersion={command.TargetVersion.ToCompatibleVersionLabel()}; ArchiveVersion=88734\r\n");
                return new BarTenderBtwExportOutcome(true, payload, LabelCraftErrorCode.None, null);
            }
        }

        private async Task<string> CreateWorkspaceAlblAsync(string fileName = "demo.albl")
        {
            var path = Path.Combine(_workspaceRoot, fileName);
            var loaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "McpExportDemo",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SN",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "SN", DigitLength = 4, InitialStart = 1 }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 40,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("MCP-EXPORT") }
                        }
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap = new Dictionary<string, SerialProgress>
                    {
                        ["f_sn"] = new SerialProgress { LastUsedNumber = 15 }
                    }
                }
            };
            await _repository.SaveTemplateAsync(path, loaded, ct: TestContext.Current.CancellationToken);
            return path;
        }

        [Fact]
        public async Task TC_MCP_16_StdioAndHttpDiscoverAndInvokeExportAlblToBarTender()
        {
            var srcAlbl = await CreateWorkspaceAlblAsync("demo.albl");
            var srcHashBefore = BarTenderTemplateMigrationService.ComputeFileSha256ReadOnly(srcAlbl);

            var fakeExporter = new FakeMcpBtwExporter();
            var guard = new WorkspacePathGuard(_workspaceRoot);
            var dispatcher = new McpLabelToolDispatcher(guard, barTenderBtwExporter: fakeExporter);

            // Tool discovery lists 10 tools including export_albl_to_bartender
            var tools = dispatcher.ListTools();
            Assert.Equal(10, tools.Count);
            Assert.Contains(tools, t => t.Name == "export_albl_to_bartender");

            // Schema mentions export_albl_to_bartender
            var schemaRes = await dispatcher.CallToolAsync("get_label_schema", null, CancellationToken.None);
            Assert.False(schemaRes.IsError);
            Assert.Contains("export_albl_to_bartender", schemaRes.Content[0].Text);

            // Invoke via dispatcher (2016R1 + exportSpecJson=true)
            using var argsDoc = JsonDocument.Parse("""
            {
              "sourcePath": "demo.albl",
              "outputPath": "out_2016.btw",
              "targetVersion": "2016R1",
              "renderDpi": 300,
              "exportSpecJson": true
            }
            """);
            var callRes = await dispatcher.CallToolAsync("export_albl_to_bartender", argsDoc.RootElement, CancellationToken.None);
            Assert.False(callRes.IsError);
            Assert.True(File.Exists(Path.Combine(_workspaceRoot, "out_2016.btw")));
            Assert.True(File.Exists(Path.Combine(_workspaceRoot, "out_2016.albl-spec.json")));

            using var payload = JsonDocument.Parse(callRes.Content[0].Text!);
            Assert.Equal("2016R1", payload.RootElement.GetProperty("targetVersion").GetString());
            Assert.Equal("2016 R1", payload.RootElement.GetProperty("compatibleVersion").GetString());
            Assert.True(payload.RootElement.GetProperty("isStaticRasterImageOnly").GetBoolean());

            // Invoke via loopback HTTP (10.1)
            int freePort;
            using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                probe.Start();
                freePort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            }
            using var httpServer = new McpHttpServer(dispatcher, port: freePort);
            httpServer.Start();
            using var client = new HttpClient();
            var rpcBody = """
            {
              "jsonrpc": "2.0",
              "id": 1,
              "method": "tools/call",
              "params": {
                "name": "export_albl_to_bartender",
                "arguments": {
                  "sourcePath": "demo.albl",
                  "outputPath": "out_101.btw",
                  "targetVersion": "10.1"
                }
              }
            }
            """;
            using var resp = await client.PostAsync(
                httpServer.EndpointUrl,
                new StringContent(rpcBody, Encoding.UTF8, "application/json"),
                TestContext.Current.CancellationToken);
            Assert.True(resp.IsSuccessStatusCode);
            Assert.True(File.Exists(Path.Combine(_workspaceRoot, "out_101.btw")));
            Assert.Equal(BarTenderTargetVersion.Version10_1, fakeExporter.LastCommand!.TargetVersion);

            // Source .albl untouched and serial not advanced
            Assert.Equal(srcHashBefore, BarTenderTemplateMigrationService.ComputeFileSha256ReadOnly(srcAlbl));
            var reloaded = await _repository.LoadAsync(srcAlbl, TestContext.Current.CancellationToken);
            Assert.Equal(15, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
        }

        [Fact]
        public async Task TC_MCP_17_SecurityValidation_UnknownArgs_PathEscape_DefaultNoOverwrite_FailClosed()
        {
            await CreateWorkspaceAlblAsync("demo.albl");
            var fakeExporter = new FakeMcpBtwExporter();
            var guard = new WorkspacePathGuard(_workspaceRoot);
            var dispatcher = new McpLabelToolDispatcher(guard, barTenderBtwExporter: fakeExporter);

            // Unknown argument rejected
            using (var badArgs = JsonDocument.Parse("""{"sourcePath":"demo.albl","outputPath":"a.btw","unknownFlag":true}"""))
            {
                var r = await dispatcher.CallToolAsync("export_albl_to_bartender", badArgs.RootElement, CancellationToken.None);
                Assert.True(r.IsError);
            }

            // Path escape rejected
            using (var escapeArgs = JsonDocument.Parse("""{"sourcePath":"demo.albl","outputPath":"..\\outside.btw"}"""))
            {
                var r = await dispatcher.CallToolAsync("export_albl_to_bartender", escapeArgs.RootElement, CancellationToken.None);
                Assert.True(r.IsError);
            }

            // Unsupported targetVersion rejected
            using (var badVerArgs = JsonDocument.Parse("""{"sourcePath":"demo.albl","outputPath":"badver.btw","targetVersion":"9.4"}"""))
            {
                var r = await dispatcher.CallToolAsync("export_albl_to_bartender", badVerArgs.RootElement, CancellationToken.None);
                Assert.True(r.IsError);
            }

            // Default no overwrite
            var existingBtw = Path.Combine(_workspaceRoot, "exists.btw");
            File.WriteAllText(existingBtw, "KEEP");
            using (var existArgs = JsonDocument.Parse("""{"sourcePath":"demo.albl","outputPath":"exists.btw"}"""))
            {
                var r = await dispatcher.CallToolAsync("export_albl_to_bartender", existArgs.RootElement, CancellationToken.None);
                Assert.True(r.IsError);
                Assert.Equal("KEEP", File.ReadAllText(existingBtw));
            }

            // Exporter failure returns sanitized error without leaking stack trace
            fakeExporter.ShouldFail = true;
            using (var failArgs = JsonDocument.Parse("""{"sourcePath":"demo.albl","outputPath":"fail.btw"}"""))
            {
                var r = await dispatcher.CallToolAsync("export_albl_to_bartender", failArgs.RootElement, CancellationToken.None);
                Assert.True(r.IsError);
                Assert.DoesNotContain("at LabelCraft.", r.Content[0].Text ?? string.Empty);
                Assert.False(File.Exists(Path.Combine(_workspaceRoot, "fail.btw")));
            }
        }

        private sealed class SourcePathRaceGuard : IWorkspacePathGuard
        {
            private readonly WorkspacePathGuard _inner;
            private readonly string _srcA;
            private readonly string _srcB;
            private int _openCalls;

            public SourcePathRaceGuard(string root, string srcA, string srcB)
            {
                _inner = new WorkspacePathGuard(root);
                _srcA = srcA;
                _srcB = srcB;
            }

            public bool IsConfigured => _inner.IsConfigured;
            public string CanonicalRoot => _inner.CanonicalRoot ?? string.Empty;
            public string ResolveAndValidatePath(string? requestedPath, bool requireExistingFile = false) =>
                _inner.ResolveAndValidatePath(requestedPath, requireExistingFile);
            public FileStream OpenVerifiedReadOnlySource(string? requestedPath, out string verifiedCanonicalPath)
            {
                _openCalls++;
                // Simulate TOCTOU path swap between pre-lock validation and inside-lock open
                if (_openCalls >= 1)
                {
                    verifiedCanonicalPath = _srcB;
                    return new FileStream(_srcB, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                verifiedCanonicalPath = _srcA;
                return new FileStream(_srcA, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
        }

        [Fact]
        public async Task TC_MCP_17_R1_01_HandleBoundLoadAndInsideLockSourceSwapRejected()
        {
            var srcA = await CreateWorkspaceAlblAsync("src_a.albl");
            var srcB = await CreateWorkspaceAlblAsync("src_b.albl");
            var fakeExporter = new FakeMcpBtwExporter();
            var raceGuard = new SourcePathRaceGuard(_workspaceRoot, srcA, srcB);
            var dispatcher = new McpLabelToolDispatcher(raceGuard, barTenderBtwExporter: fakeExporter);

            using var argsDoc = JsonDocument.Parse("""{"sourcePath":"src_a.albl","outputPath":"race_out.btw"}""");
            var res = await dispatcher.CallToolAsync("export_albl_to_bartender", argsDoc.RootElement, CancellationToken.None);
            Assert.True(res.IsError);
            Assert.False(File.Exists(Path.Combine(_workspaceRoot, "race_out.btw")));
        }

        [Fact]
        public async Task TC_MCP_16_DefaultPureManagedNativeBtwExport_ReportsRequestedAndActualVersions()
        {
            await CreateWorkspaceAlblAsync("native_src.albl");
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(_workspaceRoot)); // default NativeBarTenderBtwExporter

            using var argsDoc = JsonDocument.Parse("""
            {
              "sourcePath": "native_src.albl",
              "outputPath": "native_out.btw",
              "targetVersion": "2016R1",
              "exportSpecJson": true
            }
            """);
            var res = await dispatcher.CallToolAsync("export_albl_to_bartender", argsDoc.RootElement, CancellationToken.None);
            Assert.False(res.IsError);

            var outBtw = Path.Combine(_workspaceRoot, "native_out.btw");
            Assert.True(File.Exists(outBtw));
            using var payload = JsonDocument.Parse(res.Content[0].Text!);
            Assert.Equal("2016R1", payload.RootElement.GetProperty("requestedTargetVersion").GetString());
            Assert.Equal("2016 R1", payload.RootElement.GetProperty("actualFormatVersion").GetString());
            Assert.Equal("2016 R1", payload.RootElement.GetProperty("compatibleVersion").GetString());
            Assert.False(payload.RootElement.GetProperty("isStaticRasterImageOnly").GetBoolean());
            Assert.True(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(outBtw));
        }
    }
}
