using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using LabelCraft.Ai.Models;
using LabelCraft.Ai.Security;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace LabelCraft.Ai.Attachments
{
    public sealed class AiAttachmentProcessor
    {
        public const long MaxImageFileBytes = 5 * 1024 * 1024;
        public const long MaxSampleFileBytes = 2 * 1024 * 1024;
        public const long MaxBarTenderFileBytes = 20 * 1024 * 1024;
        public const long MaxDocumentFileBytes = 20 * 1024 * 1024;
        public const int MaxSampleLines = 30;
        public const int MaxSampleChars = 4096;
        public const int MaxDocumentExtractChars = 12000;
        public const int MaxPdfPages = 30;
        public const long MaxXmlEntryBytes = 10 * 1024 * 1024;
        public const int MaxExcelSheets = 5;
        public const int MaxExcelRowsPerSheet = 100;
        public const int MaxReferenceImageEdgePx = 1280;

        private static readonly HashSet<string> SupportedImageExtensions = new HashSet<string>(
            new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedSampleExtensions = new HashSet<string>(
            new[] { ".csv", ".txt", ".json", ".lcf", ".albl" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedBarTenderExtensions = new HashSet<string>(
            new[] { ".btw", ".xml" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedDocumentExtensions = new HashSet<string>(
            new[] { ".pdf", ".docx", ".xlsx" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> LegacyUnsupportedOfficeExtensions = new HashSet<string>(
            new[] { ".doc", ".xls" },
            StringComparer.OrdinalIgnoreCase);

        private readonly ILabelTemplateRepository _templateRepository;
        private readonly IBarTenderSdkProbe _barTenderSdkProbe;
        private readonly ILabelRenderer? _renderer;

        public AiAttachmentProcessor(
            ILabelTemplateRepository? templateRepository = null,
            IBarTenderSdkProbe? barTenderSdkProbe = null,
            ILabelRenderer? renderer = null)
        {
            _templateRepository = templateRepository ?? new AlblTemplateRepository();
            _barTenderSdkProbe = barTenderSdkProbe ?? LocalBarTender2016SdkProbe.Instance;
            _renderer = renderer;
        }

        public static bool IsImageExtension(string? ext) =>
            !string.IsNullOrWhiteSpace(ext) && SupportedImageExtensions.Contains(ext!);

        public static bool IsSampleExtension(string? ext) =>
            !string.IsNullOrWhiteSpace(ext) && SupportedSampleExtensions.Contains(ext!);

        public static bool IsBarTenderExtension(string? ext) =>
            !string.IsNullOrWhiteSpace(ext) && SupportedBarTenderExtensions.Contains(ext!);

        public AiAttachmentItem ProcessImageBytes(
            string fileName,
            byte[] rawBytes,
            AiAttachmentKind imageKind)
        {
            if (imageKind != AiAttachmentKind.ReferenceImage && imageKind != AiAttachmentKind.EmbeddedImageAsset)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "图片附件用途只能为参考图或内嵌 Logo。");
            }

            if (rawBytes == null || rawBytes.Length == 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "图片内容为空。");
            }

            if (rawBytes.Length > MaxImageFileBytes)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"图片大小超过上限（最大 {MaxImageFileBytes / (1024 * 1024)} MB）。");
            }

            var safeName = string.IsNullOrWhiteSpace(fileName) ? "pasted.png" : Path.GetFileName(fileName);
            var ext = Path.GetExtension(safeName);
            if (string.IsNullOrWhiteSpace(ext))
            {
                ext = ".png";
                safeName += ext;
            }
            else if (!SupportedImageExtensions.Contains(ext))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"不支持的图片格式：{ext}。");
            }

            using var decoded = SKBitmap.Decode(rawBytes);
            if (decoded == null || decoded.Width <= 0 || decoded.Height <= 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "图片文件已损坏或无法解码，已拒绝导入。");
            }

            if (imageKind == AiAttachmentKind.EmbeddedImageAsset)
            {
                var normalizedPng = EncodeBitmapAsPng(decoded);
                var assetFileName = $"ai_asset_{Guid.NewGuid():N}.png";
                return new AiAttachmentItem
                {
                    FileName = safeName,
                    Extension = ".png",
                    Kind = AiAttachmentKind.EmbeddedImageAsset,
                    MimeType = "image/png",
                    ImageBytes = normalizedPng,
                    RegisteredAssetFileName = assetFileName,
                    ImageWidthPx = decoded.Width,
                    ImageHeightPx = decoded.Height
                };
            }

            var refPng = EncodeReferenceImagePng(decoded);
            var layoutAnalysis = ReferenceImageLayoutAnalyzer.AnalyzeBitmap(decoded);
            return new AiAttachmentItem
            {
                FileName = safeName,
                Extension = ext,
                Kind = AiAttachmentKind.ReferenceImage,
                MimeType = "image/png",
                ImageBytes = refPng,
                ImageWidthPx = decoded.Width,
                ImageHeightPx = decoded.Height,
                CroppedReferencePngBytes = layoutAnalysis.CroppedPngBytes ?? refPng,
                WasAutoCropped = layoutAnalysis.WasAutoCropped,
                CroppedWidthPx = layoutAnalysis.CroppedWidthPx > 0 ? layoutAnalysis.CroppedWidthPx : decoded.Width,
                CroppedHeightPx = layoutAnalysis.CroppedHeightPx > 0 ? layoutAnalysis.CroppedHeightPx : decoded.Height,
                DetectedBarcodes = layoutAnalysis.Barcodes,
                DetectedLayoutBlocks = layoutAnalysis.LayoutBlocks
            };
        }

        public async Task<AiAttachmentItem> ProcessFileAsync(
            string filePath,
            AiAttachmentKind? preferredImageKind = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateNotFound, "指定的附件文件不存在。");
            }

            var fileName = Path.GetFileName(filePath);
            var ext = Path.GetExtension(fileName);

            if (SupportedImageExtensions.Contains(ext))
            {
                var bytes = await ReadBoundedBytesAsync(
                    filePath,
                    MaxImageFileBytes,
                    "图片文件内容为空。",
                    $"图片大小超过上限（最大 {MaxImageFileBytes / (1024 * 1024)} MB）。",
                    ct).ConfigureAwait(false);
                var kind = preferredImageKind ?? AiAttachmentKind.ReferenceImage;
                return ProcessImageBytes(fileName, bytes, kind);
            }

            if (SupportedSampleExtensions.Contains(ext))
            {
                return await ProcessSampleFileAsync(filePath, fileName, ext, ct).ConfigureAwait(false);
            }

            if (SupportedBarTenderExtensions.Contains(ext))
            {
                return await ProcessBarTenderFileAsync(filePath, fileName, ext, ct).ConfigureAwait(false);
            }

            if (SupportedDocumentExtensions.Contains(ext))
            {
                return await ProcessDocumentFileAsync(filePath, fileName, ext, ct).ConfigureAwait(false);
            }

            if (LegacyUnsupportedOfficeExtensions.Contains(ext))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"暂不支持旧版二进制 Office 格式（{ext}），请另存为 .docx / .xlsx / .pdf 后再上传。");
            }

            throw new LabelCraftException(
                LabelCraftErrorCode.InvalidArgument,
                $"不支持的附件类型（{ext}）。支持图片、PDF/Word/Excel（.pdf/.docx/.xlsx）、样本（.csv/.txt/.json/.albl）及 BarTender（.btw/.xml）。");
        }

        private async Task<AiAttachmentItem> ProcessSampleFileAsync(
            string filePath,
            string fileName,
            string ext,
            CancellationToken ct)
        {
            // Single bounded stream read eliminates TOCTOU race between size check and parsing.
            var boundedBytes = await ReadBoundedBytesAsync(
                filePath,
                MaxSampleFileBytes,
                "样本文件内容为空。",
                $"样本文件超过大小上限（最大 {MaxSampleFileBytes / (1024 * 1024)} MB）。",
                ct).ConfigureAwait(false);

            if (TemplateFileExtensions.IsSupportedExtension(ext))
            {
                var isolatedDir = Path.Combine(Path.GetTempPath(), "LabelCraftAiSampleCopy_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(isolatedDir);
                var isolatedAlblPath = Path.Combine(isolatedDir, "sample" + ext);
                LoadedTemplate loaded;
                Exception? primaryException = null;
                try
                {
                    await File.WriteAllBytesAsync(isolatedAlblPath, boundedBytes, ct).ConfigureAwait(false);
                    // Fail-closed load via repository on isolated bounded copy: corrupted or higher schema version will throw LabelCraftException.
                    loaded = await _templateRepository.LoadAsync(isolatedAlblPath, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    primaryException = ex;
                    throw;
                }
                finally
                {
                    CleanupIsolatedDirectoryOrThrow(isolatedDir, primaryException);
                }

                var summaryObj = new
                {
                    name = loaded.Template.Name,
                    schemaVersion = loaded.Manifest.SchemaVersion,
                    page = loaded.Template.Page,
                    fields = loaded.Template.Fields,
                    elements = loaded.Template.Elements
                };
                var compactJson = JsonSerializer.Serialize(summaryObj, TemplateEditingHelper.ModelJsonOptions);
                var truncated = compactJson.Length > MaxSampleChars;
                if (truncated)
                {
                    compactJson = compactJson.Substring(0, MaxSampleChars) + "...(truncated)";
                }

                return new AiAttachmentItem
                {
                    FileName = fileName,
                    Extension = ext,
                    Kind = AiAttachmentKind.DataSampleFile,
                    MimeType = "application/vnd.labelcraft+json",
                    SampleSummaryText = compactJson,
                    IsSampleTruncated = truncated
                };
            }

            string text;
            using (var ms = new MemoryStream(boundedBytes, writable: false))
            using (var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                text = await reader.ReadToEndAsync().ConfigureAwait(false);
            }

            if (string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var _ = JsonDocument.Parse(text);
                }
                catch (JsonException)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "JSON 样本文件语法损坏，无法解析。");
                }
            }

            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var truncatedByLines = lines.Length > MaxSampleLines;
            var limitedLines = truncatedByLines ? lines.Take(MaxSampleLines) : lines;
            var joined = string.Join("\n", limitedLines);
            var truncatedByChars = joined.Length > MaxSampleChars;
            if (truncatedByChars)
            {
                joined = joined.Substring(0, MaxSampleChars);
            }

            return new AiAttachmentItem
            {
                FileName = fileName,
                Extension = ext,
                Kind = AiAttachmentKind.DataSampleFile,
                MimeType = "text/plain",
                SampleSummaryText = joined,
                IsSampleTruncated = truncatedByLines || truncatedByChars
            };
        }

        private async Task<AiAttachmentItem> ProcessBarTenderFileAsync(
            string filePath,
            string fileName,
            string ext,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            // Read bounded bytes once to eliminate TOCTOU race between size check and parsing,
            // then analyze from an isolated read-only temp copy so the original sample is never touched.
            var boundedBytes = await ReadBoundedBytesAsync(
                filePath,
                MaxBarTenderFileBytes,
                "BarTender 模板文件内容为空。",
                $"BarTender 模板文件超过大小上限（最大 {MaxBarTenderFileBytes / (1024 * 1024)} MB）。",
                ct).ConfigureAwait(false);

            var isolatedDir = Path.Combine(Path.GetTempPath(), "LabelCraftAiBtCopy_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(isolatedDir);
            var safeCopyName = string.IsNullOrWhiteSpace(fileName) ? "source" + ext : Path.GetFileName(fileName);
            var isolatedCopyPath = Path.Combine(isolatedDir, safeCopyName);

            BarTenderAnalysisResult analysis;
            Exception? primaryException = null;
            try
            {
                await File.WriteAllBytesAsync(isolatedCopyPath, boundedBytes, ct).ConfigureAwait(false);
                File.SetAttributes(isolatedCopyPath, FileAttributes.ReadOnly);

                analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(
                    isolatedCopyPath,
                    sdkProbe: _barTenderSdkProbe,
                    workspaceRootToExclude: null,
                    diagnosticLog: null);
            }
            catch (Exception ex)
            {
                primaryException = ex;
                throw;
            }
            finally
            {
                CleanupIsolatedDirectoryOrThrow(isolatedDir, primaryException);
            }

            var buildOutcome = BarTenderTemplateMigrationService.BuildDraft(
                analysis,
                new BarTenderDraftBuildOptions
                {
                    TemplateName = Path.GetFileNameWithoutExtension(fileName)
                });

            LabelTemplate? initialDraft = buildOutcome.IsValid ? buildOutcome.Draft?.Template : null;
            byte[]? draftPreviewPng = null;

            if (initialDraft != null && _renderer != null)
            {
                try
                {
                    var expanded = new ExpandedLabelData();
                    foreach (var field in initialDraft.Fields)
                    {
                        if (field != null && !string.IsNullOrEmpty(field.Id))
                        {
                            expanded.FieldValues[field.Id] = !string.IsNullOrWhiteSpace(field.DefaultValue)
                                ? field.DefaultValue
                                : field.DisplayName;
                        }
                    }

                    using var bmp = _renderer.RenderLabel(
                        initialDraft,
                        expanded,
                        buildOutcome.Draft?.Assets ?? new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase),
                        new RenderOptions
                        {
                            Dpi = 150,
                            Mode = RenderMode.Preview,
                            ThrowOnTextOverflow = false,
                            ThrowOnMissingFont = false,
                            ThrowOnLowBarcodeClarity = false,
                            ThrowOnBarcodeDataInvalid = false,
                            AllowEmptyBarcodePlaceholder = true
                        });
                    if (bmp != null && bmp.Width > 0 && bmp.Height > 0)
                    {
                        draftPreviewPng = EncodeBitmapAsPng(bmp);
                    }
                }
                catch
                {
                    // Preview rendering of initial migration draft is best-effort.
                }
            }

            var summaryPayload = new
            {
                sourceFileName = analysis.SourceFileName,
                sourceSha256 = analysis.SourceSha256,
                parseMode = analysis.ParseMode,
                isStructuredParsed = analysis.IsStructuredParsed,
                dimensionsExtracted = analysis.DimensionsExtracted,
                extractedPageMm = analysis.DimensionsExtracted
                    ? new
                    {
                        widthMm = analysis.DraftResult.DraftTemplate?.Template?.Page?.LabelWidthMm ?? 80.0,
                        heightMm = analysis.DraftResult.DraftTemplate?.Template?.Page?.LabelHeightMm ?? 50.0
                    }
                    : null,
                namedDataSources = analysis.DraftResult.ExtractedNamedDataSources,
                textObjectsCount = analysis.DraftResult.TextObjectCount,
                barcodeObjectsCount = analysis.DraftResult.BarcodeObjectCount,
                risks = analysis.DraftResult.Risks.Select(r => new
                {
                    objectName = r.ObjectName,
                    riskType = r.RiskType,
                    description = AiDiagnosticSanitizer.SanitizeText(r.Description, r.Description)
                }).ToList(),
                initialDraft = initialDraft
            };

            return new AiAttachmentItem
            {
                FileName = fileName,
                Extension = ext,
                Kind = AiAttachmentKind.BarTenderTemplate,
                MimeType = "application/x-bartender",
                BarTenderAnalysis = analysis,
                BarTenderInitialDraft = initialDraft,
                BarTenderDraftPreviewPng = draftPreviewPng,
                SampleSummaryText = JsonSerializer.Serialize(summaryPayload, TemplateEditingHelper.ModelJsonOptions)
            };
        }

        private async Task<AiAttachmentItem> ProcessDocumentFileAsync(
            string filePath,
            string fileName,
            string ext,
            CancellationToken ct)
        {
            var boundedBytes = await ReadBoundedBytesAsync(
                filePath,
                MaxDocumentFileBytes,
                "文档文件内容为空。",
                $"文档文件超过大小上限（最大 {MaxDocumentFileBytes / (1024 * 1024)} MB）。",
                ct).ConfigureAwait(false);

            string extracted;
            bool truncated;
            string mime;
            var detectedBarcodes = new List<DetectedBarcodeHint>();

            if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                (extracted, truncated, detectedBarcodes) = ExtractPdfTextAndBarcodes(boundedBytes, ct);
                mime = "application/pdf";
            }
            else if (string.Equals(ext, ".docx", StringComparison.OrdinalIgnoreCase))
            {
                (extracted, truncated, detectedBarcodes) = ExtractDocxTextAndBarcodes(boundedBytes, ct);
                mime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            }
            else
            {
                (extracted, truncated) = ExtractXlsxText(boundedBytes, ct);
                mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            }

            return new AiAttachmentItem
            {
                FileName = fileName,
                Extension = ext,
                Kind = AiAttachmentKind.DocumentFile,
                MimeType = mime,
                SampleSummaryText = extracted,
                IsSampleTruncated = truncated,
                DetectedBarcodes = detectedBarcodes
            };
        }

        private static (string Text, bool Truncated, List<DetectedBarcodeHint> DetectedBarcodes) ExtractPdfTextAndBarcodes(byte[] pdfBytes, CancellationToken ct)
        {
            try
            {
                using var doc = PdfDocument.Open(pdfBytes);
                var sb = new StringBuilder();
                var detectedBarcodes = new List<DetectedBarcodeHint>();
                var scannedImages = 0;
                var truncated = false;
                var totalPages = doc.NumberOfPages;
                var pageLimit = Math.Min(totalPages, MaxPdfPages);
                if (totalPages > MaxPdfPages)
                {
                    truncated = true;
                }

                for (var pageNum = 1; pageNum <= pageLimit; pageNum++)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = doc.GetPage(pageNum);

                    // Best-effort ZXing pre-scan of embedded PDF images (up to 4 images).
                    if (scannedImages < 4)
                    {
                        try
                        {
                            foreach (var img in page.GetImages())
                            {
                                if (scannedImages >= 4) break;
                                byte[]? imgBytes = null;
                                if (img.TryGetPng(out var pngBytes) && pngBytes != null && pngBytes.Length > 0)
                                {
                                    imgBytes = pngBytes;
                                }
                                else if (img.RawBytes.Length > 0 && img.RawBytes.Length <= MaxImageFileBytes)
                                {
                                    imgBytes = img.RawBytes.ToArray();
                                }

                                if (imgBytes != null)
                                {
                                    scannedImages++;
                                    detectedBarcodes.AddRange(ReferenceImageBarcodeScanner.ScanBytes(imgBytes));
                                }
                            }
                        }
                        catch
                        {
                        }
                    }

                    var pageText = (page.Text ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(pageText))
                    {
                        continue;
                    }

                    if (sb.Length > 0)
                    {
                        sb.AppendLine();
                    }

                    sb.AppendLine($"[第 {pageNum}/{totalPages} 页]");
                    sb.AppendLine(pageText);

                    if (sb.Length >= MaxDocumentExtractChars)
                    {
                        truncated = true;
                        break;
                    }
                }

                var result = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(result) && detectedBarcodes.Count == 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "PDF 中未提取到可选中文字（可能是纯图片扫描件），建议截图后 Ctrl+V 粘贴或转为图片上传。");
                }

                if (string.IsNullOrWhiteSpace(result) && detectedBarcodes.Count > 0)
                {
                    result = "（PDF 无文本层，已通过本地 ZXing 从内嵌图片识别出条码/二维码信息。）";
                }

                if (result.Length > MaxDocumentExtractChars)
                {
                    result = result.Substring(0, MaxDocumentExtractChars) + "\n...(内容已按上限截断)";
                    truncated = true;
                }

                return (result, truncated, detectedBarcodes);
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "PDF 文件已损坏、加密受限或格式不受支持，无法解读。");
            }
        }

        private static (string Text, bool Truncated, List<DetectedBarcodeHint> DetectedBarcodes) ExtractDocxTextAndBarcodes(byte[] docxBytes, CancellationToken ct)
        {
            try
            {
                using var ms = new MemoryStream(docxBytes, writable: false);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
                var docEntry = zip.GetEntry("word/document.xml");
                if (docEntry == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "Word (.docx) 缺少正文结构 word/document.xml，文件可能已损坏。");
                }

                var xdoc = LoadXmlEntrySafely(docEntry);
                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                var body = xdoc.Root?.Element(w + "body");
                if (body == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "Word (.docx) 正文结构无效。");
                }

                var sb = new StringBuilder();
                var truncated = false;

                foreach (var node in body.Elements())
                {
                    ct.ThrowIfCancellationRequested();
                    if (node.Name == w + "p")
                    {
                        var para = ExtractWordParagraphText(node, w);
                        if (!string.IsNullOrWhiteSpace(para))
                        {
                            sb.AppendLine(para);
                        }
                    }
                    else if (node.Name == w + "tbl")
                    {
                        foreach (var row in node.Elements(w + "tr"))
                        {
                            var cells = row.Elements(w + "tc")
                                .Select(tc => string.Join(" ", tc.Elements(w + "p").Select(p => ExtractWordParagraphText(p, w)).Where(s => !string.IsNullOrWhiteSpace(s))))
                                .ToList();
                            if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                            {
                                sb.AppendLine("| " + string.Join(" | ", cells) + " |");
                            }
                        }
                    }

                    if (sb.Length >= MaxDocumentExtractChars)
                    {
                        truncated = true;
                        break;
                    }
                }

                // Best-effort ZXing pre-scan of embedded word/media/* images (up to 4 images).
                var detectedBarcodes = new List<DetectedBarcodeHint>();
                var mediaEntries = zip.Entries
                    .Where(e => e.FullName.StartsWith("word/media/", StringComparison.OrdinalIgnoreCase)
                                && SupportedImageExtensions.Contains(Path.GetExtension(e.Name)))
                    .Take(4);
                foreach (var media in mediaEntries)
                {
                    try
                    {
                        if (media.Length > 0 && media.Length <= MaxImageFileBytes)
                        {
                            using var mediaStream = media.Open();
                            using var imgMs = new MemoryStream();
                            mediaStream.CopyTo(imgMs);
                            detectedBarcodes.AddRange(ReferenceImageBarcodeScanner.ScanBytes(imgMs.ToArray()));
                        }
                    }
                    catch
                    {
                    }
                }

                var result = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(result) && detectedBarcodes.Count == 0)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "Word (.docx) 文档中未提取到文字或条码内容。");
                }

                if (string.IsNullOrWhiteSpace(result) && detectedBarcodes.Count > 0)
                {
                    result = "（Word 文档无正文文字，已通过本地 ZXing 从内嵌图片识别出条码/二维码信息。）";
                }

                if (result.Length > MaxDocumentExtractChars)
                {
                    result = result.Substring(0, MaxDocumentExtractChars) + "\n...(内容已按上限截断)";
                    truncated = true;
                }

                return (result, truncated, detectedBarcodes);
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "Word (.docx) 文件已损坏或格式不受支持，无法解读。");
            }
        }

        private static string ExtractWordParagraphText(XElement paragraph, XNamespace w)
        {
            var sb = new StringBuilder();
            foreach (var desc in paragraph.Descendants())
            {
                if (desc.Name == w + "t")
                {
                    sb.Append(desc.Value);
                }
                else if (desc.Name == w + "tab")
                {
                    sb.Append('\t');
                }
                else if (desc.Name == w + "br" || desc.Name == w + "cr")
                {
                    sb.Append('\n');
                }
            }

            return sb.ToString().Trim();
        }

        private static (string Text, bool Truncated) ExtractXlsxText(byte[] xlsxBytes, CancellationToken ct)
        {
            try
            {
                using var ms = new MemoryStream(xlsxBytes, writable: false);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

                var sharedStrings = new List<string>();
                var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
                if (ssEntry != null)
                {
                    var ssDoc = LoadXmlEntrySafely(ssEntry);
                    var ns = ssDoc.Root?.GetDefaultNamespace() ?? XNamespace.None;
                    foreach (var si in ssDoc.Root?.Elements(ns + "si") ?? Enumerable.Empty<XElement>())
                    {
                        var text = string.Concat(si.Descendants(ns + "t").Select(t => t.Value));
                        sharedStrings.Add(text);
                    }
                }

                var sheetEntries = zip.Entries
                    .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (sheetEntries.Count == 0)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "Excel (.xlsx) 中未找到工作表数据。");
                }

                var sb = new StringBuilder();
                var truncated = sheetEntries.Count > MaxExcelSheets;
                foreach (var sheet in sheetEntries.Take(MaxExcelSheets))
                {
                    ct.ThrowIfCancellationRequested();
                    var sheetDoc = LoadXmlEntrySafely(sheet);
                    var ns = sheetDoc.Root?.GetDefaultNamespace() ?? XNamespace.None;
                    var sheetData = sheetDoc.Root?.Element(ns + "sheetData");
                    if (sheetData == null)
                    {
                        continue;
                    }

                    sb.AppendLine($"[{Path.GetFileNameWithoutExtension(sheet.Name)}]");
                    var rowCount = 0;
                    foreach (var row in sheetData.Elements(ns + "row"))
                    {
                        if (rowCount >= MaxExcelRowsPerSheet)
                        {
                            truncated = true;
                            break;
                        }

                        var values = new List<string>();
                        foreach (var cell in row.Elements(ns + "c"))
                        {
                            var cellType = cell.Attribute("t")?.Value;
                            string val;
                            if (string.Equals(cellType, "s", StringComparison.OrdinalIgnoreCase))
                            {
                                var idxStr = cell.Element(ns + "v")?.Value;
                                val = int.TryParse(idxStr, out var idx) && idx >= 0 && idx < sharedStrings.Count
                                    ? sharedStrings[idx]
                                    : string.Empty;
                            }
                            else if (string.Equals(cellType, "inlineStr", StringComparison.OrdinalIgnoreCase))
                            {
                                val = string.Concat(cell.Descendants(ns + "t").Select(t => t.Value));
                            }
                            else
                            {
                                val = cell.Element(ns + "v")?.Value ?? string.Empty;
                            }

                            values.Add(val.Trim());
                        }

                        if (values.Any(v => !string.IsNullOrWhiteSpace(v)))
                        {
                            sb.AppendLine(string.Join(" | ", values));
                            rowCount++;
                        }

                        if (sb.Length >= MaxDocumentExtractChars)
                        {
                            truncated = true;
                            break;
                        }
                    }

                    sb.AppendLine();
                    if (sb.Length >= MaxDocumentExtractChars)
                    {
                        truncated = true;
                        break;
                    }
                }

                var result = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(result))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "Excel (.xlsx) 中未提取到有效单元格内容。");
                }

                if (result.Length > MaxDocumentExtractChars)
                {
                    result = result.Substring(0, MaxDocumentExtractChars) + "\n...(内容已按上限截断)";
                    truncated = true;
                }

                return (result, truncated);
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "Excel (.xlsx) 文件已损坏或格式不受支持，无法解读。");
            }
        }

        private static XDocument LoadXmlEntrySafely(ZipArchiveEntry entry)
        {
            using var entryStream = entry.Open();
            using var bounded = new MemoryStream();
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxXmlEntryBytes)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "文档内部 XML 数据超过安全解压上限，已拒绝解析。");
                }

                bounded.Write(buffer, 0, read);
            }

            bounded.Position = 0;
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = MaxXmlEntryBytes
            };
            using var reader = XmlReader.Create(bounded, settings);
            return XDocument.Load(reader);
        }

        private static async Task<byte[]> ReadBoundedBytesAsync(
            string filePath,
            long maxBytes,
            string emptyMessage,
            string tooLargeMessage,
            CancellationToken ct)
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            if (fs.CanSeek && fs.Length > maxBytes)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, tooLargeMessage);
            }

            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            long totalRead = 0;
            while (true)
            {
                var read = await fs.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > maxBytes)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, tooLargeMessage);
                }

                ms.Write(buffer, 0, read);
            }

            if (totalRead == 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, emptyMessage);
            }

            return ms.ToArray();
        }

        internal static void CleanupIsolatedDirectoryOrThrow(string directoryPath, Exception? primaryException)
        {
            if (!Directory.Exists(directoryPath))
            {
                return;
            }

            Exception? lastError = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }

                    Directory.Delete(directoryPath, recursive: true);
                    if (!Directory.Exists(directoryPath))
                    {
                        return;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    if (attempt < 2)
                    {
                        Thread.Sleep(50);
                    }
                }
            }

            if (Directory.Exists(directoryPath) && primaryException == null)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InternalError,
                    "临时隔离副本清理失败，已中止本次附件处理。",
                    innerException: lastError);
            }
        }

        private static byte[] EncodeBitmapAsPng(SKBitmap bitmap)
        {
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static byte[] EncodeReferenceImagePng(SKBitmap bitmap)
        {
            if (bitmap.Width <= MaxReferenceImageEdgePx && bitmap.Height <= MaxReferenceImageEdgePx)
            {
                return EncodeBitmapAsPng(bitmap);
            }

            var scale = Math.Min(
                (double)MaxReferenceImageEdgePx / bitmap.Width,
                (double)MaxReferenceImageEdgePx / bitmap.Height);
            var targetW = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var targetH = Math.Max(1, (int)Math.Round(bitmap.Height * scale));

            using var resized = bitmap.Resize(new SKImageInfo(targetW, targetH), SKFilterQuality.Medium);
            return EncodeBitmapAsPng(resized ?? bitmap);
        }
    }
}
