using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Ai.Models;
using AutoLabel.Ai.Security;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Editing;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;
using AutoLabel.Rendering;
using SkiaSharp;

namespace AutoLabel.Ai.Attachments
{
    public sealed class AiAttachmentProcessor
    {
        public const long MaxImageFileBytes = 5 * 1024 * 1024;
        public const long MaxSampleFileBytes = 2 * 1024 * 1024;
        public const long MaxBarTenderFileBytes = 20 * 1024 * 1024;
        public const int MaxSampleLines = 30;
        public const int MaxSampleChars = 4096;
        public const int MaxReferenceImageEdgePx = 1280;

        private static readonly HashSet<string> SupportedImageExtensions = new HashSet<string>(
            new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedSampleExtensions = new HashSet<string>(
            new[] { ".csv", ".txt", ".json", ".albl" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedBarTenderExtensions = new HashSet<string>(
            new[] { ".btw", ".xml" },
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
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "图片附件用途只能为参考图或内嵌 Logo。");
            }

            if (rawBytes == null || rawBytes.Length == 0)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "图片内容为空。");
            }

            if (rawBytes.Length > MaxImageFileBytes)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.InvalidArgument,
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
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"不支持的图片格式：{ext}。");
            }

            using var decoded = SKBitmap.Decode(rawBytes);
            if (decoded == null || decoded.Width <= 0 || decoded.Height <= 0)
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "图片文件已损坏或无法解码，已拒绝导入。");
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
            return new AiAttachmentItem
            {
                FileName = safeName,
                Extension = ext,
                Kind = AiAttachmentKind.ReferenceImage,
                MimeType = "image/png",
                ImageBytes = refPng,
                ImageWidthPx = decoded.Width,
                ImageHeightPx = decoded.Height
            };
        }

        public async Task<AiAttachmentItem> ProcessFileAsync(
            string filePath,
            AiAttachmentKind? preferredImageKind = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateNotFound, "指定的附件文件不存在。");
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

            throw new AutoLabelException(
                AutoLabelErrorCode.InvalidArgument,
                $"不支持的附件类型（{ext}）。仅支持图片、.csv/.txt/.json/.albl 及 .btw/.xml。");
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

            if (string.Equals(ext, ".albl", StringComparison.OrdinalIgnoreCase))
            {
                var isolatedDir = Path.Combine(Path.GetTempPath(), "AutoLabelAiSampleCopy_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(isolatedDir);
                var isolatedAlblPath = Path.Combine(isolatedDir, "sample.albl");
                LoadedTemplate loaded;
                Exception? primaryException = null;
                try
                {
                    await File.WriteAllBytesAsync(isolatedAlblPath, boundedBytes, ct).ConfigureAwait(false);
                    // Fail-closed load via repository on isolated bounded copy: corrupted or higher schema version will throw AutoLabelException.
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
                    MimeType = "application/vnd.autolabel+json",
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
                    throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "JSON 样本文件语法损坏，无法解析。");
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

            var isolatedDir = Path.Combine(Path.GetTempPath(), "AutoLabelAiBtCopy_" + Guid.NewGuid().ToString("N"));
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
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, tooLargeMessage);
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
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, tooLargeMessage);
                }

                ms.Write(buffer, 0, read);
            }

            if (totalRead == 0)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, emptyMessage);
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
                throw new AutoLabelException(
                    AutoLabelErrorCode.InternalError,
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
