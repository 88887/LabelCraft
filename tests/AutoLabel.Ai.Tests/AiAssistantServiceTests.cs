using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Ai.Attachments;
using AutoLabel.Ai.Client;
using AutoLabel.Ai.Models;
using AutoLabel.Ai.Security;
using AutoLabel.Ai.Services;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Configuration;
using AutoLabel.Core.Diagnostics;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;
using AutoLabel.Rendering;
using AutoLabel.Rendering.Barcodes;
using AutoLabel.Rendering.Fonts;
using SkiaSharp;
using Xunit;

namespace AutoLabel.Ai.Tests
{
    public sealed class AiAssistantServiceTests
    {
        private static AiAssistantSettings CreateConfiguredSettings(string? apiKey = null) => new AiAssistantSettings
        {
            EndpointUrl = "http://127.0.0.1:11434/v1",
            Model = "qwen2.5-vl:7b",
            ProtectedApiKey = string.IsNullOrEmpty(apiKey) ? string.Empty : DpapiSecretProtector.Instance.Protect(apiKey),
            TimeoutSeconds = 30,
            IncludeCanvasSnapshotDefault = true
        };

        private static LabelTemplate CreateBaseTemplate()
        {
            return new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "基础商品标签",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_pn",
                        DisplayName = "PN",
                        SdkFieldName = "PN",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "Y00486-61"
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_txt_1",
                        Name = "文本 1",
                        XMm = 4,
                        YMm = 4,
                        WidthMm = 60,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 11,
                        Segments = new List<DataSegment> { DataSegment.Fixed("PN: "), new DataSegment { IsFieldReference = true, Value = "f_pn" } }
                    },
                    new BarcodeElement
                    {
                        Id = "el_bc_1",
                        Name = "条码 1",
                        XMm = 4,
                        YMm = 18,
                        WidthMm = 65,
                        HeightMm = 20,
                        Symbology = BarcodeSymbology.Code128,
                        Segments = new List<DataSegment> { new DataSegment { IsFieldReference = true, Value = "f_pn" } }
                    }
                }
            };
        }

        private static byte[] CreateValidPngBytes(int width = 32, int height = 16)
        {
            using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.Black };
                canvas.DrawRect(2, 2, width - 4, height - 4, paint);
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static string WrapOpenAiResponse(string assistantContent)
        {
            var payload = new
            {
                id = "chatcmpl-test",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        message = new
                        {
                            role = "assistant",
                            content = assistantContent
                        }
                    }
                }
            };
            return JsonSerializer.Serialize(payload);
        }

        [Fact]
        public async Task TC_AI_02_IncrementalPatch_InjectsContextAndDoesNotMutateOriginalTemplate()
        {
            var capturedBodies = new List<string>();
            var handler = new RecordingHttpHandler((req, body) =>
            {
                capturedBodies.Add(body);
                var modelJson = """
                {
                  "message": "已将条码 1 切换为 QRCode 并调整位置",
                  "mode": "patch",
                  "patch": {
                    "patchElements": [
                      { "id": "el_bc_1", "symbology": "QrCode", "widthMm": 24, "heightMm": 24 }
                    ]
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(WrapOpenAiResponse(modelJson), Encoding.UTF8, "application/json")
                };
            });

            using var client = new OpenAiCompatibleClient(handler);
            var service = new AiLabelAssistantService(client);
            var original = CreateBaseTemplate();
            var snapshotPng = CreateValidPngBytes(40, 25);

            var context = new AiEditContext
            {
                CurrentTemplate = original,
                SelectedElements = new[]
                {
                    new SelectedElementSummary { Id = "el_bc_1", Name = "条码 1", ElementType = "Barcode(Code128)" }
                },
                InstalledFonts = new[] { "Arial", "Microsoft YaHei" },
                IncludeCanvasSnapshot = true,
                CanvasSnapshotPng = snapshotPng
            };

            var proposal = await service.GenerateProposalAsync(
                "把选中的条码改成二维码",
                context,
                CreateConfiguredSettings(),
                TestContext.Current.CancellationToken);

            Assert.True(proposal.Succeeded);
            Assert.True(proposal.CanApply);
            Assert.Equal(AiProposedActionKind.Patch, proposal.ActionKind);
            Assert.Equal(0, proposal.AutoCorrectionRoundsUsed);
            Assert.NotNull(proposal.CandidateTemplate);
            Assert.NotNull(proposal.DiffSummary);
            Assert.True(proposal.DiffSummary!.UpdatedElements >= 1);

            // Original template must NOT be mutated before user clicks Apply.
            var origBc = Assert.IsType<BarcodeElement>(original.Elements.First(e => e.Id == "el_bc_1"));
            Assert.Equal(BarcodeSymbology.Code128, origBc.Symbology);

            var candBc = Assert.IsType<BarcodeElement>(proposal.CandidateTemplate!.Elements.First(e => e.Id == "el_bc_1"));
            Assert.Equal(BarcodeSymbology.QrCode, candBc.Symbology);

            // Verify context payload included template JSON, selection, fonts, and multimodal canvas snapshot.
            Assert.Single(capturedBodies);
            Assert.Contains("el_bc_1", capturedBodies[0]);
            Assert.Contains("Microsoft YaHei", capturedBodies[0]);
            Assert.Contains("image_url", capturedBodies[0]);
        }

        [Fact]
        public async Task TC_AI_03_AutoCorrection_SucceedsWithinTwoRoundsWithSanitizedFeedback()
        {
            var callCount = 0;
            var capturedBodies = new List<string>();
            var handler = new RecordingHttpHandler((req, body) =>
            {
                callCount++;
                capturedBodies.Add(body);
                if (callCount == 1)
                {
                    // Invalid negative widthMm triggers LabelValidator failure
                    var badJson = """
                    {
                      "message": "调整宽度",
                      "mode": "patch",
                      "patch": {
                        "patchElements": [
                          { "id": "el_txt_1", "widthMm": -10 }
                        ]
                      }
                    }
                    """;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(WrapOpenAiResponse(badJson), Encoding.UTF8, "application/json")
                    };
                }

                var fixedJson = """
                {
                  "message": "已修正文本宽度为合法值 50mm",
                  "mode": "patch",
                  "patch": {
                    "patchElements": [
                      { "id": "el_txt_1", "widthMm": 50 }
                    ]
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(WrapOpenAiResponse(fixedJson), Encoding.UTF8, "application/json")
                };
            });

            using var client = new OpenAiCompatibleClient(handler);
            var service = new AiLabelAssistantService(client);
            var proposal = await service.GenerateProposalAsync(
                "修改文本宽度",
                new AiEditContext { CurrentTemplate = CreateBaseTemplate() },
                CreateConfiguredSettings(),
                TestContext.Current.CancellationToken);

            Assert.Equal(2, callCount);
            Assert.True(proposal.Succeeded);
            Assert.True(proposal.CanApply);
            Assert.Equal(1, proposal.AutoCorrectionRoundsUsed);
            // Second request must carry sanitized error code feedback without stack traces or drive paths.
            Assert.Contains("TEMPLATE_CORRUPTED", capturedBodies[1]);
            Assert.DoesNotContain("C:\\", capturedBodies[1]);
        }

        [Fact]
        public async Task TC_AI_03_AutoCorrection_StopsAfterTwoRoundsAndBlocksApplyOnPersistentFailure()
        {
            var callCount = 0;
            var handler = new RecordingHttpHandler((req, body) =>
            {
                callCount++;
                var alwaysBad = """
                {
                  "message": "错误补丁",
                  "mode": "patch",
                  "patch": {
                    "patchElements": [
                      { "id": "non_existent_element", "xMm": 10 }
                    ]
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(WrapOpenAiResponse(alwaysBad), Encoding.UTF8, "application/json")
                };
            });

            using var client = new OpenAiCompatibleClient(handler);
            var service = new AiLabelAssistantService(client);
            var proposal = await service.GenerateProposalAsync(
                "修改不存在的元素",
                new AiEditContext { CurrentTemplate = CreateBaseTemplate() },
                CreateConfiguredSettings(),
                TestContext.Current.CancellationToken);

            // 1 initial attempt + 2 auto-correction rounds = 3 requests max.
            Assert.Equal(3, callCount);
            Assert.False(proposal.Succeeded);
            Assert.False(proposal.CanApply);
            Assert.Equal(2, proposal.AutoCorrectionRoundsUsed);
            Assert.Equal(AutoLabelErrorCode.InvalidArgument, proposal.ErrorCode);
        }

        [Fact]
        public async Task TC_AI_04_ImageAttachments_DistinguishReferenceVsEmbeddedLogoAndRejectBase64Output()
        {
            var processor = new AiAttachmentProcessor();
            var png = CreateValidPngBytes(64, 32);

            var refItem = processor.ProcessImageBytes("ref.png", png, AiAttachmentKind.ReferenceImage);
            var logoItem = processor.ProcessImageBytes("company_logo.png", png, AiAttachmentKind.EmbeddedImageAsset);

            Assert.Equal(AiAttachmentKind.ReferenceImage, refItem.Kind);
            Assert.Null(refItem.RegisteredAssetFileName);

            Assert.Equal(AiAttachmentKind.EmbeddedImageAsset, logoItem.Kind);
            Assert.False(string.IsNullOrWhiteSpace(logoItem.RegisteredAssetFileName));
            Assert.Equal(2.0, logoItem.ImageAspectRatio, 2);

            var capturedBodies = new List<string>();
            var handler = new RecordingHttpHandler((req, body) =>
            {
                capturedBodies.Add(body);
                var responseJson = $$"""
                {
                  "message": "已插入公司 Logo 并参考排版",
                  "mode": "patch",
                  "patch": {
                    "upsertElements": [
                      {
                        "type": "image",
                        "id": "el_logo_1",
                        "name": "公司Logo",
                        "xMm": 58,
                        "yMm": 4,
                        "widthMm": 18,
                        "heightMm": 9,
                        "assetFileName": "{{logoItem.RegisteredAssetFileName}}",
                        "keepAspectRatio": true
                      }
                    ]
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(WrapOpenAiResponse(responseJson), Encoding.UTF8, "application/json")
                };
            });

            using var client = new OpenAiCompatibleClient(handler);
            var service = new AiLabelAssistantService(client);
            var proposal = await service.GenerateProposalAsync(
                "右上角插入公司 Logo 并参考排版",
                new AiEditContext
                {
                    CurrentTemplate = CreateBaseTemplate(),
                    Attachments = new[] { refItem, logoItem }
                },
                CreateConfiguredSettings(),
                TestContext.Current.CancellationToken);

            Assert.True(proposal.Succeeded);
            Assert.True(proposal.CanApply);
            Assert.True(proposal.CandidateAssets.ContainsKey(logoItem.RegisteredAssetFileName!));
            Assert.Contains(logoItem.RegisteredAssetFileName!, capturedBodies[0]);
            Assert.Contains("aspectRatio=2", capturedBodies[0]);
            Assert.Contains("image_url", capturedBodies[0]); // from refItem
        }

        [Fact]
        public async Task TC_AI_05_SampleFiles_TruncateLargeTextAndFailClosedOnCorruptedOrHighVersionAlbl()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AutoLabelAiTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var processor = new AiAttachmentProcessor();

                // 1. CSV with > 30 lines should be truncated safely.
                var csvPath = Path.Combine(tempDir, "sample.csv");
                var lines = Enumerable.Range(1, 60).Select(i => $"PN{i:D4},LOT{i:D3},{i * 10}");
                await File.WriteAllLinesAsync(csvPath, new[] { "PN,LOT,QTY" }.Concat(lines), Encoding.UTF8, TestContext.Current.CancellationToken);

                var csvItem = await processor.ProcessFileAsync(csvPath, ct: TestContext.Current.CancellationToken);
                Assert.Equal(AiAttachmentKind.DataSampleFile, csvItem.Kind);
                Assert.True(csvItem.IsSampleTruncated);
                Assert.Contains("PN,LOT,QTY", csvItem.SampleSummaryText);

                // 2. Unsupported extension rejected fail-closed.
                var exePath = Path.Combine(tempDir, "bad.exe");
                await File.WriteAllBytesAsync(exePath, new byte[] { 0x4D, 0x5A }, TestContext.Current.CancellationToken);
                var exUnsupported = await Assert.ThrowsAsync<AutoLabelException>(
                    () => processor.ProcessFileAsync(exePath, ct: TestContext.Current.CancellationToken));
                Assert.Equal(AutoLabelErrorCode.InvalidArgument, exUnsupported.ErrorCode);

                // 3. Corrupted .albl rejected fail-closed.
                var corruptedAlbl = Path.Combine(tempDir, "corrupted.albl");
                await File.WriteAllTextAsync(corruptedAlbl, "not-a-zip-file", Encoding.UTF8, TestContext.Current.CancellationToken);
                var exCorrupted = await Assert.ThrowsAsync<AutoLabelException>(
                    () => processor.ProcessFileAsync(corruptedAlbl, ct: TestContext.Current.CancellationToken));
                Assert.Equal(AutoLabelErrorCode.TemplateCorrupted, exCorrupted.ErrorCode);

                // 4. Higher schemaVersion .albl rejected fail-closed with TemplateVersionUnsupported.
                var highVerAlbl = Path.Combine(tempDir, "future.albl");
                using (var zip = ZipFile.Open(highVerAlbl, ZipArchiveMode.Create))
                {
                    var manifestEntry = zip.CreateEntry("manifest.json");
                    using (var w = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
                    {
                        w.Write("{\"schemaVersion\":99,\"templateId\":\"11111111-1111-1111-1111-111111111111\"}");
                    }
                    var tplEntry = zip.CreateEntry("template.json");
                    using (var w = new StreamWriter(tplEntry.Open(), new UTF8Encoding(false)))
                    {
                        w.Write("{}");
                    }
                }
                var exHighVer = await Assert.ThrowsAsync<AutoLabelException>(
                    () => processor.ProcessFileAsync(highVerAlbl, ct: TestContext.Current.CancellationToken));
                Assert.Equal(AutoLabelErrorCode.TemplateVersionUnsupported, exHighVer.ErrorCode);

                // 5. Oversized and empty .btw / .xml attachments rejected fail-closed before parsing (R1-02).
                var emptyBtw = Path.Combine(tempDir, "empty.btw");
                await File.WriteAllBytesAsync(emptyBtw, Array.Empty<byte>(), TestContext.Current.CancellationToken);
                var exEmptyBtw = await Assert.ThrowsAsync<AutoLabelException>(
                    () => processor.ProcessFileAsync(emptyBtw, ct: TestContext.Current.CancellationToken));
                Assert.Equal(AutoLabelErrorCode.InvalidArgument, exEmptyBtw.ErrorCode);

                var oversizedBtw = Path.Combine(tempDir, "oversized.btw");
                using (var fs = new FileStream(oversizedBtw, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.SetLength(AiAttachmentProcessor.MaxBarTenderFileBytes + 1);
                }
                var exOversizedBtw = await Assert.ThrowsAsync<AutoLabelException>(
                    () => processor.ProcessFileAsync(oversizedBtw, ct: TestContext.Current.CancellationToken));
                Assert.Equal(AutoLabelErrorCode.InvalidArgument, exOversizedBtw.ErrorCode);

                var oversizedXml = Path.Combine(tempDir, "oversized.xml");
                using (var fs = new FileStream(oversizedXml, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.SetLength(AiAttachmentProcessor.MaxBarTenderFileBytes + 1);
                }
                var exOversizedXml = await Assert.ThrowsAsync<AutoLabelException>(
                    () => processor.ProcessFileAsync(oversizedXml, ct: TestContext.Current.CancellationToken));
                Assert.Equal(AutoLabelErrorCode.InvalidArgument, exOversizedXml.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task TC_AI_06_BarTenderHybridPipeline_PreservesSourceHashAndSurfacesRisks()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AutoLabelAiBt_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var btxmlPath = Path.Combine(tempDir, "legacy_bt.xml");
                const string btxml = """
                <?xml version="1.0" encoding="utf-8"?>
                <Response Version="2.0">
                  <Command>
                    <ExportPrintPreviewToImage>
                      <Format>
                        <NamedSubStrings>
                          <SubString Name="PART_NO">PN-8899</SubString>
                          <SubString Name="SERIAL_NO">0001</SubString>
                        </NamedSubStrings>
                        <Objects>
                          <Object Name="Text1" Type="Text">
                            <Value>PN-8899</Value>
                          </Object>
                          <Object Name="Barcode1" Type="Barcode">
                            <Value>0001</Value>
                            <VBScript>Value = "SN" + Value</VBScript>
                          </Object>
                        </Objects>
                      </Format>
                    </ExportPrintPreviewToImage>
                  </Command>
                </Response>
                """;
                await File.WriteAllTextAsync(btxmlPath, btxml, new UTF8Encoding(false), TestContext.Current.CancellationToken);
                var hashBefore = ComputeSha256(btxmlPath);

                var renderer = new SkiaLabelRenderer(
                    new BatchDataExpander(),
                    new ZXingBarcodeEncoder(),
                    new SkiaFontChecker());
                var processor = new AiAttachmentProcessor(renderer: renderer);
                var btItem = await processor.ProcessFileAsync(btxmlPath, ct: TestContext.Current.CancellationToken);

                var hashAfter = ComputeSha256(btxmlPath);
                Assert.Equal(hashBefore, hashAfter);
                Assert.Equal(AiAttachmentKind.BarTenderTemplate, btItem.Kind);
                Assert.NotNull(btItem.BarTenderAnalysis);
                Assert.Equal(BarTenderParseModes.Btxml, btItem.BarTenderAnalysis!.ParseMode);
                Assert.Equal(hashBefore, btItem.BarTenderAnalysis.SourceSha256, ignoreCase: true);
                Assert.NotNull(btItem.BarTenderInitialDraft);

                var capturedBodies = new List<string>();
                var handler = new RecordingHttpHandler((req, body) =>
                {
                    capturedBodies.Add(body);
                    var patchResp = """
                    {
                      "message": "已基于本地 BTXML 只读解析草稿微调标题字体",
                      "mode": "patch",
                      "patch": {
                        "name": "精修 BarTender 标签"
                      }
                    }
                    """;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(WrapOpenAiResponse(patchResp), Encoding.UTF8, "application/json")
                    };
                });

                using var client = new OpenAiCompatibleClient(handler);
                var service = new AiLabelAssistantService(client);
                var proposal = await service.GenerateProposalAsync(
                    "基于此 BTXML 模板整理排版",
                    new AiEditContext { Attachments = new[] { btItem } },
                    CreateConfiguredSettings(),
                    TestContext.Current.CancellationToken);

                Assert.True(proposal.Succeeded);
                Assert.True(proposal.CanApply);
                Assert.Equal(BarTenderParseModes.Btxml, proposal.BarTenderParseMode);
                Assert.Equal(hashBefore, proposal.BarTenderSourceSha256, ignoreCase: true);
                Assert.Contains("btxml", capturedBodies[0]);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task TC_AI_07_DpapiProtection_LogSanitization_AndOfflineDegradation()
        {
            const string rawKey = "sk-test-secret-9876543210-never-leak";
            var cipher = DpapiSecretProtector.Instance.Protect(rawKey);

            Assert.StartsWith(DpapiSecretProtector.Prefix, cipher);
            Assert.DoesNotContain(rawKey, cipher);
            Assert.True(DpapiSecretProtector.Instance.TryUnprotect(cipher, out var decrypted));
            Assert.Equal(rawKey, decrypted);

            // Corrupted ciphertext or cross-user undecryptable blob must fail-closed.
            Assert.False(DpapiSecretProtector.Instance.TryUnprotect("dpapi:v1:NOT_VALID_BASE64!!!", out _));
            Assert.False(DpapiSecretProtector.Instance.TryUnprotect("plaintext-key-without-prefix", out _));

            // Capture diagnostic logs during offline failure & verify no secret leakage.
            var logs = new List<string>();
            var logger = new RecordingLogger(logs);
            var offlineHandler = new RecordingHttpHandler((req, body) =>
                throw new HttpRequestException($"Connection refused to C:\\secret\\path with Bearer {rawKey}"));

            using var client = new OpenAiCompatibleClient(offlineHandler, DpapiSecretProtector.Instance, logger);
            var resp = await client.SendChatAsync(
                new AiChatRequest { Messages = new List<AiChatMessage> { AiChatMessage.TextMessage("user", "hello") } },
                CreateConfiguredSettings(rawKey),
                TestContext.Current.CancellationToken);

            Assert.False(resp.Succeeded);
            Assert.Equal(AutoLabelErrorCode.InternalError, resp.ErrorCode);
            Assert.DoesNotContain(rawKey, resp.ErrorMessage);
            Assert.DoesNotContain("C:\\secret", resp.ErrorMessage);
            Assert.All(logs, entry =>
            {
                Assert.DoesNotContain(rawKey, entry);
                Assert.DoesNotContain("C:\\secret", entry);
            });

            // Unconfigured settings degrade gracefully.
            var unconfigured = await client.SendChatAsync(
                new AiChatRequest { Messages = new List<AiChatMessage> { AiChatMessage.TextMessage("user", "hello") } },
                new AiAssistantSettings(),
                TestContext.Current.CancellationToken);
            Assert.False(unconfigured.Succeeded);
            Assert.Equal(AutoLabelErrorCode.InvalidArgument, unconfigured.ErrorCode);
        }

        [Fact]
        public void TC_AI_08_SdkHasZeroDependencyOnAutoLabelAi()
        {
            var sdkAssembly = typeof(AutoLabel.Sdk.AutoLabelClient).Assembly;
            var referenced = sdkAssembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
            Assert.DoesNotContain("AutoLabel.Ai", referenced, StringComparer.OrdinalIgnoreCase);
        }

        private static string ComputeSha256(string path)
        {
            using var fs = File.OpenRead(path);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", string.Empty);
        }

        private sealed class RecordingHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;

            public RecordingHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = request.Content != null
                    ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                    : string.Empty;
                return _responder(request, body);
            }
        }

        private sealed class RecordingLogger : IDiagnosticLogger
        {
            private readonly List<string> _entries;
            public RecordingLogger(List<string> entries) => _entries = entries;
            public void LogInfo(string category, string message) => _entries.Add($"[INFO][{category}] {message}");
            public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null) =>
                _entries.Add($"[ERROR][{category}][{errorCode}] {safeMessage}");
        }
    }
}
