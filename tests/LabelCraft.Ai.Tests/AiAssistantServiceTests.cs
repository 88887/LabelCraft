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
using LabelCraft.Ai.Attachments;
using LabelCraft.Ai.Client;
using LabelCraft.Ai.Models;
using LabelCraft.Ai.Security;
using LabelCraft.Ai.Services;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Ai.Tests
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
            Assert.Equal(LabelCraftErrorCode.InvalidArgument, proposal.ErrorCode);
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
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftAiTests_" + Guid.NewGuid().ToString("N"));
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
                var exUnsupported = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(exePath, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, exUnsupported.ErrorCode);

                // 3. Corrupted .albl rejected fail-closed.
                var corruptedAlbl = Path.Combine(tempDir, "corrupted.albl");
                await File.WriteAllTextAsync(corruptedAlbl, "not-a-zip-file", Encoding.UTF8, TestContext.Current.CancellationToken);
                var exCorrupted = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(corruptedAlbl, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exCorrupted.ErrorCode);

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
                var exHighVer = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(highVerAlbl, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, exHighVer.ErrorCode);

                // 5. Oversized and empty .btw / .xml attachments rejected fail-closed before parsing (R1-02).
                var emptyBtw = Path.Combine(tempDir, "empty.btw");
                await File.WriteAllBytesAsync(emptyBtw, Array.Empty<byte>(), TestContext.Current.CancellationToken);
                var exEmptyBtw = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(emptyBtw, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, exEmptyBtw.ErrorCode);

                var oversizedBtw = Path.Combine(tempDir, "oversized.btw");
                using (var fs = new FileStream(oversizedBtw, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.SetLength(AiAttachmentProcessor.MaxBarTenderFileBytes + 1);
                }
                var exOversizedBtw = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(oversizedBtw, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, exOversizedBtw.ErrorCode);

                var oversizedXml = Path.Combine(tempDir, "oversized.xml");
                using (var fs = new FileStream(oversizedXml, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.SetLength(AiAttachmentProcessor.MaxBarTenderFileBytes + 1);
                }
                var exOversizedXml = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(oversizedXml, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, exOversizedXml.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task TC_AI_06_BarTenderHybridPipeline_PreservesSourceHashAndSurfacesRisks()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftAiBt_" + Guid.NewGuid().ToString("N"));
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
            Assert.Equal(LabelCraftErrorCode.InternalError, resp.ErrorCode);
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
            Assert.Equal(LabelCraftErrorCode.InvalidArgument, unconfigured.ErrorCode);
        }

        [Fact]
        public void TC_AI_08_SdkHasZeroDependencyOnLabelCraftAi()
        {
            var sdkAssembly = typeof(LabelCraft.Sdk.LabelCraftClient).Assembly;
            var referenced = sdkAssembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
            Assert.DoesNotContain("LabelCraft.Ai", referenced, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task DocumentAttachments_DocxXlsxAndCorruptedPdfHandledCorrectly()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftAiDocs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var processor = new AiAttachmentProcessor();

                // 1. Valid minimal .docx with paragraph + table
                var docxPath = Path.Combine(tempDir, "spec.docx");
                using (var zip = ZipFile.Open(docxPath, ZipArchiveMode.Create))
                {
                    var entry = zip.CreateEntry("word/document.xml");
                    using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                    w.Write("""
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                      <w:body>
                        <w:p><w:r><w:t>标签规格说明：80x50mm</w:t></w:r></w:p>
                        <w:tbl>
                          <w:tr>
                            <w:tc><w:p><w:r><w:t>字段名</w:t></w:r></w:p></w:tc>
                            <w:tc><w:p><w:r><w:t>条码类型</w:t></w:r></w:p></w:tc>
                          </w:tr>
                          <w:tr>
                            <w:tc><w:p><w:r><w:t>PN</w:t></w:r></w:p></w:tc>
                            <w:tc><w:p><w:r><w:t>Code128</w:t></w:r></w:p></w:tc>
                          </w:tr>
                        </w:tbl>
                      </w:body>
                    </w:document>
                    """);
                }

                var docxItem = await processor.ProcessFileAsync(docxPath, ct: TestContext.Current.CancellationToken);
                Assert.Equal(AiAttachmentKind.DocumentFile, docxItem.Kind);
                Assert.Contains("80x50mm", docxItem.SampleSummaryText);
                Assert.Contains("| PN | Code128 |", docxItem.SampleSummaryText);

                // 2. Valid minimal .xlsx with sharedStrings + sheet1
                var xlsxPath = Path.Combine(tempDir, "bom.xlsx");
                using (var zip = ZipFile.Open(xlsxPath, ZipArchiveMode.Create))
                {
                    var ss = zip.CreateEntry("xl/sharedStrings.xml");
                    using (var w = new StreamWriter(ss.Open(), new UTF8Encoding(false)))
                    {
                        w.Write("""
                        <?xml version="1.0" encoding="UTF-8"?>
                        <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                          <si><t>料号</t></si>
                          <si><t>P-10086</t></si>
                        </sst>
                        """);
                    }

                    var sheet = zip.CreateEntry("xl/worksheets/sheet1.xml");
                    using (var w = new StreamWriter(sheet.Open(), new UTF8Encoding(false)))
                    {
                        w.Write("""
                        <?xml version="1.0" encoding="UTF-8"?>
                        <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                          <sheetData>
                            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
                          </sheetData>
                        </worksheet>
                        """);
                    }
                }

                var xlsxItem = await processor.ProcessFileAsync(xlsxPath, ct: TestContext.Current.CancellationToken);
                Assert.Equal(AiAttachmentKind.DocumentFile, xlsxItem.Kind);
                Assert.Contains("料号 | P-10086", xlsxItem.SampleSummaryText);

                // 3. Legacy .doc rejected with clear guidance
                var docPath = Path.Combine(tempDir, "legacy.doc");
                await File.WriteAllBytesAsync(docPath, new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }, TestContext.Current.CancellationToken);
                var exDoc = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(docPath, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, exDoc.ErrorCode);

                // 4. Corrupted .pdf rejected fail-closed with TemplateCorrupted
                var badPdf = Path.Combine(tempDir, "bad.pdf");
                await File.WriteAllTextAsync(badPdf, "not-a-pdf", Encoding.UTF8, TestContext.Current.CancellationToken);
                var exPdf = await Assert.ThrowsAsync<LabelCraftException>(
                    () => processor.ProcessFileAsync(badPdf, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exPdf.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task MissingDiscriminatorAndExtraProperties_NeverThrowsAndInfersElementType()
        {
            var responseJson = """
            {
              "message": "已生成包含条码和文字的标签",
              "mode": "replace",
              "template": {
                "name": "回归测试标签",
                "extraModelNote": "ignored",
                "page": { "labelWidthMm": 80, "labelHeightMm": 50 },
                "elements": [
                  {
                    "id": "el_1",
                    "name": "主标题",
                    "xMm": 4,
                    "yMm": 4,
                    "widthMm": 50,
                    "heightMm": 8,
                    "fixedValue": "PN-1001",
                    "fontSizePt": 10,
                    "color": "#000000"
                  },
                  {
                    "id": "el_2",
                    "name": "主条码",
                    "xMm": 4,
                    "yMm": 15,
                    "widthMm": 50,
                    "heightMm": 14,
                    "symbology": "Code128",
                    "fixedValue": "12345678"
                  }
                ]
              }
            }
            """;

            var handler = new RecordingHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(WrapOpenAiResponse(responseJson), Encoding.UTF8, "application/json")
            });

            using var client = new OpenAiCompatibleClient(handler);
            var service = new AiLabelAssistantService(client);
            var proposal = await service.GenerateProposalAsync(
                "生成标签",
                new AiEditContext { CurrentTemplate = CreateBaseTemplate() },
                CreateConfiguredSettings(),
                TestContext.Current.CancellationToken);

            Assert.True(proposal.Succeeded, proposal.ErrorMessage);
            Assert.True(proposal.CanApply);
            Assert.Equal(2, proposal.CandidateTemplate!.Elements.Count);
            Assert.IsType<TextElement>(proposal.CandidateTemplate.Elements[0]);
            Assert.IsType<BarcodeElement>(proposal.CandidateTemplate.Elements[1]);
        }

        [Fact]
        public void ReferenceImageLayoutAnalyzer_AutoCropsOuterGrayMarginAndMeasuresBlocks()
        {
            // Build a 480x320 screenshot with a 40px gray drafting-board border around a 400x240 white label paper
            using var bmp = new SkiaSharp.SKBitmap(480, 320, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
            using (var canvas = new SkiaSharp.SKCanvas(bmp))
            {
                canvas.Clear(new SkiaSharp.SKColor(236, 240, 245));
                using var whitePaint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White, IsAntialias = false };
                canvas.DrawRect(40, 40, 400, 240, whitePaint);

                using var blackPaint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = false };
                // Row 1: left block & right block
                canvas.DrawRect(60, 65, 140, 18, blackPaint);
                canvas.DrawRect(280, 65, 100, 18, blackPaint);
                // Row 2: bottom block
                canvas.DrawRect(60, 150, 220, 22, blackPaint);
            }

            var result = ReferenceImageLayoutAnalyzer.AnalyzeBitmap(bmp);

            Assert.True(result.WasAutoCropped);
            Assert.InRange(result.CroppedWidthPx, 396, 404);
            Assert.InRange(result.CroppedHeightPx, 236, 244);
            Assert.NotNull(result.CroppedPngBytes);
            Assert.True(result.CroppedPngBytes!.Length > 0);
            Assert.True(result.LayoutBlocks.Count >= 3, $"Expected >= 3 layout blocks, got {result.LayoutBlocks.Count}");
        }

        [Fact]
        public async Task VisualSelfRefinement_UsesRendererAndRefinesOrFallsBackSafely()
        {
            var settings = CreateConfiguredSettings();
            var template = CreateBaseTemplate();

            // Create a small valid PNG as reference image
            byte[] refPng;
            using (var bmp = new SKBitmap(160, 100))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.White);
                using var p = new SKPaint { Color = SKColors.Black };
                canvas.DrawRect(10, 10, 60, 14, p);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                refPng = data.ToArray();
            }

            var processor = new AiAttachmentProcessor();
            var refAttachment = processor.ProcessImageBytes("ref.png", refPng, AiAttachmentKind.ReferenceImage);

            HttpResponseMessage OkJson(string innerJson) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(WrapOpenAiResponse(innerJson), Encoding.UTF8, "application/json")
            };

            var callIndex = 0;
            var secondRequestBody = string.Empty;
            var handler = new RecordingHttpHandler((req, body) =>
            {
                callIndex++;
                if (callIndex == 1)
                {
                    var json = """
                    {
                      "message": "初版生成",
                      "mode": "replace",
                      "template": {
                        "name": "初版标签",
                        "page": { "labelWidthMm": 80, "labelHeightMm": 50, "columns": 1, "horizontalGapMm": 0 },
                        "fields": [],
                        "elements": [
                          { "type": "text", "id": "t1", "name": "标题", "xMm": 5, "yMm": 5, "widthMm": 40, "heightMm": 8, "fontFamily": "Arial", "fontSizePt": 10, "segments": [{ "isFieldReference": false, "value": "ABC" }] }
                        ]
                      }
                    }
                    """;
                    return OkJson(json);
                }
                else
                {
                    secondRequestBody = body;
                    var refinedJson = """
                    {
                      "message": "已按双图对照微调位置",
                      "mode": "replace",
                      "template": {
                        "name": "精修标签",
                        "page": { "labelWidthMm": 80, "labelHeightMm": 50, "columns": 1, "horizontalGapMm": 0 },
                        "fields": [],
                        "elements": [
                          { "type": "text", "id": "t1", "name": "标题", "xMm": 6.5, "yMm": 5.5, "widthMm": 40, "heightMm": 8, "fontFamily": "Arial", "fontSizePt": 10, "segments": [{ "isFieldReference": false, "value": "ABC" }] }
                        ]
                      }
                    }
                    """;
                    return OkJson(refinedJson);
                }
            });

            using var client = new OpenAiCompatibleClient(handler, DpapiSecretProtector.Instance);
            var renderer = new SkiaLabelRenderer();
            var service = new AiLabelAssistantService(client, renderer: renderer);

            var proposal = await service.GenerateProposalAsync(
                "按参考图生成标签",
                new AiEditContext
                {
                    CurrentTemplate = template,
                    Attachments = new[] { refAttachment }
                },
                settings,
                TestContext.Current.CancellationToken);

            Assert.True(proposal.Succeeded, proposal.ErrorMessage);
            Assert.True(proposal.VisualRefinementApplied);
            Assert.Equal(2, callIndex);
            Assert.Contains("image_url", secondRequestBody);
            Assert.Equal("精修标签", proposal.CandidateTemplate!.Name);
            Assert.InRange(proposal.CandidateTemplate.Elements[0].XMm, 4.0, 7.0);
            Assert.NotNull(proposal.PrimaryReferenceUnderlayPng);

            // Fallback check: when 2nd pass returns HTTP 500, service keeps valid baseline safely
            var fallbackCall = 0;
            var fallbackHandler = new RecordingHttpHandler((req, body) =>
            {
                fallbackCall++;
                if (fallbackCall == 1)
                {
                    return OkJson("""
                    {
                      "message": "初版生成",
                      "mode": "replace",
                      "template": {
                        "name": "稳定初版",
                        "page": { "labelWidthMm": 80, "labelHeightMm": 50, "columns": 1, "horizontalGapMm": 0 },
                        "fields": [],
                        "elements": [
                          { "type": "text", "id": "t1", "name": "标题", "xMm": 5, "yMm": 5, "widthMm": 40, "heightMm": 8, "fontFamily": "Arial", "fontSizePt": 10, "segments": [{ "isFieldReference": false, "value": "ABC" }] }
                        ]
                      }
                    }
                    """);
                }

                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            });

            using var fallbackClient = new OpenAiCompatibleClient(fallbackHandler, DpapiSecretProtector.Instance);
            var fallbackService = new AiLabelAssistantService(fallbackClient, renderer: renderer);
            var fallbackProposal = await fallbackService.GenerateProposalAsync(
                "按参考图生成标签",
                new AiEditContext { CurrentTemplate = template, Attachments = new[] { refAttachment } },
                settings,
                TestContext.Current.CancellationToken);

            Assert.True(fallbackProposal.Succeeded);
            Assert.False(fallbackProposal.VisualRefinementApplied);
            Assert.Equal("稳定初版", fallbackProposal.CandidateTemplate!.Name);
        }

        [Fact]
        public void PixelAligner_SnapsOffsetBarcodeAndTextToExactReferencePixels()
        {
            // 1. Render a ground-truth label as the reference image
            var groundTruth = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "GroundTruth",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t1",
                        Name = "PN Text",
                        XMm = 6.0,
                        YMm = 6.0,
                        WidthMm = 50.0,
                        HeightMm = 7.0,
                        FontFamily = "Arial",
                        FontSizePt = 10.0,
                        Segments = new List<DataSegment> { DataSegment.Fixed("PN: BZT52B18BS") }
                    },
                    new BarcodeElement
                    {
                        Id = "b1",
                        Name = "PN Barcode",
                        XMm = 6.0,
                        YMm = 18.0,
                        WidthMm = 48.0,
                        HeightMm = 12.0,
                        Symbology = BarcodeSymbology.Code128,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("BZT52B18BS") }
                    }
                }
            };

            var renderer = new SkiaLabelRenderer();
            byte[] groundTruthPng;
            using (var bmp = renderer.RenderLabel(
                groundTruth,
                new LabelCraft.Core.Batch.ExpandedLabelData(),
                new Dictionary<string, byte[]>(),
                new RenderOptions { Dpi = 203, Mode = RenderMode.Preview }))
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            {
                groundTruthPng = data.ToArray();
            }

            var processor = new AiAttachmentProcessor();
            var refAttachment = processor.ProcessImageBytes("gt.png", groundTruthPng, AiAttachmentKind.ReferenceImage);

            // 2. Build an intentionally offset AI candidate (text shifted by +2.5mm/+2.2mm & wrong pt; barcode shifted by +3mm)
            var offsetCandidate = LabelCraft.Core.Editing.TemplateEditingHelper.CloneTemplate(groundTruth);
            var offsetText = (TextElement)offsetCandidate.Elements[0];
            offsetText.XMm = 8.5;
            offsetText.YMm = 8.2;
            offsetText.FontSizePt = 11.5;

            var offsetBarcode = (BarcodeElement)offsetCandidate.Elements[1];
            offsetBarcode.XMm = 9.0;
            offsetBarcode.YMm = 21.0;
            offsetBarcode.WidthMm = 40.0;
            offsetBarcode.HeightMm = 15.0;

            // 3. Run automated local pixel-snap alignment
            var outcome = ReferenceImagePixelAligner.AlignTemplateToReference(
                offsetCandidate,
                refAttachment);

            Assert.Equal(1, outcome.BarcodesLockedCount);
            Assert.Equal(1, outcome.TextsAlignedCount);

            var alignedText = (TextElement)outcome.AlignedTemplate.Elements[0];
            var alignedBarcode = (BarcodeElement)outcome.AlignedTemplate.Elements[1];

            // Text should snap back within 0.8mm of (6.0, 6.0) and recover ~10pt font size
            Assert.InRange(alignedText.XMm, 5.2, 6.8);
            Assert.InRange(alignedText.YMm, 5.2, 6.8);
            Assert.InRange(alignedText.FontSizePt, 9.0, 11.0);

            // Barcode should lock close to ground-truth Y=18.0 and H=12.0
            Assert.InRange(alignedBarcode.YMm, 17.0, 19.0);
            Assert.InRange(alignedBarcode.HeightMm, 10.5, 13.5);
        }

        [Fact]
        public void TargetPageSize_AutoDetectedFromPromptOrDocumentAndDefaultsWhenAbsent()
        {
            var emptyCtx = new AiEditContext();

            // 1. Prompt explicit mm size (100x60mm / 70*40 / 4x2 inch / 宽120高80)
            Assert.True(AiLabelAssistantService.TryExtractTargetPageSizeMm("请帮我画一个 100x60mm 的外箱标签", emptyCtx, out var w1, out var h1, out var s1));
            Assert.Equal(100.0, w1);
            Assert.Equal(60.0, h1);
            Assert.Contains("提示词", s1);

            Assert.True(AiLabelAssistantService.TryExtractTargetPageSizeMm("做一个 4x2 inch 标签", emptyCtx, out var w2, out var h2, out _));
            Assert.Equal(101.6, w2);
            Assert.Equal(50.8, h2);

            Assert.True(AiLabelAssistantService.TryExtractTargetPageSizeMm("宽120高80的标贴", emptyCtx, out var w3, out var h3, out _));
            Assert.Equal(120.0, w3);
            Assert.Equal(80.0, h3);

            // 2. Document attachment size when prompt omits size
            var docCtx = new AiEditContext
            {
                Attachments = new[]
                {
                    new AiAttachmentItem
                    {
                        FileName = "spec.pdf",
                        Kind = AiAttachmentKind.DocumentFile,
                        SampleSummaryText = "客户包装规范：内盒标签尺寸 70×40mm，包含料号与数量。"
                    }
                }
            };
            Assert.True(AiLabelAssistantService.TryExtractTargetPageSizeMm("按规范图生成标签", docCtx, out var w4, out var h4, out var s4));
            Assert.Equal(70.0, w4);
            Assert.Equal(40.0, h4);
            Assert.Contains("spec.pdf", s4);

            // 3. No size mentioned anywhere -> returns false so default canvas size is preserved
            Assert.False(AiLabelAssistantService.TryExtractTargetPageSizeMm("帮我美化一下排版", emptyCtx, out _, out _, out _));
        }

        [Fact]
        public void LowResDataMatrixGeometry_AutoDeskew_AndColumnAlignment_WorkEndToEnd()
        {
            // 1. Render a label containing a real DataMatrix + two slightly misaligned left-column text rows
            var gt = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "DM_Test",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t1", Name = "Row1", XMm = 4.0, YMm = 4.0, WidthMm = 40.0, HeightMm = 5.0,
                        FontFamily = "Arial", FontSizePt = 8.0, IsBold = true,
                        Segments = new List<DataSegment> { DataSegment.Fixed("(1P)MFG.PN: BZT52B18BS") }
                    },
                    new TextElement
                    {
                        Id = "t2", Name = "Row2", XMm = 4.0, YMm = 14.0, WidthMm = 40.0, HeightMm = 5.0,
                        FontFamily = "Arial", FontSizePt = 8.0, IsBold = true,
                        Segments = new List<DataSegment> { DataSegment.Fixed("(1T)LOT#: 000920102500001") }
                    },
                    new BarcodeElement
                    {
                        Id = "dm1", Name = "DM", XMm = 58.0, YMm = 12.0, WidthMm = 14.0, HeightMm = 14.0,
                        Symbology = BarcodeSymbology.DataMatrix, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("BZT52B18BS-TP|000920102500001|12000") }
                    }
                }
            };

            var renderer = new SkiaLabelRenderer();
            byte[] lowResPng;
            using (var bmp = renderer.RenderLabel(gt, new LabelCraft.Core.Batch.ExpandedLabelData(), new Dictionary<string, byte[]>(), new RenderOptions { Dpi = 130, Mode = RenderMode.Preview }))
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            {
                lowResPng = data.ToArray();
            }

            var processor = new AiAttachmentProcessor();
            var refAtt = processor.ProcessImageBytes("lowres.png", lowResPng, AiAttachmentKind.ReferenceImage);
            Assert.Contains(refAtt.DetectedBarcodes, b => string.Equals(b.Symbology, "DataMatrix", StringComparison.OrdinalIgnoreCase));

            // 2. Simulate an AI draft that mistakenly guessed QrCode and had jagged left column (4.0 vs 4.8)
            var badDraft = LabelCraft.Core.Editing.TemplateEditingHelper.CloneTemplate(gt);
            ((TextElement)badDraft.Elements[1]).XMm = 4.8;
            ((BarcodeElement)badDraft.Elements[2]).Symbology = BarcodeSymbology.QrCode;
            ((BarcodeElement)badDraft.Elements[2]).WidthMm = 20.0;
            ((BarcodeElement)badDraft.Elements[2]).HeightMm = 20.0;

            var aligned = ReferenceImagePixelAligner.AlignTemplateToReference(badDraft, refAtt);
            var fixedDm = (BarcodeElement)aligned.AlignedTemplate.Elements[2];
            Assert.Equal(BarcodeSymbology.DataMatrix, fixedDm.Symbology);
            Assert.InRange(fixedDm.WidthMm, 11.0, 16.5);
            // Column left-alignment regularization aligns t1 and t2 to the same XMm
            Assert.Equal(aligned.AlignedTemplate.Elements[0].XMm, aligned.AlignedTemplate.Elements[1].XMm);
        }

        [Fact]
        public void BarcodeScanner_PreservesDuplicateContentEntities_DetectsMixed2DCodes_AndRecoversQrOuterBounds()
        {
            var renderer = new SkiaLabelRenderer();
            var processor = new AiAttachmentProcessor();

            // Case A: Mixed 2D codes (top-left QrCode + bottom-right DataMatrix) + QR outer-bounds recovery
            var mixedTpl = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "Mixed2D",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "qr1", Name = "QR", XMm = 6.0, YMm = 6.0, WidthMm = 18.0, HeightMm = 18.0,
                        Symbology = BarcodeSymbology.QrCode, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("QR-PAYLOAD-001") }
                    },
                    new BarcodeElement
                    {
                        Id = "dm1", Name = "DM", XMm = 54.0, YMm = 26.0, WidthMm = 18.0, HeightMm = 18.0,
                        Symbology = BarcodeSymbology.DataMatrix, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("DM-PAYLOAD-002") }
                    }
                }
            };

            byte[] mixedPng;
            using (var bmp = renderer.RenderLabel(mixedTpl, new LabelCraft.Core.Batch.ExpandedLabelData(), new Dictionary<string, byte[]>(), new RenderOptions { Dpi = 203, Mode = RenderMode.Preview }))
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            {
                mixedPng = data.ToArray();
            }

            var mixedAtt = processor.ProcessImageBytes("mixed2d.png", mixedPng, AiAttachmentKind.ReferenceImage);
            var qrHint = Assert.Single(mixedAtt.DetectedBarcodes, b => string.Equals(b.Symbology, "QrCode", StringComparison.OrdinalIgnoreCase));
            var dmHint = Assert.Single(mixedAtt.DetectedBarcodes, b => string.Equals(b.Symbology, "DataMatrix", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("QR-PAYLOAD-001", qrHint.DecodedText);
            Assert.Equal("DM-PAYLOAD-002", dmHint.DecodedText);
            // Recovered QR outer bounds must not shrink by 25% (true size ~16-18mm after quiet zone)
            Assert.True(qrHint.HasReliableBounds);
            var qrWMm = qrHint.WidthPercent / 100.0 * 80.0;
            var qrHMm = qrHint.HeightPercent / 100.0 * 50.0;
            Assert.InRange(qrWMm, 13.5, 19.5);
            Assert.InRange(qrHMm, 13.5, 19.5);

            // Case B: Unreliable bounds must NOT overwrite dimensions in PixelAligner (symbology-only correction)
            var unreliableAtt = new AiAttachmentItem
            {
                FileName = "unreliable.png",
                Kind = AiAttachmentKind.ReferenceImage,
                DetectedBarcodes = new List<DetectedBarcodeHint>
                {
                    new DetectedBarcodeHint
                    {
                        Symbology = "DataMatrix",
                        DecodedText = "DM-PAYLOAD-002",
                        XPercent = 65, YPercent = 50, WidthPercent = 5, HeightPercent = 5,
                        HasReliableBounds = false
                    }
                }
            };
            var draftWithWrongSym = LabelCraft.Core.Editing.TemplateEditingHelper.CloneTemplate(mixedTpl);
            var dmDraft = (BarcodeElement)draftWithWrongSym.Elements[1];
            dmDraft.Symbology = BarcodeSymbology.QrCode;
            var symOnlyOutcome = ReferenceImagePixelAligner.AlignTemplateToReference(draftWithWrongSym, unreliableAtt);
            var dmAfter = (BarcodeElement)symOnlyOutcome.AlignedTemplate.Elements[1];
            Assert.Equal(BarcodeSymbology.DataMatrix, dmAfter.Symbology);
            Assert.Equal(18.0, dmAfter.WidthMm);
            Assert.Equal(18.0, dmAfter.HeightMm);

            // Case C: Two physically distinct barcodes with identical symbology and identical content must both be preserved
            var dupTpl = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "DuplicateContent",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "dup1", Name = "TopQR", XMm = 8.0, YMm = 12.0, WidthMm = 18.0, HeightMm = 18.0,
                        Symbology = BarcodeSymbology.QrCode, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("SAME-CODE-999") }
                    },
                    new BarcodeElement
                    {
                        Id = "dup2", Name = "RightQR", XMm = 52.0, YMm = 12.0, WidthMm = 18.0, HeightMm = 18.0,
                        Symbology = BarcodeSymbology.QrCode, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("SAME-CODE-999") }
                    }
                }
            };

            byte[] dupPng;
            using (var bmp = renderer.RenderLabel(dupTpl, new LabelCraft.Core.Batch.ExpandedLabelData(), new Dictionary<string, byte[]>(), new RenderOptions { Dpi = 203, Mode = RenderMode.Preview }))
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            {
                dupPng = data.ToArray();
            }

            var dupAtt = processor.ProcessImageBytes("dup.png", dupPng, AiAttachmentKind.ReferenceImage);
            var sameCodes = dupAtt.DetectedBarcodes.Where(b => b.DecodedText == "SAME-CODE-999").ToList();
            Assert.Equal(2, sameCodes.Count);
            Assert.True(Math.Abs(sameCodes[0].XPercent - sameCodes[1].XPercent) > 30.0);

            // Case D: Two closely adjacent identical 1D barcodes (only ~3mm apart) must NOT be merged by spatial dedup
            var adjTpl = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "AdjacentIdentical1D",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "adj1", Name = "Bar1", XMm = 6.0, YMm = 8.0, WidthMm = 32.0, HeightMm = 10.0,
                        Symbology = BarcodeSymbology.Code128, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ADJ-12345") }
                    },
                    new BarcodeElement
                    {
                        Id = "adj2", Name = "Bar2", XMm = 6.0, YMm = 21.0, WidthMm = 32.0, HeightMm = 10.0,
                        Symbology = BarcodeSymbology.Code128, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ADJ-12345") }
                    }
                }
            };
            byte[] adjPng;
            using (var bmp = renderer.RenderLabel(adjTpl, new LabelCraft.Core.Batch.ExpandedLabelData(), new Dictionary<string, byte[]>(), new RenderOptions { Dpi = 203, Mode = RenderMode.Preview }))
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            {
                adjPng = data.ToArray();
            }

            var adjAtt = processor.ProcessImageBytes("adj.png", adjPng, AiAttachmentKind.ReferenceImage);
            var adjCodes = adjAtt.DetectedBarcodes.Where(b => b.DecodedText == "ADJ-12345").ToList();
            Assert.Equal(2, adjCodes.Count);
        }

        [Fact]
        public async Task ShowProcessingDetails_PersistsWithoutBreakingFingerprint_AndEmitsLiveSanitizedTrace()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftAiDetails_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var cfgSvc = new LocalAppConfigService(Path.Combine(tempDir, "cfg.json"));
                var s1 = CreateConfiguredSettings("sk-secret-trace-test-123456");
                s1.VerifiedConfigFingerprint = s1.ComputeConnectionFingerprint();
                s1.ShowProcessingDetails = false;
                var fpBefore = s1.ComputeConnectionFingerprint();

                s1.ShowProcessingDetails = true;
                Assert.Equal(fpBefore, s1.ComputeConnectionFingerprint());
                Assert.True(s1.IsConnectionVerified);

                cfgSvc.SaveAiSettings(s1);
                var loaded = cfgSvc.Load().Ai;
                Assert.True(loaded.ShowProcessingDetails);
                Assert.True(loaded.IsConnectionVerified);

                var handler = new RecordingHttpHandler((req, body) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        WrapOpenAiResponse("""{"message":"收到","mode":"message_only"}"""),
                        Encoding.UTF8,
                        "application/json")
                });
                using var client = new OpenAiCompatibleClient(handler, DpapiSecretProtector.Instance);
                var service = new AiLabelAssistantService(client);

                var streamedSteps = new List<string>();
                var proposal = await service.GenerateProposalAsync(
                    "你好",
                    new AiEditContext { CurrentTemplate = CreateBaseTemplate() },
                    loaded,
                    TestContext.Current.CancellationToken,
                    step => streamedSteps.Add(step));

                Assert.True(proposal.Succeeded);
                Assert.True(streamedSteps.Count >= 3);
                Assert.Equal(streamedSteps.Count, proposal.ProcessingTrace.Count);
                Assert.All(proposal.ProcessingTrace, line => Assert.DoesNotContain("sk-secret-trace-test-123456", line));

                // Custom non-"sk-" token must also be redacted from live stream and ProcessingTrace
                const string customToken = "custom_gateway_token_99887766";
                var customSettings = CreateConfiguredSettings(customToken);
                customSettings.ShowProcessingDetails = true;
                var echoHandler = new RecordingHttpHandler((req, body) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        WrapOpenAiResponse("{\"message\":\"ok\",\"mode\":\"replace\",\"template\":{\"name\":\"T\",\"page\":{\"labelWidthMm\":80,\"labelHeightMm\":50},\"fields\":[],\"elements\":[{\"type\":\"text\",\"id\":\"e1\",\"name\":\"" + customToken + "\",\"xMm\":5,\"yMm\":5,\"widthMm\":30,\"heightMm\":8,\"fontFamily\":\"Arial\",\"fontSizePt\":10,\"segments\":[{\"isFieldReference\":false,\"value\":\"A\"}]},{\"type\":\"text\",\"id\":\"e2\",\"name\":\"B\",\"xMm\":5,\"yMm\":5,\"widthMm\":30,\"heightMm\":8,\"fontFamily\":\"Arial\",\"fontSizePt\":10,\"segments\":[{\"isFieldReference\":false,\"value\":\"B\"}]}]}}"),
                        Encoding.UTF8,
                        "application/json")
                });
                using var echoClient = new OpenAiCompatibleClient(echoHandler, DpapiSecretProtector.Instance);
                var echoService = new AiLabelAssistantService(echoClient);
                var customStreamed = new List<string>();
                var failedProposal = await echoService.GenerateProposalAsync(
                    "测试自定义密钥脱敏",
                    new AiEditContext { CurrentTemplate = CreateBaseTemplate() },
                    customSettings,
                    TestContext.Current.CancellationToken,
                    step => customStreamed.Add(step));

                Assert.False(failedProposal.Succeeded);
                Assert.True(customStreamed.Count >= 2);
                Assert.Contains(failedProposal.ProcessingTrace, line => line.Contains("<redacted>", StringComparison.Ordinal));
                Assert.All(customStreamed, line => Assert.DoesNotContain(customToken, line));
                Assert.All(failedProposal.ProcessingTrace, line => Assert.DoesNotContain(customToken, line));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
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
