using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpHttpServerTests
    {
        private static int AllocateFreeLoopbackPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static async Task<HttpResponseMessage> PostJsonAsync(
            HttpClient client,
            string url,
            string json,
            CancellationToken ct,
            string? origin = null,
            string contentType = "application/json")
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Content = new StringContent(json, Encoding.UTF8, contentType);
            if (origin != null)
            {
                req.Headers.Add("Origin", origin);
            }
            return await client.SendAsync(req, ct);
        }

        [Fact]
        public async Task TC_MCP_09_LoopbackHttpHandshakeAllSevenToolsImagesPrintingAndSecurity()
        {
            var ct = TestContext.Current.CancellationToken;
            using var ws = new TempWorkspace();
            var port = AllocateFreeLoopbackPort();
            var logger = new FileDiagnosticLogger(ws.LogDir);
            var backend = new MockPrintBackend();
            var printerEnum = new MockPrinterEnumerator(new PrinterSummary
            {
                Name = backend.ValidPrinterName,
                IsAvailable = true,
                IsOnline = true,
                DpiX = 203,
                DpiY = 203
            });
            var guard = new WorkspacePathGuard(ws.Root);
            var dispatcher = new McpLabelToolDispatcher(
                pathGuard: guard,
                printBackend: backend,
                printerEnumerator: printerEnum,
                logger: logger);

            using var server = new McpHttpServer(dispatcher, port, logger);
            Assert.Equal($"http://127.0.0.1:{port}/mcp/", server.ListenerPrefix);
            Assert.Equal($"http://127.0.0.1:{port}/mcp", server.EndpointUrl);
            server.Start();
            Assert.True(server.IsRunning);

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            // 1. initialize (200 OK, application/json)
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"http-test","version":"1.0"}}}""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                Assert.Equal("application/json", resp.Content.Headers.ContentType?.MediaType);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                Assert.Equal("2025-03-26", doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            }

            // 2. notifications/initialized (202 Accepted, empty body)
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""", ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                Assert.Equal(string.Empty, await resp.Content.ReadAsStringAsync(ct));
            }

            // 3. ping + batch request & notification-only batch
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """[{"jsonrpc":"2.0","id":"b1","method":"ping"},{"jsonrpc":"2.0","method":"notifications/initialized"}]""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
                Assert.Equal(1, doc.RootElement.GetArrayLength());
                Assert.Equal("b1", doc.RootElement[0].GetProperty("id").GetString());
            }
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """[{"jsonrpc":"2.0","method":"notifications/initialized"}]""", ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
            }

            // 4. tools/list -> exact 9 tools
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var names = doc.RootElement.GetProperty("result").GetProperty("tools")
                    .EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(10, names.Count);
                Assert.Contains("export_albl_to_bartender", names);
                Assert.Contains("analyze_bartender_template", names);
                Assert.Contains("convert_bartender_template", names);
            }

            // 5. All 7 tools over HTTP
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_label_schema","arguments":{}}}""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            }

            var templatePath = ws.PathInRoot("http_demo.albl");
            var createArgs = new
            {
                templatePath = "http_demo.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("HttpDemo", includeSerial: true)
            };
            var createRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "tools/call",
                @params = new { name = "create_label", arguments = createArgs }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, createRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var result = doc.RootElement.GetProperty("result");
                Assert.False(result.GetProperty("isError").GetBoolean());
                var imgBlock = result.GetProperty("content").EnumerateArray().First(c => c.GetProperty("type").GetString() == "image");
                Assert.Equal("image/png", imgBlock.GetProperty("mimeType").GetString());
                var pngBytes = Convert.FromBase64String(imgBlock.GetProperty("data").GetString()!);
                using var bmp = SKBitmap.Decode(pngBytes);
                Assert.NotNull(bmp);
                Assert.True(bmp!.Width > 0 && bmp.Height > 0);
            }

            // inspect_label -> get designFingerprint
            string fingerprint;
            var inspectRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 5,
                method = "tools/call",
                @params = new { name = "inspect_label", arguments = new { templatePath = "http_demo.albl" } }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, inspectRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var textPayload = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                using var inner = JsonDocument.Parse(textPayload);
                fingerprint = inner.RootElement.GetProperty("designFingerprint").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(fingerprint));
            }

            // update_label -> incremental patch returns PNG
            var updateRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 6,
                method = "tools/call",
                @params = new
                {
                    name = "update_label",
                    arguments = new
                    {
                        templatePath = "http_demo.albl",
                        expectedDesignFingerprint = fingerprint,
                        patch = new { name = "HttpDemoUpdated" }
                    }
                }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, updateRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var result = doc.RootElement.GetProperty("result");
                Assert.False(result.GetProperty("isError").GetBoolean());
                var imgBlock = result.GetProperty("content").EnumerateArray().First(c => c.GetProperty("type").GetString() == "image");
                using var bmp = SKBitmap.Decode(Convert.FromBase64String(imgBlock.GetProperty("data").GetString()!));
                Assert.NotNull(bmp);
            }

            // render_label_preview -> read-only, file SHA-256 unchanged
            var shaBeforePreview = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(templatePath)));
            var previewRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 7,
                method = "tools/call",
                @params = new { name = "render_label_preview", arguments = new { templatePath = "http_demo.albl", dpi = 203, use1bpp = true } }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, previewRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var result = doc.RootElement.GetProperty("result");
                Assert.False(result.GetProperty("isError").GetBoolean());
                var imgBlock = result.GetProperty("content").EnumerateArray().First(c => c.GetProperty("type").GetString() == "image");
                using var bmp = SKBitmap.Decode(Convert.FromBase64String(imgBlock.GetProperty("data").GetString()!));
                Assert.NotNull(bmp);
            }
            var shaAfterPreview = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(templatePath)));
            Assert.Equal(shaBeforePreview, shaAfterPreview);

            // list_printers
            using (var resp = await PostJsonAsync(http, server.EndpointUrl,
                """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"list_printers","arguments":{}}}""", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                var body = await resp.Content.ReadAsStringAsync(ct);
                Assert.Contains(backend.ValidPrinterName, body, StringComparison.Ordinal);
            }

            // print_label -> serial progress persisted before submit, spooler reject does NOT rollback
            var printRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 9,
                method = "tools/call",
                @params = new
                {
                    name = "print_label",
                    arguments = new
                    {
                        templatePath = "http_demo.albl",
                        printerName = backend.ValidPrinterName,
                        mode = "SerialIncrement",
                        serialCount = 2,
                        copiesPerSerial = 1
                    }
                }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, printRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
                Assert.Equal(1, backend.SubmitCount);
            }

            backend.RejectSubmission = true;
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, printRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                var body = await resp.Content.ReadAsStringAsync(ct);
                Assert.Contains("SPOOLER_SUBMIT_FAILED", body, StringComparison.Ordinal);
            }
            var repo = new AlblTemplateRepository();
            var loadedAfterReject = await repo.LoadAsync(templatePath, ct);
            Assert.Equal(4, loadedAfterReject.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

            // 6. Concurrent HTTP requests
            var concurrentTasks = Enumerable.Range(0, 6).Select(i =>
                PostJsonAsync(http, server.EndpointUrl,
                    $$"""{"jsonrpc":"2.0","id":"conc-{{i}}","method":"ping"}""", ct)).ToArray();
            var concurrentResponses = await Task.WhenAll(concurrentTasks);
            foreach (var r in concurrentResponses)
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                r.Dispose();
            }

            // 7. HTTP security & protocol guards
            using (var resp = await PostJsonAsync(http, $"http://127.0.0.1:{port}/mcp/extra", """{"jsonrpc":"2.0","id":10,"method":"ping"}""", ct))
            {
                Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            }
            using (var resp = await http.GetAsync(server.EndpointUrl, ct))
            {
                Assert.Equal(HttpStatusCode.MethodNotAllowed, resp.StatusCode);
                Assert.Contains("POST", resp.Content.Headers.Allow);
            }
            using (var resp = await http.DeleteAsync(server.EndpointUrl, ct))
            {
                Assert.Equal(HttpStatusCode.MethodNotAllowed, resp.StatusCode);
                Assert.Contains("POST", resp.Content.Headers.Allow);
            }
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, """{"jsonrpc":"2.0","id":11,"method":"ping"}""", ct, contentType: "text/plain"))
            {
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, resp.StatusCode);
            }
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, """{"jsonrpc":"2.0","id":12,"method":"ping"}""", ct, origin: "https://evil.example.com"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, """{"jsonrpc":"2.0","id":13,"method":"ping"}""", ct, origin: "http://127.0.0.1:3000"))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            }

            Assert.True(McpHttpServer.IsAllowedLoopbackHost($"127.0.0.1:{port}", port));
            Assert.True(McpHttpServer.IsAllowedLoopbackHost($"localhost:{port}", port));
            Assert.False(McpHttpServer.IsAllowedLoopbackHost($"evil.example.com:{port}", port));
            Assert.False(McpHttpServer.IsAllowedLoopbackHost($"127.0.0.1:{port + 1}", port));

            // 413 Payload Too Large on small-cap server
            var smallPort = AllocateFreeLoopbackPort();
            using (var smallServer = new McpHttpServer(dispatcher, smallPort, logger, maxRequestBodyBytes: 64))
            {
                smallServer.Start();
                var oversized = new string('a', 200);
                using var resp = await PostJsonAsync(http, smallServer.EndpointUrl, $$"""{"jsonrpc":"2.0","id":14,"method":"ping","pad":"{{oversized}}"}""", ct);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
            }

            // Malformed JSON -> JSON-RPC -32700
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, "{malformed json", ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                Assert.Equal(JsonRpcErrorCodes.ParseError, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }

            // Path traversal, corrupted & higher-version .albl fail-closed with sanitized error
            var escapeRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 15,
                method = "tools/call",
                @params = new { name = "inspect_label", arguments = new { templatePath = @"..\outside.albl" } }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, escapeRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                var text = await resp.Content.ReadAsStringAsync(ct);
                Assert.Contains("INVALID_ARGUMENT", text, StringComparison.Ordinal);
                Assert.DoesNotContain(ws.Root, text, StringComparison.OrdinalIgnoreCase);
            }

            File.WriteAllText(ws.PathInRoot("corrupt.albl"), "not-a-zip");
            var corruptRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 16,
                method = "tools/call",
                @params = new { name = "inspect_label", arguments = new { templatePath = "corrupt.albl" } }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, corruptRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                var text = await resp.Content.ReadAsStringAsync(ct);
                Assert.Contains("TEMPLATE_CORRUPTED", text, StringComparison.Ordinal);
                Assert.DoesNotContain(ws.Root, text, StringComparison.OrdinalIgnoreCase);
            }

            McpTestHelpers.WriteHigherVersionAlbl(ws.PathInRoot("v99.albl"));
            var v99Rpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 17,
                method = "tools/call",
                @params = new { name = "inspect_label", arguments = new { templatePath = "v99.albl" } }
            });
            using (var resp = await PostJsonAsync(http, server.EndpointUrl, v99Rpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                var text = await resp.Content.ReadAsStringAsync(ct);
                Assert.Contains("TEMPLATE_VERSION_UNSUPPORTED", text, StringComparison.Ordinal);
                Assert.DoesNotContain(ws.Root, text, StringComparison.OrdinalIgnoreCase);
            }

            // 8. Stop releases TCP port immediately
            server.Stop();
            Assert.False(server.IsRunning);
            using var verifyPortFree = new TcpListener(IPAddress.Loopback, port);
            verifyPortFree.Start();
            verifyPortFree.Stop();
        }

        [Fact]
        public async Task TC_MCP_12_StdioZeroRegressionAndHttpStdioDualEntryConcurrency()
        {
            var ct = TestContext.Current.CancellationToken;
            using var ws = new TempWorkspace();
            var port = AllocateFreeLoopbackPort();
            var logger = new FileDiagnosticLogger(ws.LogDir);
            var backend = new MockPrintBackend();
            var guard = new WorkspacePathGuard(ws.Root);
            var dispatcher = new McpLabelToolDispatcher(pathGuard: guard, printBackend: backend, logger: logger);

            // 1. Real LabelCraft.Mcp.exe stdio subprocess creates template and verifies pure stdout
            var createReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new
                {
                    name = "create_label",
                    arguments = new
                    {
                        templatePath = "shared.albl",
                        template = McpTestHelpers.CreateSampleTemplateDto("SharedTpl", includeSerial: true)
                    }
                }
            });
            var inspectReq = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"inspect_label","arguments":{"templatePath":"shared.albl"}}}""";

            var (exitCode, rawBytes, lines, _) = await McpTestHelpers.RunMcpProcessAsync(
                new[]
                {
                    """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""",
                    """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                    createReq,
                    inspectReq
                },
                cliWorkspaceRoot: ws.Root);

            Assert.Equal(0, exitCode);
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
            Assert.Equal(3, lines.Length);

            string initialFp;
            using (var doc = JsonDocument.Parse(lines[2]))
            {
                var txt = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                using var inner = JsonDocument.Parse(txt);
                initialFp = inner.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            // 2. Dual entry concurrency: in-process HTTP server + external stdio LabelCraft.Mcp.exe process targeting same template
            using var httpServer = new McpHttpServer(dispatcher, port, logger);
            httpServer.Start();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            // First, HTTP prints 3 serials (advancing LastUsedNumber to 3)
            var printRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 10,
                method = "tools/call",
                @params = new
                {
                    name = "print_label",
                    arguments = new
                    {
                        templatePath = "shared.albl",
                        printerName = backend.ValidPrinterName,
                        mode = "SerialIncrement",
                        serialCount = 3,
                        copiesPerSerial = 1
                    }
                }
            });
            using (var printResp = await PostJsonAsync(http, httpServer.EndpointUrl, printRpc, ct))
            {
                Assert.Equal(HttpStatusCode.OK, printResp.StatusCode);
                using var doc = JsonDocument.Parse(await printResp.Content.ReadAsStringAsync(ct));
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            }

            // Now race HTTP update_label and stdio LabelCraft.Mcp.exe update_label with the SAME initial design fingerprint
            var httpUpdateRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 11,
                method = "tools/call",
                @params = new
                {
                    name = "update_label",
                    arguments = new
                    {
                        templatePath = "shared.albl",
                        expectedDesignFingerprint = initialFp,
                        patch = new { name = "UpdatedByHttp" }
                    }
                }
            });
            var stdioUpdateRpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 12,
                method = "tools/call",
                @params = new
                {
                    name = "update_label",
                    arguments = new
                    {
                        templatePath = "shared.albl",
                        expectedDesignFingerprint = initialFp,
                        patch = new { name = "UpdatedByStdio" }
                    }
                }
            });

            var httpTask = PostJsonAsync(http, httpServer.EndpointUrl, httpUpdateRpc, ct);
            var stdioTask = McpTestHelpers.RunMcpProcessAsync(new[] { stdioUpdateRpc }, cliWorkspaceRoot: ws.Root);

            await Task.WhenAll(httpTask, stdioTask);

            bool httpOk;
            using (var httpResp = await httpTask)
            {
                Assert.Equal(HttpStatusCode.OK, httpResp.StatusCode);
                using var doc = JsonDocument.Parse(await httpResp.Content.ReadAsStringAsync(ct));
                httpOk = !doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean();
            }

            var (stdioExit, _, stdioLines, _) = await stdioTask;
            Assert.Equal(0, stdioExit);
            Assert.Single(stdioLines);
            bool stdioOk;
            using (var doc = JsonDocument.Parse(stdioLines[0]))
            {
                stdioOk = !doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean();
            }

            Assert.True(httpOk ^ stdioOk, $"Expected exactly one writer to win the design fingerprint race (httpOk={httpOk}, stdioOk={stdioOk}).");

            var repo = new AlblTemplateRepository();
            var finalLoaded = await repo.LoadAsync(ws.PathInRoot("shared.albl"), ct);
            Assert.Equal(3, finalLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            Assert.Equal(httpOk ? "UpdatedByHttp" : "UpdatedByStdio", finalLoaded.Template.Name);
            Assert.False(File.Exists(ws.PathInRoot("shared.albl") + ".lock"), "Template workspace must not contain sidecar .lock file after cross-process concurrency.");
        }
    }
}
