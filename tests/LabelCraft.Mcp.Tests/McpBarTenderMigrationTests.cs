using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpBarTenderMigrationTests
    {
        private sealed class DisabledBarTenderSdkProbe : IBarTenderSdkProbe
        {
            public bool TryAnalyzeBtw(
                Stream sourceBtwStream,
                string sourceFileName,
                out BtwMigrationDraftResult? draftResult,
                out string? summaryNote,
                string? workspaceRootToExclude = null,
                Action<string>? diagnosticLog = null)
            {
                draftResult = null;
                summaryNote = null;
                return false;
            }
        }

        private sealed class HookableLockProvider : ITemplateLockProvider
        {
            private readonly ITemplateLockProvider _inner = new CrossProcessTemplateLockProvider();
            public Action<string>? OnAfterAcquire { get; set; }

            public async Task<IDisposable> AcquireAsync(string templateFilePath, TimeSpan timeout, CancellationToken ct = default)
            {
                var handle = await _inner.AcquireAsync(templateFilePath, timeout, ct).ConfigureAwait(false);
                try
                {
                    OnAfterAcquire?.Invoke(templateFilePath);
                    return handle;
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
        }

        private const string SampleBtxml = """
<?xml version="1.0" encoding="utf-8"?>
<Response>
  <Command>
    <Summary>
      <LabelWidth>3150</LabelWidth>
      <LabelHeight>1969</LabelHeight>
    </Summary>
    <FormatSetup>
      <Object Name="Text_PN" Type="Text">
        <SubString Type="Embedded" Sharename="PN"><Value>PN-2026</Value></SubString>
      </Object>
      <Object Name="Barcode_Main" Type="Barcode" Subtype="Code 128">
        <SubString Type="Embedded" Sharename="PN"><Value>PN-2026</Value></SubString>
        <SubString Type="Visual Basic Script"><Value>-VBS-</Value></SubString>
        <SubString Type="Label Object String"><Value>0001</Value></SubString>
      </Object>
    </FormatSetup>
  </Command>
</Response>
""";

        private static int FindFreeLoopbackPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string url, string json, CancellationToken ct)
            => http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), ct);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        [Fact]
        public async Task TC_MCP_13_ReadOnlyAnalyze_BtxmlAndBtwFallback_PreservesSourceAndZeroWorkspaceWrites()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: new DisabledBarTenderSdkProbe());

            // 1. BTXML .xml copy read-only analysis
            var xmlPath = ws.PathInRoot("Y00001_33_copy.xml");
            File.WriteAllText(xmlPath, SampleBtxml, Encoding.UTF8);
            var xmlShaBefore = McpTestHelpers.ComputeFileSha256(xmlPath);
            var filesBeforeXml = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

            var xmlRes = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "Y00001_33_copy.xml"
            }), TestContext.Current.CancellationToken);

            Assert.False(xmlRes.IsError);
            var filesAfterXml = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(filesBeforeXml, filesAfterXml); // Zero files written to workspace (not even .lock!)
            Assert.Equal(xmlShaBefore, McpTestHelpers.ComputeFileSha256(xmlPath));

            using (var doc = McpTestHelpers.ParseToolTextPayload(xmlRes))
            {
                var root = doc.RootElement;
                Assert.True(root.GetProperty("succeeded").GetBoolean());
                Assert.Equal("Y00001_33_copy.xml", root.GetProperty("sourceFileName").GetString());
                Assert.Equal(xmlShaBefore, root.GetProperty("sourceSha256").GetString());
                Assert.Equal(BarTenderParseModes.Btxml, root.GetProperty("parseMode").GetString());
                Assert.True(root.GetProperty("dimensionsExtracted").GetBoolean());
                Assert.False(root.TryGetProperty("page", out _));
                Assert.InRange(root.GetProperty("extractedPage").GetProperty("labelWidthMm").GetDouble(), 79.9, 80.1);
                Assert.InRange(root.GetProperty("extractedPage").GetProperty("labelHeightMm").GetDouble(), 49.9, 50.1);
                Assert.Equal(80.0, root.GetProperty("defaultDraftPage").GetProperty("labelWidthMm").GetDouble(), 2);
                Assert.Equal(50.0, root.GetProperty("defaultDraftPage").GetProperty("labelHeightMm").GetDouble(), 2);

                var named = root.GetProperty("extractedNamedDataSources").EnumerateArray().Select(e => e.GetString()).ToList();
                Assert.Contains("PN", named);
                Assert.Equal(1, root.GetProperty("textObjectCount").GetInt32());
                Assert.Equal(1, root.GetProperty("barcodeObjectCount").GetInt32());
                Assert.Equal(2, root.GetProperty("objects").GetArrayLength());

                var riskTypes = root.GetProperty("risks").EnumerateArray()
                    .Select(r => r.GetProperty("riskType").GetString()).ToList();
                Assert.Contains("VBScript", riskTypes);
                Assert.Contains("MultiSegment", riskTypes);
                Assert.Contains("LayoutAndSerialManualReview", riskTypes);
                Assert.DoesNotContain(ws.Root, xmlRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            }

            // 2. Binary .btw without BarTender SDK -> honest fallback_unparsed degradation
            var btwPath = ws.PathInRoot("M00001_15_copy.btw");
            File.WriteAllBytes(btwPath, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
            var btwShaBefore = McpTestHelpers.ComputeFileSha256(btwPath);
            var filesBeforeBtw = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

            var btwRes = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "M00001_15_copy.btw"
            }), TestContext.Current.CancellationToken);

            Assert.False(btwRes.IsError);
            var filesAfterBtw = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(filesBeforeBtw, filesAfterBtw);
            Assert.Equal(btwShaBefore, McpTestHelpers.ComputeFileSha256(btwPath));

            using (var doc = McpTestHelpers.ParseToolTextPayload(btwRes))
            {
                var root = doc.RootElement;
                Assert.True(root.GetProperty("succeeded").GetBoolean());
                Assert.Equal(btwShaBefore, root.GetProperty("sourceSha256").GetString());
                Assert.Equal(BarTenderParseModes.FallbackUnparsed, root.GetProperty("parseMode").GetString());
                Assert.False(root.GetProperty("dimensionsExtracted").GetBoolean());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("extractedPage").ValueKind);
                Assert.Equal(80.0, root.GetProperty("defaultDraftPage").GetProperty("labelWidthMm").GetDouble(), 2);
                Assert.Equal(50.0, root.GetProperty("defaultDraftPage").GetProperty("labelHeightMm").GetDouble(), 2);
                Assert.Equal(0, root.GetProperty("extractedNamedDataSources").GetArrayLength());
                Assert.Equal(0, root.GetProperty("textObjectCount").GetInt32());
                Assert.Equal(0, root.GetProperty("barcodeObjectCount").GetInt32());
                var riskTypes = root.GetProperty("risks").EnumerateArray()
                    .Select(r => r.GetProperty("riskType").GetString()).ToList();
                Assert.Contains("BinaryBtwRequiresBarTender", riskTypes);
            }

            // 3. Corrupted XML -> TEMPLATE_CORRUPTED; unsupported extension -> INVALID_ARGUMENT
            var brokenXml = ws.PathInRoot("broken.xml");
            File.WriteAllText(brokenXml, "<Response><Broken", Encoding.UTF8);
            var brokenRes = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "broken.xml"
            }), TestContext.Current.CancellationToken);
            Assert.True(brokenRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(brokenRes))
            {
                Assert.Equal("TEMPLATE_CORRUPTED", errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var txtPath = ws.PathInRoot("notes.txt");
            File.WriteAllText(txtPath, "hello", Encoding.UTF8);
            var txtRes = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "notes.txt"
            }), TestContext.Current.CancellationToken);
            Assert.True(txtRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(txtRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
        }

        [Fact]
        public async Task TC_MCP_13_RealLocalBarTenderSdk_AnalyzesCopyOfY00486_61_WithoutTouchingOriginalOrWorkspace()
        {
            var originalSample = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "..", "docs", "reference", "samples", "Y00486_61.btw"));
            if (!File.Exists(originalSample) || string.IsNullOrWhiteSpace(LocalBarTender2016SdkProbe.FindLocalBarTenderSdkAssembly()))
            {
                Assert.Skip("本机未安装 BarTender 2016 SDK 或缺少 Y00486_61.btw 样本，显式跳过真实 SDK 验证。");
            }

            var originalShaBefore = McpTestHelpers.ComputeFileSha256(originalSample);
            using var ws = new TempWorkspace();
            var copyPath = ws.PathInRoot("Y00486_61_copy.btw");
            File.Copy(originalSample, copyPath, overwrite: true);
            var copyShaBefore = McpTestHelpers.ComputeFileSha256(copyPath);
            var filesBefore = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                logger: new FileDiagnosticLogger(ws.LogDir));

            var res = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "Y00486_61_copy.btw"
            }), TestContext.Current.CancellationToken);

            Assert.False(res.IsError);
            Assert.Equal(originalShaBefore, McpTestHelpers.ComputeFileSha256(originalSample));
            Assert.Equal(copyShaBefore, McpTestHelpers.ComputeFileSha256(copyPath));
            var filesAfter = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(filesBefore, filesAfter);

            using var doc = McpTestHelpers.ParseToolTextPayload(res);
            var root = doc.RootElement;
            Assert.Equal(BarTenderParseModes.BarTenderSdk, root.GetProperty("parseMode").GetString());
            Assert.Equal(copyShaBefore, root.GetProperty("sourceSha256").GetString());
            Assert.True(root.GetProperty("dimensionsExtracted").GetBoolean());
            Assert.True(root.GetProperty("extractedNamedDataSources").GetArrayLength() >= 10);
            Assert.InRange(root.GetProperty("extractedPage").GetProperty("labelWidthMm").GetDouble(), 79.0, 81.0);
            Assert.InRange(root.GetProperty("extractedPage").GetProperty("labelHeightMm").GetDouble(), 49.0, 51.0);
            Assert.True(root.GetProperty("risks").GetArrayLength() > 0);
        }

        [Fact]
        public async Task TC_MCP_14_DirectConvertWithoutConfirmation_GeneratesReopenableAlblPngRisksAndEnforcesOverwriteProtection()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: new DisabledBarTenderSdkProbe());
            var repo = new AlblTemplateRepository();

            var xmlPath = ws.PathInRoot("source_label.xml");
            File.WriteAllText(xmlPath, SampleBtxml, Encoding.UTF8);
            var sourceShaBefore = McpTestHelpers.ComputeFileSha256(xmlPath);

            // 1. Default direct conversion (NO confirmRisksAndSerial parameter)
            var defaultOut = ws.PathInRoot("default_draft.albl");
            var defaultRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "source_label.xml",
                outputPath = "default_draft.albl"
            }), TestContext.Current.CancellationToken);

            Assert.False(defaultRes.IsError);
            Assert.Equal(2, defaultRes.Content.Count);
            Assert.Equal("image", defaultRes.Content[1].Type);
            Assert.Equal("image/png", defaultRes.Content[1].MimeType);
            Assert.True(File.Exists(defaultOut));
            Assert.Equal(sourceShaBefore, McpTestHelpers.ComputeFileSha256(xmlPath));

            int widthPx, heightPx;
            using (var doc = McpTestHelpers.ParseToolTextPayload(defaultRes))
            {
                var root = doc.RootElement;
                Assert.True(root.GetProperty("succeeded").GetBoolean());
                Assert.Equal(sourceShaBefore, root.GetProperty("sourceSha256").GetString());
                Assert.Equal(BarTenderParseModes.Btxml, root.GetProperty("parseMode").GetString());
                Assert.True(root.GetProperty("dimensionsExtracted").GetBoolean());
                Assert.False(root.GetProperty("usedDefaultDimensions").GetBoolean());
                Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("designFingerprint").GetString()));
                widthPx = root.GetProperty("widthPx").GetInt32();
                heightPx = root.GetProperty("heightPx").GetInt32();
                Assert.Equal(203, root.GetProperty("dpi").GetInt32());
                var riskTypes = root.GetProperty("risks").EnumerateArray().Select(r => r.GetProperty("riskType").GetString()).ToList();
                Assert.Contains("VBScript", riskTypes);
                Assert.Contains("MultiSegment", riskTypes);
                Assert.Contains("LayoutAndSerialManualReview", riskTypes);
            }
            using (var bmp = McpTestHelpers.AssertValidPngBase64(defaultRes.Content[1].Data, widthPx, heightPx))
            {
                Assert.True(bmp.Width > 100 && bmp.Height > 100);
            }

            var loadedDefault = await repo.LoadAsync(defaultOut, TestContext.Current.CancellationToken);
            Assert.Equal(2, loadedDefault.Template.Elements.Count);
            Assert.Contains(loadedDefault.Template.Fields, f => string.Equals(f.DisplayName, "PN", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(loadedDefault.Template.Fields, f => f.SourceType == FieldSourceType.SerialNumber);

            // 2. Conversion with optional overrides (name, size, serial rule + initialSerialStart, previewDpi=300)
            var customOut = ws.PathInRoot("custom_draft.albl");
            var customRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "source_label.xml",
                outputPath = "custom_draft.albl",
                templateName = "Migrated_Custom",
                labelWidthMm = 75.0,
                labelHeightMm = 45.0,
                includeSerialField = true,
                serialFieldName = "SEQ",
                serialPrefix = "LOT-",
                serialSuffix = "-A",
                serialDigitLength = 5,
                initialSerialStart = 2616,
                previewDpi = 300
            }), TestContext.Current.CancellationToken);

            Assert.False(customRes.IsError);
            Assert.Equal(2, customRes.Content.Count);
            using (var doc = McpTestHelpers.ParseToolTextPayload(customRes))
            {
                var root = doc.RootElement;
                Assert.Equal("Migrated_Custom", root.GetProperty("templateName").GetString());
                Assert.Equal(300, root.GetProperty("dpi").GetInt32());
                var snObj = root.GetProperty("serialField");
                Assert.Equal("SEQ", snObj.GetProperty("displayName").GetString());
                Assert.Equal("LOT-", snObj.GetProperty("prefix").GetString());
                Assert.Equal("-A", snObj.GetProperty("suffix").GetString());
                Assert.Equal(5, snObj.GetProperty("digitLength").GetInt32());
                Assert.Equal(2616, snObj.GetProperty("initialStart").GetInt64());
                using (McpTestHelpers.AssertValidPngBase64(customRes.Content[1].Data, root.GetProperty("widthPx").GetInt32(), root.GetProperty("heightPx").GetInt32())) { }
            }

            var loadedCustom = await repo.LoadAsync(customOut, TestContext.Current.CancellationToken);
            Assert.Equal("Migrated_Custom", loadedCustom.Template.Name);
            Assert.Equal(75.0, loadedCustom.Template.Page.LabelWidthMm, 4);
            Assert.Equal(45.0, loadedCustom.Template.Page.LabelHeightMm, 4);
            var snField = Assert.Single(loadedCustom.Template.Fields, f => f.SourceType == FieldSourceType.SerialNumber);
            Assert.Equal("SEQ", snField.DisplayName);
            Assert.Equal("LOT-", snField.SerialRule!.Prefix);
            Assert.Equal("-A", snField.SerialRule.Suffix);
            Assert.Equal(5, snField.SerialRule.DigitLength);
            Assert.Equal(2616, snField.SerialRule.InitialStart);

            // 3. Same source & output path MUST be rejected (even with different casing / absolute vs relative)
            var samePathRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "source_label.xml",
                outputPath = xmlPath.ToUpperInvariant(),
                overwrite = true
            }), TestContext.Current.CancellationToken);
            Assert.True(samePathRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(samePathRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(sourceShaBefore, McpTestHelpers.ComputeFileSha256(xmlPath));

            // 4. Existing output file rejected by default (overwrite=false), allowed when overwrite=true
            var customShaBefore = McpTestHelpers.ComputeFileSha256(customOut);
            var noOverwriteRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "source_label.xml",
                outputPath = "custom_draft.albl",
                templateName = "ShouldNotOverwrite"
            }), TestContext.Current.CancellationToken);
            Assert.True(noOverwriteRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(noOverwriteRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(customShaBefore, McpTestHelpers.ComputeFileSha256(customOut));

            var overwriteRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "source_label.xml",
                outputPath = "custom_draft.albl",
                templateName = "Overwritten_Draft",
                overwrite = true
            }), TestContext.Current.CancellationToken);
            Assert.False(overwriteRes.IsError);
            var reloadedOverwritten = await repo.LoadAsync(customOut, TestContext.Current.CancellationToken);
            Assert.Equal("Overwritten_Draft", reloadedOverwritten.Template.Name);
            Assert.Equal(sourceShaBefore, McpTestHelpers.ComputeFileSha256(xmlPath));

            // 5. Fallback .btw conversion reports dimensionsExtracted=false and distinguishes usedDefaultDimensions
            var fallbackBtw = ws.PathInRoot("fallback_convert.btw");
            File.WriteAllBytes(fallbackBtw, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

            var fbDefaultRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "fallback_convert.btw",
                outputPath = "fallback_default.albl"
            }), TestContext.Current.CancellationToken);
            Assert.False(fbDefaultRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(fbDefaultRes))
            {
                var root = doc.RootElement;
                Assert.Equal(BarTenderParseModes.FallbackUnparsed, root.GetProperty("parseMode").GetString());
                Assert.False(root.GetProperty("dimensionsExtracted").GetBoolean());
                Assert.True(root.GetProperty("usedDefaultDimensions").GetBoolean());
            }

            var fbExplicitRes = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "fallback_convert.btw",
                outputPath = "fallback_explicit.albl",
                labelWidthMm = 60.0,
                labelHeightMm = 30.0
            }), TestContext.Current.CancellationToken);
            Assert.False(fbExplicitRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(fbExplicitRes))
            {
                var root = doc.RootElement;
                Assert.Equal(BarTenderParseModes.FallbackUnparsed, root.GetProperty("parseMode").GetString());
                Assert.False(root.GetProperty("dimensionsExtracted").GetBoolean());
                Assert.False(root.GetProperty("usedDefaultDimensions").GetBoolean());
            }
        }

        [Fact]
        public async Task TC_MCP_15_DualChannelDiscoverySchemaUnknownArgsWhitelistAndToctouHardLinkProtection()
        {
            var ct = TestContext.Current.CancellationToken;
            using var ws = new TempWorkspace();
            var xmlPath = ws.PathInRoot("dual_channel.xml");
            File.WriteAllText(xmlPath, SampleBtxml, Encoding.UTF8);
            var xmlShaBefore = McpTestHelpers.ComputeFileSha256(xmlPath);

            // 1. Stdio real subprocess: discovers 9 tools, schema includes bartenderMigration, analyze & convert work
            var stdioRequests = new[]
            {
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"t38","version":"1.0"}}}""",
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_label_schema","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"analyze_bartender_template","arguments":{"sourcePath":"dual_channel.xml"}}}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"convert_bartender_template","arguments":{"sourcePath":"dual_channel.xml","outputPath":"stdio_out.albl"}}}"""
            };

            var (exitCode, _, lines, _) = await McpTestHelpers.RunMcpProcessAsync(stdioRequests, cliWorkspaceRoot: ws.Root);
            Assert.Equal(0, exitCode);
            Assert.Equal(5, lines.Length);

            using (var toolsDoc = JsonDocument.Parse(lines[1]))
            {
                var tools = toolsDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
                Assert.Equal(10, tools.Count);
                Assert.Contains(tools, t => t.GetProperty("name").GetString() == "export_albl_to_bartender");
                var convertTool = tools.Single(t => t.GetProperty("name").GetString() == "convert_bartender_template");
                Assert.False(convertTool.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("confirmRisksAndSerial", out _));
                Assert.False(convertTool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
            }

            using (var schemaDoc = JsonDocument.Parse(lines[2]))
            {
                var text = schemaDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                using var payload = JsonDocument.Parse(text);
                var mig = payload.RootElement.GetProperty("schema").GetProperty("bartenderMigration");
                Assert.False(mig.GetProperty("requiresConfirmationParameter").GetBoolean());
                Assert.True(mig.GetProperty("forbidsSameSourceAndOutputPath").GetBoolean());
            }

            using (var convDoc = JsonDocument.Parse(lines[4]))
            {
                var res = convDoc.RootElement.GetProperty("result");
                Assert.False(res.GetProperty("isError").GetBoolean());
                var img = res.GetProperty("content").EnumerateArray().First(c => c.GetProperty("type").GetString() == "image");
                Assert.Equal("image/png", img.GetProperty("mimeType").GetString());
                using (McpTestHelpers.AssertValidPngBase64(img.GetProperty("data").GetString())) { }
            }
            Assert.True(File.Exists(ws.PathInRoot("stdio_out.albl")));

            // 2. HTTP server on 127.0.0.1: discovers same 9 tools and converts consistently
            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: new DisabledBarTenderSdkProbe());
            var port = FindFreeLoopbackPort();
            using var server = new McpHttpServer(dispatcher, port);
            server.Start();

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","id":10,"method":"tools/list"}""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                Assert.Equal(10, doc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());
            }

            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"convert_bartender_template","arguments":{"sourcePath":"dual_channel.xml","outputPath":"http_out.albl"}}}""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var res = doc.RootElement.GetProperty("result");
                Assert.False(res.GetProperty("isError").GetBoolean());
                var img = res.GetProperty("content").EnumerateArray().First(c => c.GetProperty("type").GetString() == "image");
                using (McpTestHelpers.AssertValidPngBase64(img.GetProperty("data").GetString())) { }
            }
            Assert.True(File.Exists(ws.PathInRoot("http_out.albl")));

            // 3. Unknown / misspelled parameters rejected (strict additionalProperties: false)
            var unknownAnalyze = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "dual_channel.xml",
                extraParam = true
            }), ct);
            Assert.True(unknownAnalyze.IsError);
            using (var err = McpTestHelpers.ParseToolTextPayload(unknownAnalyze))
            {
                Assert.Equal("INVALID_ARGUMENT", err.RootElement.GetProperty("errorCode").GetString());
            }

            var unknownConvert = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "dual_channel.xml",
                outputPath = "never.albl",
                confirmRisksAndSerial = true
            }), ct);
            Assert.True(unknownConvert.IsError);
            Assert.False(File.Exists(ws.PathInRoot("never.albl")));
            using (var err = McpTestHelpers.ParseToolTextPayload(unknownConvert))
            {
                Assert.Equal("INVALID_ARGUMENT", err.RootElement.GetProperty("errorCode").GetString());
            }

            // 4. Whitelist escape, sibling prefix, hard link & TOCTOU lock-wait tampering rejected & sanitized
            var siblingXml = ws.PathInSibling("escape.xml");
            File.WriteAllText(siblingXml, SampleBtxml, Encoding.UTF8);

            var escapeSrc = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = siblingXml
            }), ct);
            Assert.True(escapeSrc.IsError);
            Assert.DoesNotContain(ws.SiblingRoot, escapeSrc.Content[0].Text!, StringComparison.OrdinalIgnoreCase);

            var escapeDst = await dispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "dual_channel.xml",
                outputPath = @"..\ws_sibling\escape.albl"
            }), ct);
            Assert.True(escapeDst.IsError);
            Assert.False(File.Exists(ws.PathInSibling("escape.albl")));
            Assert.DoesNotContain(ws.SiblingRoot, escapeDst.Content[0].Text!, StringComparison.OrdinalIgnoreCase);

            // Hard link source rejected (hard assertion on NTFS; no silent return)
            var hardLinkSrc = ws.PathInRoot("hardlinked.xml");
            Assert.True(CreateHardLinkW(hardLinkSrc, siblingXml, IntPtr.Zero), "NTFS 测试工作区应成功创建硬链接以验证硬链接拒绝防护。");
            var hlRes = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "hardlinked.xml"
            }), ct);
            Assert.True(hlRes.IsError);
            using (var err = McpTestHelpers.ParseToolTextPayload(hlRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", err.RootElement.GetProperty("errorCode").GetString());
            }

            // TOCTOU: replace sourcePath with a hard link while waiting for target lock -> caught inside lock!
            var toctouSrc = ws.PathInRoot("toctou_src.xml");
            File.WriteAllText(toctouSrc, SampleBtxml, Encoding.UTF8);
            var toctouTarget = ws.PathInRoot("toctou_out.albl");
            var hookLock = new HookableLockProvider
            {
                OnAfterAcquire = _ =>
                {
                    // Simulate attacker swapping source file with a hard link to an outside file during lock acquisition
                    File.Delete(toctouSrc);
                    CreateHardLinkW(toctouSrc, siblingXml, IntPtr.Zero);
                }
            };
            var toctouDispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                lockProvider: hookLock,
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: new DisabledBarTenderSdkProbe());

            var toctouRes = await toctouDispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "toctou_src.xml",
                outputPath = "toctou_out.albl"
            }), ct);
            Assert.True(toctouRes.IsError);
            Assert.False(File.Exists(toctouTarget));
            Assert.DoesNotContain(ws.Root, toctouRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            using (var err = McpTestHelpers.ParseToolTextPayload(toctouRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", err.RootElement.GetProperty("errorCode").GetString());
            }

            Assert.Equal(xmlShaBefore, McpTestHelpers.ComputeFileSha256(xmlPath));
        }

        [Fact]
        public async Task TC_MCP_15_R1_01_HandleBoundReadOnlySource_BlocksExternalDeleteWriteAndPostLockRaces()
        {
            var ct = TestContext.Current.CancellationToken;
            using var ws = new TempWorkspace();
            var guard = new WorkspacePathGuard(ws.Root);

            var srcPath = ws.PathInRoot("locked_source.xml");
            File.WriteAllText(srcPath, SampleBtxml, Encoding.UTF8);

            // 1. While handle-bound read-only stream is held open, external delete, rename, and write MUST fail (no FILE_SHARE_DELETE/WRITE)
            using (var verifiedStream = guard.OpenVerifiedReadOnlySource("locked_source.xml", out var verifiedPath))
            {
                Assert.Equal(Path.GetFullPath(srcPath), verifiedPath, ignoreCase: true);

                Assert.Throws<IOException>(() => File.Delete(srcPath));
                Assert.Throws<IOException>(() => File.Move(srcPath, ws.PathInRoot("moved.xml")));
                Assert.Throws<IOException>(() =>
                {
                    using var writeAttempt = new FileStream(srcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                });

                // Concurrent read-only open is still permitted
                using var readAttempt = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                Assert.True(readAttempt.Length > 0);
                Assert.True(verifiedStream.Length > 0);
            }

            // 2. Post-lock race: replacing source with a directory during lock wait is safely rejected
            var raceDirSrc = ws.PathInRoot("race_dir_src.xml");
            File.WriteAllText(raceDirSrc, SampleBtxml, Encoding.UTF8);
            var raceDirLock = new HookableLockProvider
            {
                OnAfterAcquire = _ =>
                {
                    File.Delete(raceDirSrc);
                    Directory.CreateDirectory(raceDirSrc);
                }
            };
            var dirRaceDispatcher = new McpLabelToolDispatcher(
                guard,
                lockProvider: raceDirLock,
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: new DisabledBarTenderSdkProbe());

            var dirRaceRes = await dirRaceDispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "race_dir_src.xml",
                outputPath = "race_dir_out.albl"
            }), ct);
            Assert.True(dirRaceRes.IsError);
            Assert.False(File.Exists(ws.PathInRoot("race_dir_out.albl")));

            // 3. Post-lock race: replacing target with a hard link to an outside file during lock wait is safely rejected
            var outsideTarget = ws.PathInSibling("outside_target.albl");
            File.WriteAllText(outsideTarget, "PROTECTED_OUTSIDE_CONTENT", Encoding.UTF8);
            var outsideShaBefore = McpTestHelpers.ComputeFileSha256(outsideTarget);
            var raceOutPath = ws.PathInRoot("race_target_out.albl");

            var targetRaceLock = new HookableLockProvider
            {
                OnAfterAcquire = _ =>
                {
                    Assert.True(CreateHardLinkW(raceOutPath, outsideTarget, IntPtr.Zero));
                }
            };
            var targetRaceDispatcher = new McpLabelToolDispatcher(
                guard,
                lockProvider: targetRaceLock,
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: new DisabledBarTenderSdkProbe());

            var targetRaceRes = await targetRaceDispatcher.CallToolAsync("convert_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "locked_source.xml",
                outputPath = "race_target_out.albl",
                overwrite = true
            }), ct);
            Assert.True(targetRaceRes.IsError);
            Assert.Equal(outsideShaBefore, McpTestHelpers.ComputeFileSha256(outsideTarget));
            using (var err = McpTestHelpers.ParseToolTextPayload(targetRaceRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", err.RootElement.GetProperty("errorCode").GetString());
            }
        }

        [Fact]
        public async Task TC_MCP_13_R1_02_TempInsideWorkspaceAndProbeTimeout_ZeroWorkspaceWritesAndTempCleaned()
        {
            var ct = TestContext.Current.CancellationToken;
            using var ws = new TempWorkspace();
            var btwPath = ws.PathInRoot("probe_timeout.btw");
            File.WriteAllBytes(btwPath, Encoding.ASCII.GetBytes("Bar Tender Format File 10.1 test payload"));
            var btwShaBefore = McpTestHelpers.ComputeFileSha256(btwPath);
            var filesBefore = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

            string? capturedWorkDir = null;
            var fallbackAppData = Path.Combine(ws.SiblingRoot, "localappdata");
            Directory.CreateDirectory(fallbackAppData);

            var probe = new LocalBarTender2016SdkProbe(
                timeoutMs: 300,
                primaryTempRootProvider: () => Path.Combine(ws.Root, "temp_inside_ws"),
                fallbackAppDataProvider: () => fallbackAppData,
                sdkAssemblyResolver: () => "fake-sdk.dll",
                processStartInfoFactory: (_, _) => new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                },
                onWorkDirCreated: wd => capturedWorkDir = wd);

            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                logger: new FileDiagnosticLogger(ws.LogDir),
                barTenderSdkProbe: probe);

            var res = await dispatcher.CallToolAsync("analyze_bartender_template", McpTestHelpers.ToJsonElement(new
            {
                sourcePath = "probe_timeout.btw"
            }), ct);

            Assert.False(res.IsError);
            Assert.Equal(btwShaBefore, McpTestHelpers.ComputeFileSha256(btwPath));
            var filesAfter = Directory.GetFileSystemEntries(ws.Root, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(filesBefore, filesAfter);
            Assert.False(string.IsNullOrWhiteSpace(capturedWorkDir));
            Assert.False(LocalBarTender2016SdkProbe.IsPathUnderDirectory(capturedWorkDir!, ws.Root));
            Assert.False(Directory.Exists(capturedWorkDir));

            using var doc = McpTestHelpers.ParseToolTextPayload(res);
            var root = doc.RootElement;
            Assert.Equal(BarTenderParseModes.FallbackUnparsed, root.GetProperty("parseMode").GetString());
            Assert.False(root.GetProperty("dimensionsExtracted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("extractedPage").ValueKind);
        }
    }
}
