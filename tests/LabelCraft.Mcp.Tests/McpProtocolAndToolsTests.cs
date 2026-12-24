using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpProtocolAndToolsTests
    {
        [Fact]
        public async Task TC_MCP_01_StdioProcessHandshakeDiscoveryAndProtocolErrors()
        {
            using var ws = new TempWorkspace();
            var requests = new[]
            {
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""",
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                """{"jsonrpc":"2.0","id":"ping-1","method":"ping"}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
                """{malformed json""",
                """{"jsonrpc":"1.0","id":3,"method":"ping"}""",
                """{"jsonrpc":"2.0","id":4,"method":"unknown/method"}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"non_existent_tool","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":6,"method":"initialize","params":{"protocolVersion":"9999-99-99","capabilities":{},"clientInfo":{"name":"future","version":"9.9"}}}""",
                """{"jsonrpc":"2.0","id":7,"method":"initialize","params":{"capabilities":{}}}""",
                """{"jsonrpc":"2.0","id":8,"method":"initialize","params":{"protocolVersion":12345}}"""
            };

            var (exitCode, rawBytes, lines, _) = await McpTestHelpers.RunMcpProcessAsync(requests, cliWorkspaceRoot: ws.Root);

            Assert.Equal(0, exitCode);
            // Verify UTF-8 without BOM
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
            // 11 input lines minus 1 notification = exactly 10 JSON-RPC responses on stdout (no log pollution!)
            Assert.Equal(10, lines.Length);

            // 1. initialize
            using (var d0 = JsonDocument.Parse(lines[0]))
            {
                Assert.Equal("2.0", d0.RootElement.GetProperty("jsonrpc").GetString());
                Assert.Equal(1, d0.RootElement.GetProperty("id").GetInt32());
                var res = d0.RootElement.GetProperty("result");
                Assert.Equal("2024-11-05", res.GetProperty("protocolVersion").GetString());
                Assert.Equal("LabelCraft.Mcp", res.GetProperty("serverInfo").GetProperty("name").GetString());
            }

            // 2. ping (notification produced NO line!)
            using (var d1 = JsonDocument.Parse(lines[1]))
            {
                Assert.Equal("ping-1", d1.RootElement.GetProperty("id").GetString());
                Assert.True(d1.RootElement.TryGetProperty("result", out _));
            }

            // 3. tools/list => exact 9 tools, print_label has NO confirm and NO quantity maximum
            using (var d2 = JsonDocument.Parse(lines[2]))
            {
                var tools = d2.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
                var names = tools.Select(t => t.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(10, names.Count);
                Assert.Contains("export_albl_to_bartender", names);
                Assert.Contains("get_label_schema", names);
                Assert.Contains("inspect_label", names);
                Assert.Contains("create_label", names);
                Assert.Contains("update_label", names);
                Assert.Contains("render_label_preview", names);
                Assert.Contains("list_printers", names);
                Assert.Contains("print_label", names);
                Assert.Contains("analyze_bartender_template", names);
                Assert.Contains("convert_bartender_template", names);

                var printTool = tools.Single(t => t.GetProperty("name").GetString() == "print_label");
                var props = printTool.GetProperty("inputSchema").GetProperty("properties");
                Assert.False(props.TryGetProperty("confirm", out _));
                Assert.False(props.GetProperty("fixedQuantity").TryGetProperty("maximum", out _));
                Assert.False(props.GetProperty("serialCount").TryGetProperty("maximum", out _));
                Assert.False(props.GetProperty("copiesPerSerial").TryGetProperty("maximum", out _));

                var updateTool = tools.Single(t => t.GetProperty("name").GetString() == "update_label");
                var updateRequired = updateTool.GetProperty("inputSchema").GetProperty("required")
                    .EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
                Assert.Contains("expectedDesignFingerprint", updateRequired);
            }

            // 4. Parse error (-32700)
            using (var d3 = JsonDocument.Parse(lines[3]))
            {
                Assert.Equal(JsonRpcErrorCodes.ParseError, d3.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }

            // 5. Invalid Request (-32600)
            using (var d4 = JsonDocument.Parse(lines[4]))
            {
                Assert.Equal(JsonRpcErrorCodes.InvalidRequest, d4.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }

            // 6. Method not found (-32601)
            using (var d5 = JsonDocument.Parse(lines[5]))
            {
                Assert.Equal(JsonRpcErrorCodes.MethodNotFound, d5.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }

            // 7. Unknown tool (-32602)
            using (var d6 = JsonDocument.Parse(lines[6]))
            {
                Assert.Equal(JsonRpcErrorCodes.InvalidParams, d6.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }

            // 8. Unsupported protocolVersion ("9999-99-99") => NEVER echoed back; returns server's latest supported version
            using (var d7 = JsonDocument.Parse(lines[7]))
            {
                var negotiated = d7.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString();
                Assert.NotEqual("9999-99-99", negotiated);
                Assert.Equal(McpStdioServer.LatestProtocolVersion, negotiated);
                Assert.Contains(negotiated, McpStdioServer.SupportedProtocolVersions);
            }

            // 9. Missing protocolVersion => InvalidParams (-32602)
            using (var d8 = JsonDocument.Parse(lines[8]))
            {
                Assert.Equal(JsonRpcErrorCodes.InvalidParams, d8.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }

            // 10. Non-string protocolVersion => InvalidParams (-32602)
            using (var d9 = JsonDocument.Parse(lines[9]))
            {
                Assert.Equal(JsonRpcErrorCodes.InvalidParams, d9.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }
        }

        [Fact]
        public async Task TC_MCP_02_SchemaCreateLabelPngAndRejectInvalidInput()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // 1. get_label_schema
            var schemaRes = await dispatcher.CallToolAsync("get_label_schema", null, CancellationToken.None);
            Assert.False(schemaRes.IsError);
            using (var schemaDoc = McpTestHelpers.ParseToolTextPayload(schemaRes))
            {
                var schema = schemaDoc.RootElement.GetProperty("schema");
                Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, schema.GetProperty("maxSupportedSchemaVersion").GetInt32());
                Assert.Equal(19, schema.GetProperty("enums").GetProperty("barcodeSymbology").GetArrayLength());
            }

            // 2. create_label valid template
            var createArgs = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "created_demo.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Created Demo")
            });
            var createRes = await dispatcher.CallToolAsync("create_label", createArgs, CancellationToken.None);
            Assert.False(createRes.IsError);
            Assert.Equal(2, createRes.Content.Count);
            Assert.Equal("image", createRes.Content[1].Type);
            Assert.Equal("image/png", createRes.Content[1].MimeType);

            int widthPx, heightPx;
            using (var payload = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                Assert.True(payload.RootElement.GetProperty("succeeded").GetBoolean());
                widthPx = payload.RootElement.GetProperty("widthPx").GetInt32();
                heightPx = payload.RootElement.GetProperty("heightPx").GetInt32();
                Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("designFingerprint").GetString()));
            }

            using (var bmp = McpTestHelpers.AssertValidPngBase64(createRes.Content[1].Data, widthPx, heightPx))
            {
                Assert.True(bmp.Width > 100);
            }

            // Verify file can be reopened by repository
            var repo = new AlblTemplateRepository();
            var loaded = await repo.LoadAsync(ws.PathInRoot("created_demo.albl"), TestContext.Current.CancellationToken);
            Assert.Equal("Created Demo", loaded.Template.Name);
            Assert.Equal(2, loaded.Template.Elements.Count);
            Assert.NotNull(loaded.PreviewPng);

            // Default overwrite=false refuses overwriting existing file
            var dupRes = await dispatcher.CallToolAsync("create_label", createArgs, CancellationToken.None);
            Assert.True(dupRes.IsError);
            using (var dupPayload = McpTestHelpers.ParseToolTextPayload(dupRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", dupPayload.RootElement.GetProperty("errorCode").GetString());
            }

            // 3. Invalid structure => stable error, NO file left behind
            var badPath = ws.PathInRoot("invalid_label.albl");
            var invalidArgs = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "invalid_label.albl",
                template = new
                {
                    name = "Bad Page",
                    page = new { labelWidthMm = -10.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = Array.Empty<object>()
                }
            });
            var invalidRes = await dispatcher.CallToolAsync("create_label", invalidArgs, CancellationToken.None);
            Assert.True(invalidRes.IsError);
            Assert.False(File.Exists(badPath));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(invalidRes))
            {
                Assert.Equal("TEMPLATE_CORRUPTED", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
        }

        [Fact]
        public async Task TC_MCP_03_InspectIncrementalUpdateRuntimePreservationAndDesignConflict()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();
            var path = ws.PathInRoot("inc.albl");

            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inc.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Initial Name")
            }), CancellationToken.None);
            Assert.False(createRes.IsError);

            // Inspect template
            var inspectRes = await dispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inc.albl"
            }), CancellationToken.None);
            Assert.False(inspectRes.IsError);

            string initialFingerprint;
            string templateId;
            using (var inspectDoc = McpTestHelpers.ParseToolTextPayload(inspectRes))
            {
                initialFingerprint = inspectDoc.RootElement.GetProperty("designFingerprint").GetString()!;
                templateId = inspectDoc.RootElement.GetProperty("templateId").GetString()!;
                Assert.Equal("Initial Name", inspectDoc.RootElement.GetProperty("template").GetProperty("name").GetString());
            }

            // Simulate concurrent print process updating runtime state (serial progress & lastManualValues) on disk
            var diskRuntime = new TemplateRuntimeState();
            diskRuntime.LastManualValues["f_pn"] = "P-CONCURRENT";
            diskRuntime.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 42,
                RulePrefixSnapshot = "S",
                RuleSuffixSnapshot = "",
                RuleDigitLengthSnapshot = 4,
                LastUsedDateLocal = "2026-12-15"
            };
            await repo.SaveRuntimeStateAtomicAsync(path, diskRuntime, TestContext.Current.CancellationToken);

            // Incremental update with expectedDesignFingerprint (runtime state changed, design did NOT!)
            var updateRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inc.albl",
                expectedDesignFingerprint = initialFingerprint,
                expectedTemplateId = templateId,
                patch = new
                {
                    name = "Updated Name",
                    patchElements = new object[]
                    {
                        new { id = "el_text_1", xMm = 8.5, fontSizePt = 12.0 }
                    }
                }
            }), CancellationToken.None);
            Assert.False(updateRes.IsError);
            Assert.Equal(2, updateRes.Content.Count);
            Assert.Equal("image", updateRes.Content[1].Type);
            Assert.Equal("image/png", updateRes.Content[1].MimeType);
            using (McpTestHelpers.AssertValidPngBase64(updateRes.Content[1].Data)) { }

            // Reopen and verify: modified element updated, unmodified barcode kept, latest runtime state preserved!
            var reloaded = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal("Updated Name", reloaded.Template.Name);
            var textEl = Assert.IsType<TextElement>(reloaded.Template.Elements.Single(e => e.Id == "el_text_1"));
            Assert.Equal(8.5, textEl.XMm);
            Assert.Equal(12.0, textEl.FontSizePt);
            var bcEl = Assert.IsType<BarcodeElement>(reloaded.Template.Elements.Single(e => e.Id == "el_bc_1"));
            Assert.Equal(4.0, bcEl.XMm);
            Assert.Equal("P-CONCURRENT", reloaded.RuntimeState.LastManualValues["f_pn"]);
            Assert.Equal(42, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            Assert.Equal("2026-12-15", reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedDateLocal);

            // Design-state conflict: missing or blank expectedDesignFingerprint MUST be rejected without modifying disk file!
            var hashBeforeConflict = McpTestHelpers.ComputeFileSha256(path);
            var missingFpRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inc.albl",
                patch = new { name = "Should Not Overwrite Without FP" }
            }), CancellationToken.None);
            Assert.True(missingFpRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(missingFpRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(hashBeforeConflict, McpTestHelpers.ComputeFileSha256(path));

            var blankFpRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inc.albl",
                expectedDesignFingerprint = "   ",
                patch = new { name = "Should Not Overwrite Blank FP" }
            }), CancellationToken.None);
            Assert.True(blankFpRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(blankFpRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(hashBeforeConflict, McpTestHelpers.ComputeFileSha256(path));

            // Design-state conflict: stale initialFingerprint must fail-closed without overwriting disk file!
            var conflictRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inc.albl",
                expectedDesignFingerprint = initialFingerprint,
                patch = new { name = "Should Not Overwrite" }
            }), CancellationToken.None);
            Assert.True(conflictRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(conflictRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(hashBeforeConflict, McpTestHelpers.ComputeFileSha256(path));
        }

        [Fact]
        public async Task TC_MCP_03_ControlledConcurrentPrintAndUpdatePreservesSerialProgress()
        {
            using var ws = new TempWorkspace();
            var backend = new MockPrintBackend { ValidPrinterName = "ConcurrentMockPrinter", Dpi = 203 };
            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                printBackend: backend,
                logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();
            var path = ws.PathInRoot("concurrent_print_update.albl");

            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "concurrent_print_update.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Before Concurrent")
            }), CancellationToken.None);
            Assert.False(createRes.IsError);

            string initialFingerprint;
            using (var createDoc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                initialFingerprint = createDoc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            var printHoldingLock = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePrint = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            backend.OnSubmittingAsync = async (_, ct) =>
            {
                printHoldingLock.TrySetResult(true);
                await releasePrint.Task.WaitAsync(ct).ConfigureAwait(false);
            };

            // 1. Start print_label (SerialIncrement, 5 serials) which acquires cross-process lock, persists serial=5, then pauses inside SubmitAsync
            var printTask = dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "concurrent_print_update.albl",
                printerName = "ConcurrentMockPrinter",
                mode = "SerialIncrement",
                serialCount = 5,
                copiesPerSerial = 1,
                fieldValues = new Dictionary<string, string> { ["PN"] = "P-CONC-5" }
            }), TestContext.Current.CancellationToken);

            await printHoldingLock.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            // 2. While print_label holds the lock, start update_label concurrently using initialFingerprint
            var updateTask = dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "concurrent_print_update.albl",
                expectedDesignFingerprint = initialFingerprint,
                patch = new
                {
                    name = "Merged After Print",
                    patchElements = new object[]
                    {
                        new { id = "el_text_1", fontSizePt = 13.5 }
                    }
                }
            }), TestContext.Current.CancellationToken);

            // Verify update_label is genuinely queued waiting for the cross-process lock
            await Task.Delay(120, TestContext.Current.CancellationToken);
            Assert.False(updateTask.IsCompleted);

            // 3. Release print_label and await both operations
            releasePrint.TrySetResult(true);
            var printRes = await printTask;
            var updateRes = await updateTask;

            Assert.False(printRes.IsError);
            Assert.False(updateRes.IsError);
            Assert.Equal(1, backend.SubmitCount);

            // 4. Reload from disk: BOTH design patch AND concurrent print's serial progress (5) must be preserved!
            var reloaded = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal("Merged After Print", reloaded.Template.Name);
            var textEl = Assert.IsType<TextElement>(reloaded.Template.Elements.Single(e => e.Id == "el_text_1"));
            Assert.Equal(13.5, textEl.FontSizePt);
            Assert.True(reloaded.RuntimeState.SerialProgressMap.TryGetValue("f_sn", out var progress));
            Assert.Equal(5, progress!.LastUsedNumber);
        }

        [Fact]
        public async Task TC_MCP_04_RenderLabelPreviewIsReadOnlyAndHandlesHardErrors()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();
            var path = ws.PathInRoot("preview_ro.albl");

            await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "preview_ro.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Preview RO")
            }), CancellationToken.None);

            var initialRuntime = new TemplateRuntimeState();
            initialRuntime.LastManualValues["f_pn"] = "OLD-PN";
            initialRuntime.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 100,
                RulePrefixSnapshot = "S",
                RuleSuffixSnapshot = "",
                RuleDigitLengthSnapshot = 4
            };
            await repo.SaveRuntimeStateAtomicAsync(path, initialRuntime, TestContext.Current.CancellationToken);

            var hashBefore = McpTestHelpers.ComputeFileSha256(path);

            // Render preview with override field value + thumbnail scaling + 1bpp
            var previewRes = await dispatcher.CallToolAsync("render_label_preview", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "preview_ro.albl",
                fieldValues = new Dictionary<string, string> { ["pn"] = "TEMP-999" },
                dpi = 203,
                maxWidthPx = 320,
                use1bpp = true,
                strictValidation = true
            }), CancellationToken.None);

            Assert.False(previewRes.IsError);
            Assert.Equal(2, previewRes.Content.Count);
            Assert.Equal("image", previewRes.Content[1].Type);
            Assert.Equal("image/png", previewRes.Content[1].MimeType);

            using (var payload = McpTestHelpers.ParseToolTextPayload(previewRes))
            {
                Assert.Equal(320, payload.RootElement.GetProperty("widthPx").GetInt32());
                Assert.Equal("TEMP-999", payload.RootElement.GetProperty("resolvedFieldValues").GetProperty("f_pn").GetString());
            }

            using (var bmp = McpTestHelpers.AssertValidPngBase64(previewRes.Content[1].Data, expectedWidth: 320))
            {
                // 1bpp mode must only contain pure black or pure white pixels
                foreach (var px in bmp.Pixels)
                {
                    var isBlack = px.Red == 0 && px.Green == 0 && px.Blue == 0;
                    var isWhite = px.Red == 255 && px.Green == 255 && px.Blue == 255;
                    Assert.True(isBlack || isWhite);
                }
            }

            // File bytes, LastManualValues, and SerialProgress must be 100% untouched!
            Assert.Equal(hashBefore, McpTestHelpers.ComputeFileSha256(path));
            var afterLoaded = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal("OLD-PN", afterLoaded.RuntimeState.LastManualValues["f_pn"]);
            Assert.Equal(100, afterLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

            // Hard error: invalid DPI => no image block
            var badDpiRes = await dispatcher.CallToolAsync("render_label_preview", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "preview_ro.albl",
                dpi = 0
            }), CancellationToken.None);
            Assert.True(badDpiRes.IsError);
            Assert.Single(badDpiRes.Content);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(badDpiRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // Hard error: unknown SDK field => no image block
            var unknownFieldRes = await dispatcher.CallToolAsync("render_label_preview", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "preview_ro.albl",
                fieldValues = new Dictionary<string, string> { ["UNKNOWN_KEY"] = "123" }
            }), CancellationToken.None);
            Assert.True(unknownFieldRes.IsError);
            Assert.Single(unknownFieldRes.Content);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(unknownFieldRes))
            {
                Assert.Equal("SDK_FIELD_UNKNOWN", errDoc.RootElement.GetProperty("errorCode").GetString());
            }
        }
    }
}
