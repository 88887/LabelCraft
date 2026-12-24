using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    public sealed class McpPrintingAndSecurityTests
    {
        [Fact]
        public async Task TC_MCP_05_ListPrintersAndPrintLabelPipelineSemantics()
        {
            using var ws = new TempWorkspace();
            var backend = new MockPrintBackend { ValidPrinterName = "Zebra_ZT410_Mock", Dpi = 300 };
            var enumerator = new MockPrinterEnumerator(
                new PrinterSummary
                {
                    Name = "Zebra_ZT410_Mock",
                    IsDefault = true,
                    IsAvailable = true,
                    DpiX = 300,
                    DpiY = 300,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50,
                    IsOnline = true,
                    StatusText = "就绪"
                });

            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                printBackend: backend,
                printerEnumerator: enumerator,
                logger: new FileDiagnosticLogger(ws.LogDir));

            // 1. list_printers
            var listRes = await dispatcher.CallToolAsync("list_printers", null, CancellationToken.None);
            Assert.False(listRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(listRes))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
                Assert.Equal("Zebra_ZT410_Mock", doc.RootElement.GetProperty("printers")[0].GetProperty("name").GetString());
            }

            // Also verify real WindowsPrinterEnumerator doesn't throw on host OS
            var realEnum = new WindowsPrinterEnumerator();
            Assert.NotNull(realEnum.EnumeratePrinters());

            // Create template
            var tplPath = ws.PathInRoot("print_demo.albl");
            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "print_demo.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Print Demo")
            }), CancellationToken.None);
            Assert.False(createRes.IsError);

            // 2. SerialIncrement: verify serial progress is persisted BEFORE SubmitAsync is invoked!
            long? serialOnDiskDuringSubmit = null;
            var repo = new AlblTemplateRepository();
            backend.OnSubmitting = _ =>
            {
                var snap = repo.LoadAsync(tplPath).GetAwaiter().GetResult();
                if (snap.RuntimeState.SerialProgressMap.TryGetValue("f_sn", out var p))
                {
                    serialOnDiskDuringSubmit = p.LastUsedNumber;
                }
            };

            var printRes = await dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "print_demo.albl",
                printerName = "Zebra_ZT410_Mock",
                mode = "SerialIncrement",
                serialCount = 3,
                copiesPerSerial = 2,
                fieldValues = new Dictionary<string, string> { ["PN"] = "P-PRINT-1" }
            }), CancellationToken.None);

            Assert.False(printRes.IsError);
            Assert.Equal(1, backend.SubmitCount);
            Assert.Equal(300, backend.LastJob!.TargetDpi);
            Assert.Equal(3, serialOnDiskDuringSubmit); // Persisted BEFORE queue submission!

            using (var doc = McpTestHelpers.ParseToolTextPayload(printRes))
            {
                Assert.True(doc.RootElement.GetProperty("submitted").GetBoolean());
                Assert.Equal(6, doc.RootElement.GetProperty("totalLabelsSubmitted").GetInt32());
                Assert.True(doc.RootElement.GetProperty("serialProgressPersisted").GetBoolean());
            }

            // 3. Invalid quantity => QUANTITY_INVALID, no submission, no progress advance
            var badQtyRes = await dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "print_demo.albl",
                printerName = "Zebra_ZT410_Mock",
                mode = "SerialIncrement",
                serialCount = 0,
                copiesPerSerial = 1
            }), CancellationToken.None);
            Assert.True(badQtyRes.IsError);
            Assert.Equal(1, backend.SubmitCount);
            using (var doc = McpTestHelpers.ParseToolTextPayload(badQtyRes))
            {
                Assert.Equal("QUANTITY_INVALID", doc.RootElement.GetProperty("errorCode").GetString());
            }

            // 4. Invalid printer => PRINTER_INVALID, no submission, no progress advance
            var badPrinterRes = await dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "print_demo.albl",
                printerName = "FakePrinter_999",
                mode = "SerialIncrement",
                serialCount = 2,
                copiesPerSerial = 1
            }), CancellationToken.None);
            Assert.True(badPrinterRes.IsError);
            Assert.Equal(1, backend.SubmitCount);
            using (var doc = McpTestHelpers.ParseToolTextPayload(badPrinterRes))
            {
                Assert.Equal("PRINTER_INVALID", doc.RootElement.GetProperty("errorCode").GetString());
            }

            var afterErrors = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
            Assert.Equal(3, afterErrors.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
        }

        [Fact]
        public async Task TC_MCP_06_SpoolerRejectionDoesNotRollbackAndNoQuantityCapOrConfirm()
        {
            using var ws = new TempWorkspace();
            var backend = new MockPrintBackend { ValidPrinterName = "MockPrinter", Dpi = 203, RejectSubmission = true };
            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                printBackend: backend,
                logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();
            var tplPath = ws.PathInRoot("spooler_reject.albl");

            await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "spooler_reject.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Spooler Reject")
            }), CancellationToken.None);

            // 1. Spooler rejects after serial progress persisted => progress MUST NOT roll back
            var rejectRes = await dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "spooler_reject.albl",
                printerName = "MockPrinter",
                mode = "SerialIncrement",
                serialCount = 5,
                copiesPerSerial = 1
            }), CancellationToken.None);

            Assert.True(rejectRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(rejectRes))
            {
                Assert.Equal("SPOOLER_SUBMIT_FAILED", doc.RootElement.GetProperty("errorCode").GetString());
                Assert.True(doc.RootElement.GetProperty("serialProgressPersisted").GetBoolean());
                Assert.True(doc.RootElement.GetProperty("submissionAttempted").GetBoolean());
            }
            var afterReject = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
            Assert.Equal(5, afterReject.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

            // 2. Large quantity (e.g. 250 labels) without any confirm parameter or artificial cap
            backend.RejectSubmission = false;
            var largeRes = await dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "spooler_reject.albl",
                printerName = "MockPrinter",
                mode = "FixedContent",
                fixedQuantity = 250
            }), CancellationToken.None);

            Assert.False(largeRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(largeRes))
            {
                Assert.True(doc.RootElement.GetProperty("submitted").GetBoolean());
                Assert.Equal(250, doc.RootElement.GetProperty("totalLabelsSubmitted").GetInt32());
            }
        }

        [Fact]
        public async Task TC_MCP_07_WorkspaceWhitelistBypassRejectionAndErrorSanitization()
        {
            using var ws = new TempWorkspace();
            var logger = new FileDiagnosticLogger(ws.LogDir);

            // 1. Unconfigured workspace root fails closed on file ops
            var unconfigured = new McpLabelToolDispatcher(new WorkspacePathGuard(null), logger: logger);
            var uncfgRes = await unconfigured.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "any.albl"
            }), CancellationToken.None);
            Assert.True(uncfgRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(uncfgRes))
            {
                Assert.Equal("INVALID_ARGUMENT", doc.RootElement.GetProperty("errorCode").GetString());
            }

            // 2. Configured guard blocks traversal, absolute outside, sibling prefix, UNC, junction, hard link
            var guard = new WorkspacePathGuard(ws.Root);
            var dispatcher = new McpLabelToolDispatcher(guard, logger: logger);

            var validCreate = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inside.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Inside")
            }), CancellationToken.None);
            Assert.False(validCreate.IsError);

            // Put a file in sibling prefix directory (e.g. .../ws_sibling/secret.albl)
            var siblingFile = ws.PathInSibling("secret.albl");
            File.Copy(ws.PathInRoot("inside.albl"), siblingFile);

            var blockedPaths = new[]
            {
                @"..\ws_sibling\secret.albl",
                siblingFile,
                Path.Combine(Path.GetTempPath(), "outside.albl"),
                @"\\localhost\c$\outside.albl",
                @"inside.albl:ads"
            };

            foreach (var bad in blockedPaths)
            {
                var res = await dispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = bad
                }), CancellationToken.None);
                Assert.True(res.IsError, $"Expected path to be rejected: {bad}");
                using var doc = McpTestHelpers.ParseToolTextPayload(res);
                var msg = doc.RootElement.GetProperty("message").GetString()!;
                Assert.DoesNotContain(ws.Root, msg, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(ws.SiblingRoot, msg, StringComparison.OrdinalIgnoreCase);
            }

            // Reparse point (directory junction inside root pointing to sibling directory)
            var junctionDir = ws.PathInRoot("link_out");
            var mkJunction = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{junctionDir}\" \"{ws.SiblingRoot}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            mkJunction.WaitForExit(5000);
            Assert.Equal(0, mkJunction.ExitCode);

            var junctionRes = await dispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = @"link_out\secret.albl"
            }), CancellationToken.None);
            Assert.True(junctionRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(junctionRes))
            {
                Assert.Equal("INVALID_ARGUMENT", doc.RootElement.GetProperty("errorCode").GetString());
            }

            // Hard link inside root
            var hardLinkPath = ws.PathInRoot("hardlinked.albl");
            var mkHard = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /H \"{hardLinkPath}\" \"{ws.PathInRoot("inside.albl")}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            mkHard.WaitForExit(5000);
            Assert.Equal(0, mkHard.ExitCode);

            var hardLinkRes = await dispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "hardlinked.albl"
            }), CancellationToken.None);
            Assert.True(hardLinkRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(hardLinkRes))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", doc.RootElement.GetProperty("errorCode").GetString());
            }
            // Remove the hard link so inside.albl returns to NumberOfLinks == 1
            File.Delete(hardLinkPath);

            // 3. Env var LABELCRAFT_MCP_ROOT works end-to-end in child process
            var envCall = """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"inspect_label","arguments":{"templatePath":"inside.albl"}}}""";
            var (exitCode, _, lines, _) = await McpTestHelpers.RunMcpProcessAsync(
                new[] { envCall },
                cliWorkspaceRoot: null,
                envWorkspaceRoot: ws.Root);
            Assert.Equal(0, exitCode);
            Assert.Single(lines);
            using (var envDoc = JsonDocument.Parse(lines[0]))
            {
                Assert.False(envDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            }

            // 4. Internal exception sanitization (no stack trace, no sensitive path leaked)
            var throwingRepo = new ThrowingRepository();
            var throwingDispatcher = new McpLabelToolDispatcher(guard, repository: throwingRepo, logger: logger);
            var errRes = await throwingDispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "inside.albl"
            }), CancellationToken.None);
            Assert.True(errRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(errRes))
            {
                Assert.Equal("INTERNAL_ERROR", doc.RootElement.GetProperty("errorCode").GetString());
                var msg = doc.RootElement.GetProperty("message").GetString()!;
                Assert.DoesNotContain(@"C:\secret", msg, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("InvalidOperationException", msg, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("at LabelCraft", msg, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public async Task TC_MCP_08_LockContentionCorruptedAndHigherVersionFailClosed()
        {
            using var ws = new TempWorkspace();
            var backend = new MockPrintBackend { ValidPrinterName = "MockPrinter", Dpi = 203 };
            var logger = new FileDiagnosticLogger(ws.LogDir);
            var guard = new WorkspacePathGuard(ws.Root);
            var shortTimeoutDispatcher = new McpLabelToolDispatcher(
                guard,
                printBackend: backend,
                logger: logger,
                lockTimeout: TimeSpan.FromMilliseconds(250));

            // 1. Create valid template
            var validPath = ws.PathInRoot("locked.albl");
            var createRes = await shortTimeoutDispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "locked.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Locked")
            }), CancellationToken.None);
            Assert.False(createRes.IsError);
            string lockedFingerprint;
            using (var createDoc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                lockedFingerprint = createDoc.RootElement.GetProperty("designFingerprint").GetString()!;
            }
            var originalHash = McpTestHelpers.ComputeFileSha256(validPath);

            // Hold cross-process lock externally => update_label times out safely without damaging file
            var lockProvider = new CrossProcessTemplateLockProvider();
            using (await lockProvider.AcquireAsync(validPath, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))
            {
                var blockedUpdate = await shortTimeoutDispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = "locked.albl",
                    expectedDesignFingerprint = lockedFingerprint,
                    patch = new { name = "Blocked While Locked" }
                }), CancellationToken.None);
                Assert.True(blockedUpdate.IsError);
                using var doc = McpTestHelpers.ParseToolTextPayload(blockedUpdate);
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", doc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(originalHash, McpTestHelpers.ComputeFileSha256(validPath));

            // 2. Two real MCP child processes concurrently updating the same template with the same expectedDesignFingerprint:
            //    cross-process lock serializes them => exactly 1 succeeds, 1 fails closed with design-state conflict, valid .albl!
            var req1 = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new
                {
                    name = "update_label",
                    arguments = new
                    {
                        templatePath = "locked.albl",
                        expectedDesignFingerprint = lockedFingerprint,
                        patch = new { name = "Proc1" }
                    }
                }
            });
            var req2 = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new
                {
                    name = "update_label",
                    arguments = new
                    {
                        templatePath = "locked.albl",
                        expectedDesignFingerprint = lockedFingerprint,
                        patch = new { name = "Proc2" }
                    }
                }
            });
            var t1 = McpTestHelpers.RunMcpProcessAsync(new[] { req1 }, cliWorkspaceRoot: ws.Root);
            var t2 = McpTestHelpers.RunMcpProcessAsync(new[] { req2 }, cliWorkspaceRoot: ws.Root);
            var results = await Task.WhenAll(t1, t2);
            var successCount = 0;
            var conflictCount = 0;
            foreach (var r in results)
            {
                Assert.Equal(0, r.ExitCode);
                Assert.Single(r.StdoutLines);
                using var d = JsonDocument.Parse(r.StdoutLines[0]);
                var resObj = d.RootElement.GetProperty("result");
                if (!resObj.GetProperty("isError").GetBoolean())
                {
                    successCount++;
                }
                else
                {
                    var textPayload = resObj.GetProperty("content")[0].GetProperty("text").GetString()!;
                    using var errPayload = JsonDocument.Parse(textPayload);
                    Assert.Equal("SERIAL_STATE_WRITE_FAILED", errPayload.RootElement.GetProperty("errorCode").GetString());
                    conflictCount++;
                }
            }
            Assert.Equal(1, successCount);
            Assert.Equal(1, conflictCount);
            var repo = new AlblTemplateRepository();
            var afterConcurrent = await repo.LoadAsync(validPath, TestContext.Current.CancellationToken);
            Assert.True(afterConcurrent.Template.Name == "Proc1" || afterConcurrent.Template.Name == "Proc2");

            // 3. Corrupted .albl => fail-closed across inspect, update, preview, print
            var corruptedPath = ws.PathInRoot("corrupted.albl");
            await File.WriteAllBytesAsync(corruptedPath, new byte[] { 0x01, 0x02, 0x03, 0x04 }, TestContext.Current.CancellationToken);
            var corruptedHash = McpTestHelpers.ComputeFileSha256(corruptedPath);

            await AssertToolFailsClosed(shortTimeoutDispatcher, "inspect_label", new { templatePath = "corrupted.albl" }, "TEMPLATE_CORRUPTED");
            await AssertToolFailsClosed(shortTimeoutDispatcher, "update_label", new { templatePath = "corrupted.albl", expectedDesignFingerprint = "placeholder", patch = new { name = "X" } }, "TEMPLATE_CORRUPTED");
            await AssertToolFailsClosed(shortTimeoutDispatcher, "render_label_preview", new { templatePath = "corrupted.albl" }, "TEMPLATE_CORRUPTED");
            await AssertToolFailsClosed(shortTimeoutDispatcher, "print_label", new { templatePath = "corrupted.albl", printerName = "MockPrinter" }, "TEMPLATE_CORRUPTED");
            Assert.Equal(corruptedHash, McpTestHelpers.ComputeFileSha256(corruptedPath));
            Assert.Equal(0, backend.SubmitCount);

            // 4. Higher schemaVersion (v99) => fail-closed across inspect, update, preview, print
            var futurePath = ws.PathInRoot("future_v99.albl");
            McpTestHelpers.WriteHigherVersionAlbl(futurePath, schemaVersion: 99);
            var futureHash = McpTestHelpers.ComputeFileSha256(futurePath);

            await AssertToolFailsClosed(shortTimeoutDispatcher, "inspect_label", new { templatePath = "future_v99.albl" }, "TEMPLATE_VERSION_UNSUPPORTED");
            await AssertToolFailsClosed(shortTimeoutDispatcher, "update_label", new { templatePath = "future_v99.albl", expectedDesignFingerprint = "placeholder", patch = new { name = "X" } }, "TEMPLATE_VERSION_UNSUPPORTED");
            await AssertToolFailsClosed(shortTimeoutDispatcher, "render_label_preview", new { templatePath = "future_v99.albl" }, "TEMPLATE_VERSION_UNSUPPORTED");
            await AssertToolFailsClosed(shortTimeoutDispatcher, "print_label", new { templatePath = "future_v99.albl", printerName = "MockPrinter" }, "TEMPLATE_VERSION_UNSUPPORTED");
            Assert.Equal(futureHash, McpTestHelpers.ComputeFileSha256(futurePath));
            Assert.Equal(0, backend.SubmitCount);
        }

        [Fact]
        public async Task TC_MCP_05_StrictSchemaRejectsUnknownPropertiesAcrossToolsAndPrintLabel()
        {
            using var ws = new TempWorkspace();
            var backend = new MockPrintBackend { ValidPrinterName = "MockPrinter", Dpi = 203 };
            var dispatcher = new McpLabelToolDispatcher(
                new WorkspacePathGuard(ws.Root),
                printBackend: backend,
                logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();
            var tplPath = ws.PathInRoot("strict_schema.albl");

            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "strict_schema.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Strict Schema")
            }), CancellationToken.None);
            Assert.False(createRes.IsError);
            string fp;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                fp = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }
            var hashBefore = McpTestHelpers.ComputeFileSha256(tplPath);

            // 1. print_label with typoed quantity parameter ("quantty") => rejected, 0 submissions, serial progress untouched
            var typoPrintRes = await dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "strict_schema.albl",
                printerName = "MockPrinter",
                mode = "SerialIncrement",
                quantty = 5
            }), CancellationToken.None);
            Assert.True(typoPrintRes.IsError);
            Assert.Equal(0, backend.SubmitCount);
            using (var doc = McpTestHelpers.ParseToolTextPayload(typoPrintRes))
            {
                Assert.Equal("INVALID_ARGUMENT", doc.RootElement.GetProperty("errorCode").GetString());
                var msg = doc.RootElement.GetProperty("message").GetString()!;
                Assert.DoesNotContain(ws.Root, msg, StringComparison.OrdinalIgnoreCase);
            }
            var afterTypo = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
            Assert.False(afterTypo.RuntimeState.SerialProgressMap.ContainsKey("f_sn"));

            // 2. get_label_schema & list_printers reject unknown top-level properties
            await AssertToolFailsClosed(dispatcher, "get_label_schema", new { unexpected = true }, "INVALID_ARGUMENT");
            await AssertToolFailsClosed(dispatcher, "list_printers", new { filter = "all" }, "INVALID_ARGUMENT");

            // 3. create_label rejects unknown nested properties in page / fields / elements
            var badCreatePath = ws.PathInRoot("bad_nested.albl");
            await AssertToolFailsClosed(dispatcher, "create_label", new
            {
                templatePath = "bad_nested.albl",
                template = new
                {
                    name = "Bad Nested",
                    page = new { labelWidthMm = 80.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0, extraPageProp = 1 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = Array.Empty<object>()
                }
            }, "INVALID_ARGUMENT");
            Assert.False(File.Exists(badCreatePath));

            // 4. update_label rejects unknown properties in patch, patch.page, and patch.patchElements
            await AssertToolFailsClosed(dispatcher, "update_label", new
            {
                templatePath = "strict_schema.albl",
                expectedDesignFingerprint = fp,
                patch = new { name = "Ok", unknownPatchKey = 123 }
            }, "INVALID_ARGUMENT");
            await AssertToolFailsClosed(dispatcher, "update_label", new
            {
                templatePath = "strict_schema.albl",
                expectedDesignFingerprint = fp,
                patch = new { page = new { labelWidthMm = 80.0, badPageProp = 2 } }
            }, "INVALID_ARGUMENT");
            await AssertToolFailsClosed(dispatcher, "update_label", new
            {
                templatePath = "strict_schema.albl",
                expectedDesignFingerprint = fp,
                patch = new { patchElements = new object[] { new { id = "el_text_1", fontSzePt = 14.0 } } }
            }, "INVALID_ARGUMENT");
            Assert.Equal(hashBefore, McpTestHelpers.ComputeFileSha256(tplPath));
        }

        [Fact]
        public async Task TC_MCP_07_ToctouHardLinkAndJunctionSwapDuringLockWaitFailClosed()
        {
            using var ws = new TempWorkspace();
            var backend = new MockPrintBackend { ValidPrinterName = "MockPrinter", Dpi = 203 };
            var logger = new FileDiagnosticLogger(ws.LogDir);
            var guard = new WorkspacePathGuard(ws.Root);
            var dispatcher = new McpLabelToolDispatcher(
                guard,
                printBackend: backend,
                logger: logger,
                lockTimeout: TimeSpan.FromSeconds(10));
            var lockProvider = new CrossProcessTemplateLockProvider();

            // Scenario A: Target file becomes hard-linked WHILE update_label & print_label are waiting for the cross-process lock
            var hardTargetPath = ws.PathInRoot("toctou_hard.albl");
            var createA = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "toctou_hard.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("TOCTOU Hard")
            }), CancellationToken.None);
            Assert.False(createA.IsError);
            string fpA;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createA))
            {
                fpA = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }
            var hashBeforeA = McpTestHelpers.ComputeFileSha256(hardTargetPath);

            var hardAlias = ws.PathInRoot("toctou_hard_alias.albl");
            Task<Protocol.McpToolCallResult> waitingUpdateA;
            Task<Protocol.McpToolCallResult> waitingPrintA;
            using (await lockProvider.AcquireAsync(hardTargetPath, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))
            {
                waitingUpdateA = dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = "toctou_hard.albl",
                    expectedDesignFingerprint = fpA,
                    patch = new { name = "Should Fail After HardLink" }
                }), TestContext.Current.CancellationToken);

                waitingPrintA = dispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = "toctou_hard.albl",
                    printerName = "MockPrinter",
                    mode = "SerialIncrement",
                    serialCount = 2
                }), TestContext.Current.CancellationToken);

                await Task.Delay(120, TestContext.Current.CancellationToken);
                Assert.False(waitingUpdateA.IsCompleted);
                Assert.False(waitingPrintA.IsCompleted);

                // Introduce hard link while both callers are blocked on the lock
                var mkHard = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /H \"{hardAlias}\" \"{hardTargetPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                })!;
                mkHard.WaitForExit(5000);
                Assert.Equal(0, mkHard.ExitCode);
            }

            var resUpdateA = await waitingUpdateA;
            var resPrintA = await waitingPrintA;
            Assert.True(resUpdateA.IsError);
            Assert.True(resPrintA.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(resUpdateA))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", doc.RootElement.GetProperty("errorCode").GetString());
            }
            using (var doc = McpTestHelpers.ParseToolTextPayload(resPrintA))
            {
                Assert.Equal("SERIAL_STATE_WRITE_FAILED", doc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(0, backend.SubmitCount);
            File.Delete(hardAlias);
            Assert.Equal(hashBeforeA, McpTestHelpers.ComputeFileSha256(hardTargetPath));

            // Scenario B: Parent directory is swapped to a junction pointing outside workspace WHILE callers wait on lock
            var gateLockProvider = new GateLockProvider();
            var gatedDispatcher = new McpLabelToolDispatcher(
                guard,
                lockProvider: gateLockProvider,
                printBackend: backend,
                logger: logger,
                lockTimeout: TimeSpan.FromSeconds(10));

            var subDir = ws.PathInRoot("sub_toctou");
            Directory.CreateDirectory(subDir);
            var relSubPath = @"sub_toctou\target.albl";
            var subTargetPath = ws.PathInRoot(relSubPath);
            var createB = await gatedDispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = relSubPath,
                template = McpTestHelpers.CreateSampleTemplateDto("TOCTOU Junction")
            }), CancellationToken.None);
            Assert.False(createB.IsError);
            string fpB;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createB))
            {
                fpB = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            var siblingTarget = ws.PathInSibling("target.albl");
            File.Copy(subTargetPath, siblingTarget, overwrite: true);
            var siblingHashBefore = McpTestHelpers.ComputeFileSha256(siblingTarget);

            Task<Protocol.McpToolCallResult> waitingInspectB;
            Task<Protocol.McpToolCallResult> waitingUpdateB;
            Task<Protocol.McpToolCallResult> waitingPrintB;
            using (await gateLockProvider.AcquireAsync(subTargetPath, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))
            {
                waitingInspectB = gatedDispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = relSubPath
                }), TestContext.Current.CancellationToken);

                waitingUpdateB = gatedDispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = relSubPath,
                    expectedDesignFingerprint = fpB,
                    patch = new { name = "Should Not Touch Sibling" }
                }), TestContext.Current.CancellationToken);

                waitingPrintB = gatedDispatcher.CallToolAsync("print_label", McpTestHelpers.ToJsonElement(new
                {
                    templatePath = relSubPath,
                    printerName = "MockPrinter",
                    mode = "FixedContent",
                    fixedQuantity = 1
                }), TestContext.Current.CancellationToken);

                await Task.Delay(120, TestContext.Current.CancellationToken);
                Assert.False(waitingInspectB.IsCompleted);
                Assert.False(waitingUpdateB.IsCompleted);
                Assert.False(waitingPrintB.IsCompleted);

                // Replace sub_toctou with a directory junction to ws.SiblingRoot while lock is held
                Directory.Delete(subDir, recursive: true);
                var mkJunction = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /J \"{subDir}\" \"{ws.SiblingRoot}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                })!;
                mkJunction.WaitForExit(5000);
                Assert.Equal(0, mkJunction.ExitCode);
            }

            var resInspectB = await waitingInspectB;
            var resUpdateB = await waitingUpdateB;
            var resPrintB = await waitingPrintB;
            Assert.True(resInspectB.IsError);
            Assert.True(resUpdateB.IsError);
            Assert.True(resPrintB.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(resInspectB))
            {
                Assert.Equal("INVALID_ARGUMENT", doc.RootElement.GetProperty("errorCode").GetString());
            }
            using (var doc = McpTestHelpers.ParseToolTextPayload(resUpdateB))
            {
                Assert.Equal("INVALID_ARGUMENT", doc.RootElement.GetProperty("errorCode").GetString());
            }
            using (var doc = McpTestHelpers.ParseToolTextPayload(resPrintB))
            {
                Assert.Equal("INVALID_ARGUMENT", doc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(0, backend.SubmitCount);
            Assert.Equal(siblingHashBefore, McpTestHelpers.ComputeFileSha256(siblingTarget));
        }

        private static async Task AssertToolFailsClosed(
            McpLabelToolDispatcher dispatcher,
            string toolName,
            object args,
            string expectedErrorCode)
        {
            var res = await dispatcher.CallToolAsync(toolName, McpTestHelpers.ToJsonElement(args), CancellationToken.None);
            Assert.True(res.IsError);
            using var doc = McpTestHelpers.ParseToolTextPayload(res);
            Assert.Equal(expectedErrorCode, doc.RootElement.GetProperty("errorCode").GetString());
        }

        private sealed class GateLockProvider : ITemplateLockProvider
        {
            private readonly SemaphoreSlim _sem = new SemaphoreSlim(1, 1);

            public async Task<IDisposable> AcquireAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default)
            {
                if (!await _sem.WaitAsync(timeout, ct).ConfigureAwait(false))
                {
                    throw new TimeoutException("Gate lock timed out.");
                }
                return new Releaser(_sem);
            }

            private sealed class Releaser : IDisposable
            {
                private SemaphoreSlim? _sem;
                public Releaser(SemaphoreSlim sem) => _sem = sem;
                public void Dispose() => Interlocked.Exchange(ref _sem, null)?.Release();
            }
        }

        private sealed class ThrowingRepository : ILabelTemplateRepository
        {
            public Task<LoadedTemplate> LoadAsync(string filePath, CancellationToken ct = default)
                => throw new InvalidOperationException(@"Simulated internal failure at C:\secret\internal\db.sqlite");

            public Task SaveTemplateAsync(string filePath, LoadedTemplate loaded, byte[]? previewPng = null, CancellationToken ct = default)
                => throw new NotImplementedException();

            public Task SaveRuntimeStateAtomicAsync(string filePath, TemplateRuntimeState state, CancellationToken ct = default)
                => throw new NotImplementedException();
        }
    }
}
