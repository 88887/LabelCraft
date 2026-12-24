using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using LabelCraft.Rendering.Layout;
using SkiaSharp;

namespace LabelCraft.Sdk
{
    public sealed class LabelCraftClient : ILabelCraftClient
    {
        private readonly ILabelTemplateRepository _repository;
        private readonly IGlobalDataSourceStore _globalDataSourceStore;
        private readonly string? _defaultGlobalDataSourceStorePath;
        private readonly ITemplateLockProvider _lockProvider;
        private readonly ILabelValidator _validator;
        private readonly IBatchDataExpander _expander;
        private readonly ILabelRenderer _renderer;
        private readonly IFontChecker _fontChecker;
        private readonly IClock _clock;
        private readonly IDiagnosticLogger _logger;
        private readonly PrintPipeline _pipeline;
        private bool _disposed;

        public LabelCraftClient(
            ILabelTemplateRepository? repository = null,
            ITemplateLockProvider? lockProvider = null,
            IPrintBackend? backend = null,
            IClock? clock = null,
            IFontChecker? fontChecker = null,
            IDiagnosticLogger? logger = null,
            IGlobalDataSourceStore? globalDataSourceStore = null,
            string? globalDataSourceStorePath = null)
        {
            _repository = repository ?? new AlblTemplateRepository();
            _lockProvider = lockProvider ?? new CrossProcessTemplateLockProvider();
            _defaultGlobalDataSourceStorePath = string.IsNullOrWhiteSpace(globalDataSourceStorePath) ? null : globalDataSourceStorePath!.Trim();
            _globalDataSourceStore = globalDataSourceStore ?? new FileGlobalDataSourceStore(_defaultGlobalDataSourceStorePath, _lockProvider);
            _validator = new LabelValidator(new SkiaTextOverflowEvaluator());
            _expander = new BatchDataExpander();
            _fontChecker = fontChecker ?? new SkiaFontChecker();
            _renderer = new SkiaLabelRenderer(_expander, new ZXingBarcodeEncoder(), _fontChecker);
            _clock = clock ?? SystemClock.Instance;
            _logger = logger ?? new FileDiagnosticLogger();
            _pipeline = new PrintPipeline(
                repository: _repository,
                lockProvider: _lockProvider,
                validator: _validator,
                expander: _expander,
                renderer: _renderer,
                backend: backend,
                clock: _clock,
                fontChecker: _fontChecker,
                logger: _logger,
                globalDataSourceStore: _globalDataSourceStore);
        }

        public async Task<IReadOnlyList<TemplateFieldInfo>> GetTemplateFieldsAsync(
            string templatePath,
            CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var loaded = await _repository.LoadAsync(templatePath, ct).ConfigureAwait(false);
            var list = new List<TemplateFieldInfo>(loaded.Template.Fields.Count);
            foreach (var field in loaded.Template.Fields)
            {
                list.Add(new TemplateFieldInfo
                {
                    FieldId = field.Id,
                    DisplayName = field.DisplayName,
                    Description = field.Description,
                    SdkFieldName = field.SdkFieldName,
                    SourceType = field.SourceType,
                    IsRequired = field.IsRequired,
                    FixedLength = field.FixedLength,
                    DefaultValue = field.DefaultValue,
                    IsGlobal = false
                });
            }

            if (GlobalDataSourceResolver.HasGlobalReferences(loaded.Template))
            {
                var referencedIds = GlobalDataSourceResolver.CollectReferencedGlobalIds(loaded.Template);
                var globalDoc = await _globalDataSourceStore.LoadAsync(_defaultGlobalDataSourceStorePath, ct).ConfigureAwait(false);
                var byId = globalDoc.DataSources.ToDictionary(f => f.Id, StringComparer.Ordinal);
                foreach (var globalId in referencedIds)
                {
                    if (byId.TryGetValue(globalId, out var gf))
                    {
                        list.Add(new TemplateFieldInfo
                        {
                            FieldId = gf.Id,
                            DisplayName = gf.DisplayName,
                            Description = gf.Description,
                            SdkFieldName = gf.SdkFieldName,
                            SourceType = gf.SourceType,
                            IsRequired = gf.IsRequired,
                            FixedLength = gf.FixedLength,
                            DefaultValue = gf.DefaultValue,
                            IsGlobal = true
                        });
                    }
                }
            }

            return list;
        }

        public async Task<SdkPrintResult> PrintAsync(
            SdkPrintRequest request,
            Action<IReadOnlyList<PrintedLabelValues>>? onLabelBatchResolved = null,
            CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (request == null) throw new ArgumentNullException(nameof(request));

            if (request.Quantity <= 0)
            {
                return ErrorResult(LabelCraftErrorCode.QuantityInvalid, "打印数量必须为大于零的整数。");
            }

            // Execute through shared PrintPipeline in SdkFixedSerial mode:
            // SDK field mapping + validation + expansion all happen atomically INSIDE the template lock!
            Action<IReadOnlyList<ExpandedLabelData>>? pipelineCallback = null;
            if (onLabelBatchResolved != null)
            {
                pipelineCallback = batch =>
                {
                    var projected = new List<PrintedLabelValues>(batch.Count);
                    for (var i = 0; i < batch.Count; i++)
                    {
                        var item = batch[i];
                        projected.Add(new PrintedLabelValues
                        {
                            SequenceIndex = item.SequenceIndex,
                            TimestampSnapshot = item.TimestampSnapshot,
                            FieldValues = new Dictionary<string, string>(item.FieldValues, StringComparer.Ordinal)
                        });
                    }
                    onLabelBatchResolved(projected);
                };
            }

            var pipelineResult = await _pipeline.ExecuteAsync(new PrintPipelineRequest
            {
                TemplatePath = request.TemplatePath,
                GlobalDataSourceStorePath = request.GlobalDataSourceStorePath ?? _defaultGlobalDataSourceStorePath,
                PrinterName = request.PrinterName,
                SdkFieldValues = request.FieldValues ?? new Dictionary<string, string>(),
                PersistManualInputs = false, // TC-SDK-08: NEVER write back explicit SDK values
                ResultBatchSize = request.ResultBatchSize > 0 ? request.ResultBatchSize : 500,
                OnLabelBatchResolved = pipelineCallback,
                Plan = new PrintExecutionPlan
                {
                    Mode = PrintMode.SdkFixedSerial, // TC-SDK-09: NEVER increment or update serial progress
                    FixedQuantity = request.Quantity
                }
            }, ct).ConfigureAwait(false);

            var sdkResult = new SdkPrintResult
            {
                Submitted = pipelineResult.Submitted,
                ErrorCode = pipelineResult.ErrorCode,
                ErrorMessage = pipelineResult.ErrorMessage,
                TotalLabelsSubmitted = pipelineResult.TotalLabelsSubmitted
            };

            foreach (var issue in pipelineResult.ValidationIssues)
            {
                sdkResult.ValidationErrors.Add(new FieldValidationError
                {
                    ErrorCode = issue.ErrorCode,
                    FieldName = issue.FieldName,
                    ElementId = issue.ElementId,
                    Message = issue.Message
                });
            }

            return sdkResult;
        }

        public async Task<SdkPreviewResult> RenderPreviewAsync(
            SdkPreviewRequest request,
            CancellationToken ct = default)
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();

            if (request == null)
            {
                return PreviewErrorResult(LabelCraftErrorCode.InvalidArgument, "预览请求不能为空。");
            }

            if (string.IsNullOrWhiteSpace(request.TemplatePath))
            {
                return PreviewErrorResult(LabelCraftErrorCode.InvalidArgument, "模板文件路径不能为空。");
            }

            if (request.Dpi <= 0)
            {
                return PreviewErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（DPI）必须为大于零的整数。");
            }

            if (request.MaxWidthPx.HasValue && request.MaxWidthPx.Value <= 0)
            {
                return PreviewErrorResult(LabelCraftErrorCode.InvalidArgument, "缩略图最大宽度必须为大于零的整数。");
            }

            if (request.MaxHeightPx.HasValue && request.MaxHeightPx.Value <= 0)
            {
                return PreviewErrorResult(LabelCraftErrorCode.InvalidArgument, "缩略图最大高度必须为大于零的整数。");
            }

            var nonFatalErrors = new List<FieldValidationError>();

            try
            {
                var lockHandle = _lockProvider is IReadOnlyTemplateLockProvider readOnlyLockProvider
                    ? await readOnlyLockProvider.AcquireReadOnlyAsync(request.TemplatePath, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false)
                    : await _lockProvider.AcquireAsync(request.TemplatePath, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);

                using (lockHandle)
                {
                    ct.ThrowIfCancellationRequested();
                    var rawLoaded = await _repository.LoadAsync(request.TemplatePath, ct).ConfigureAwait(false);
                    var hasGlobalRefs = GlobalDataSourceResolver.HasGlobalReferences(rawLoaded.Template);
                    GlobalDataSourceDocument? globalDoc = null;
                    IDisposable? globalLockHandle = null;

                    try
                    {
                        if (hasGlobalRefs)
                        {
                            var resolvedGlobalPath = _globalDataSourceStore.ResolveStorePath(request.GlobalDataSourceStorePath ?? _defaultGlobalDataSourceStorePath);
                            globalLockHandle = _lockProvider is IReadOnlyTemplateLockProvider roLock
                                ? await roLock.AcquireReadOnlyAsync(resolvedGlobalPath, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false)
                                : await _lockProvider.AcquireAsync(resolvedGlobalPath, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                            globalDoc = await _globalDataSourceStore.LoadUnlockedAsync(resolvedGlobalPath, ct).ConfigureAwait(false);
                        }

                        var projected = GlobalDataSourceResolver.Project(rawLoaded.Template, rawLoaded.RuntimeState, globalDoc);
                        if (projected.MissingReferences.Count > 0)
                        {
                            var missingIssues = GlobalDataSourceResolver.BuildMissingValidationIssues(projected.MissingReferences);
                            if (request.StrictValidation)
                            {
                                var firstMissing = missingIssues[0];
                                _logger.LogError("SdkPreview", firstMissing.ErrorCode.ToString(), firstMissing.Message);
                                var strictFail = new SdkPreviewResult
                                {
                                    Succeeded = false,
                                    ErrorCode = firstMissing.ErrorCode,
                                    ErrorMessage = firstMissing.Message
                                };
                                foreach (var issue in missingIssues)
                                {
                                    strictFail.ValidationErrors.Add(new FieldValidationError
                                    {
                                        ErrorCode = issue.ErrorCode,
                                        FieldName = issue.FieldName,
                                        ElementId = issue.ElementId,
                                        Message = issue.Message
                                    });
                                }
                                return strictFail;
                            }

                            foreach (var issue in missingIssues)
                            {
                                nonFatalErrors.Add(new FieldValidationError
                                {
                                    ErrorCode = issue.ErrorCode,
                                    FieldName = issue.FieldName,
                                    ElementId = issue.ElementId,
                                    Message = issue.Message
                                });
                            }
                        }

                        var loaded = projected.HasGlobalReferences
                            ? new LoadedTemplate
                            {
                                Manifest = rawLoaded.Manifest,
                                Template = projected.EffectiveTemplate,
                                RuntimeState = projected.EffectiveRuntimeState,
                                Assets = rawLoaded.Assets,
                                PreviewPng = rawLoaded.PreviewPng
                            }
                            : rawLoaded;

                        // P3: distinguish caller-supplied extreme DPI overflow from corrupted template dimensions
                        if (IsDpiExceedingSafePixelRange(loaded.Template, request.Dpi))
                        {
                            return PreviewErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（DPI）超出可渲染像素尺寸范围。");
                        }

                        var mapError = PrintPipeline.TryMapSdkFieldValues(
                            loaded.Template,
                            request.FieldValues ?? new Dictionary<string, string>(),
                            out var providedInputs);
                        if (mapError != null)
                        {
                            var mappedFail = new SdkPreviewResult
                            {
                                Succeeded = false,
                                ErrorCode = mapError.ErrorCode,
                                ErrorMessage = mapError.ErrorMessage
                            };
                            foreach (var issue in mapError.ValidationIssues)
                            {
                                mappedFail.ValidationErrors.Add(new FieldValidationError
                                {
                                    ErrorCode = issue.ErrorCode,
                                    FieldName = issue.FieldName,
                                    ElementId = issue.ElementId,
                                    Message = issue.Message
                                });
                            }
                            return mappedFail;
                        }

                        var mergedManualInputs = PrintPipeline.MergeManualInputs(loaded, providedInputs, isSdkMode: true);
                        var printableElements = TemplateLayerResolver.GetOrderedElementsForPrint(loaded.Template, mergedManualInputs);
                        var missingFonts = _fontChecker.FindMissingFonts(loaded.Template, printableElements);

                        var virtualMedia = new PrinterMediaInfo
                        {
                            PrinterName = "LabelCraftPreviewVirtual",
                            IsAvailable = true,
                            DpiX = request.Dpi,
                            DpiY = request.Dpi,
                            PaperSizeAvailable = true,
                            PaperWidthMm = loaded.Template.Page?.EffectivePaperWidthMm ?? 0,
                            PaperHeightMm = loaded.Template.Page?.EffectivePaperHeightMm ?? 0
                        };

                        var preCheck = _validator.ValidateBeforeExpand(loaded.Template, virtualMedia, mergedManualInputs, missingFonts);

                        if (!preCheck.IsValid)
                        {
                            if (request.StrictValidation)
                            {
                                var first = preCheck.Issues[0];
                                _logger.LogError("SdkPreview", first.ErrorCode.ToString(), first.Message);
                                var strictFail = new SdkPreviewResult
                                {
                                    Succeeded = false,
                                    ErrorCode = first.ErrorCode,
                                    ErrorMessage = first.Message
                                };
                                foreach (var issue in preCheck.Issues)
                                {
                                    strictFail.ValidationErrors.Add(new FieldValidationError
                                    {
                                        ErrorCode = issue.ErrorCode,
                                        FieldName = issue.FieldName,
                                        ElementId = issue.ElementId,
                                        Message = issue.Message
                                    });
                                }
                                return strictFail;
                            }

                            var hardError = preCheck.Issues.FirstOrDefault(i => !IsNonFatalPreviewPreCheckIssue(i.ErrorCode));
                            if (hardError != null)
                            {
                                _logger.LogError("SdkPreview", hardError.ErrorCode.ToString(), hardError.Message);
                                var hardFail = new SdkPreviewResult
                                {
                                    Succeeded = false,
                                    ErrorCode = hardError.ErrorCode,
                                    ErrorMessage = hardError.Message
                                };
                                foreach (var issue in preCheck.Issues)
                                {
                                    hardFail.ValidationErrors.Add(new FieldValidationError
                                    {
                                        ErrorCode = issue.ErrorCode,
                                        FieldName = issue.FieldName,
                                        ElementId = issue.ElementId,
                                        Message = issue.Message
                                    });
                                }
                                return hardFail;
                            }

                            foreach (var issue in preCheck.Issues)
                            {
                                nonFatalErrors.Add(new FieldValidationError
                                {
                                    ErrorCode = issue.ErrorCode,
                                    FieldName = issue.FieldName,
                                    ElementId = issue.ElementId,
                                    Message = issue.Message
                                });
                            }
                        }

                        var plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SdkFixedSerial,
                            FixedQuantity = 1,
                            ResolvedManualInputs = mergedManualInputs,
                            OnNonFatalElementLengthMismatch = request.StrictValidation
                                ? (Action<LabelCraftErrorCode, string, string?>?)null
                                : (code, msg, elementId) => nonFatalErrors.Add(new FieldValidationError
                                {
                                    ErrorCode = code,
                                    ElementId = elementId,
                                    Message = msg
                                })
                        };

                        ct.ThrowIfCancellationRequested();
                        var expanded = _expander.Expand(loaded.Template, loaded.RuntimeState, plan, _clock).FirstOrDefault();
                        if (expanded == null)
                        {
                            return PreviewErrorResult(LabelCraftErrorCode.TemplateCorrupted, "无法展开模板预览数据。");
                        }

                        var renderOptions = new RenderOptions
                        {
                            Dpi = request.Dpi,
                            Mode = request.Use1bpp ? RenderMode.Print1bpp : RenderMode.Preview,
                            ThrowOnMissingFont = true,
                            ThrowOnTextOverflow = request.StrictValidation,
                            ThrowOnLowBarcodeClarity = request.StrictValidation,
                            ThrowOnBarcodeDataInvalid = true,
                            AllowEmptyBarcodePlaceholder = !request.StrictValidation,
                            OnNonFatalIssue = request.StrictValidation
                                ? (Action<LabelCraftErrorCode, string, string?>?)null
                                : (code, msg, elementId) =>
                                {
                                    if (nonFatalErrors.Any(e => e.ErrorCode == code && string.Equals(e.ElementId, elementId, StringComparison.Ordinal)))
                                    {
                                        return;
                                    }
                                    nonFatalErrors.Add(new FieldValidationError
                                    {
                                        ErrorCode = code,
                                        ElementId = elementId,
                                        Message = msg
                                    });
                                }
                        };

                        ct.ThrowIfCancellationRequested();
                        using (var rendered = _renderer.RenderLabel(loaded.Template, expanded, loaded.Assets, renderOptions))
                        {
                            SKBitmap? resized = null;
                            try
                            {
                                var finalBitmap = rendered;
                                var srcW = rendered.Width;
                                var srcH = rendered.Height;
                                double scale = 1.0;

                                if (request.MaxWidthPx.HasValue)
                                {
                                    scale = Math.Min(scale, (double)request.MaxWidthPx.Value / srcW);
                                }

                                if (request.MaxHeightPx.HasValue)
                                {
                                    scale = Math.Min(scale, (double)request.MaxHeightPx.Value / srcH);
                                }

                                if (scale < 1.0)
                                {
                                    var targetW = Math.Max(1, (int)Math.Floor(srcW * scale));
                                    var targetH = Math.Max(1, (int)Math.Floor(srcH * scale));
                                    if (request.MaxWidthPx.HasValue && targetW > request.MaxWidthPx.Value)
                                    {
                                        targetW = request.MaxWidthPx.Value;
                                    }
                                    if (request.MaxHeightPx.HasValue && targetH > request.MaxHeightPx.Value)
                                    {
                                        targetH = request.MaxHeightPx.Value;
                                    }

                                    var targetInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
                                    resized = rendered.Resize(targetInfo, request.Use1bpp ? SKFilterQuality.Medium : SKFilterQuality.High);
                                    if (resized == null)
                                    {
                                        return PreviewErrorResult(LabelCraftErrorCode.InternalError, "缩略图缩放失败，请查看本地诊断日志。");
                                    }

                                    if (request.Use1bpp)
                                    {
                                        SkiaLabelRenderer.BinarizeInPlace(resized);
                                    }

                                    finalBitmap = resized;
                                }

                                byte[] pngBytes;
                                using (var image = SKImage.FromBitmap(finalBitmap))
                                using (var encoded = image.Encode(SKEncodedImageFormat.Png, 100))
                                {
                                    if (encoded == null)
                                    {
                                        return PreviewErrorResult(LabelCraftErrorCode.InternalError, "预览图 PNG 编码失败，请查看本地诊断日志。");
                                    }
                                    pngBytes = encoded.ToArray();
                                }

                                var resolvedFieldValues = new Dictionary<string, string>(StringComparer.Ordinal);
                                foreach (var kv in expanded.FieldValues)
                                {
                                    var unwrappedKey = projected.ProjectedToGlobalId.TryGetValue(kv.Key, out var gid) ? gid : kv.Key;
                                    resolvedFieldValues[unwrappedKey] = kv.Value;
                                }

                                var ok = new SdkPreviewResult
                                {
                                    Succeeded = true,
                                    ErrorCode = LabelCraftErrorCode.None,
                                    PngBytes = pngBytes,
                                    WidthPx = finalBitmap.Width,
                                    HeightPx = finalBitmap.Height,
                                    ResolvedFieldValues = resolvedFieldValues
                                };
                                ok.ValidationErrors.AddRange(nonFatalErrors);
                                return ok;
                            }
                            finally
                            {
                                resized?.Dispose();
                            }
                        }
                    }
                    finally
                    {
                        globalLockHandle?.Dispose();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("SdkPreview", ex.ErrorCode.ToString(), ex.Message);
                var fail = PreviewErrorResult(ex.ErrorCode, ex.Message, ex.FieldName, ex.ElementId);
                if (nonFatalErrors.Count > 0)
                {
                    fail.ValidationErrors.AddRange(nonFatalErrors);
                }
                return fail;
            }
            catch (Exception ex)
            {
                _logger.LogError("SdkPreview", LabelCraftErrorCode.InternalError.ToString(), "预览生成发生未预期异常。", ex);
                return PreviewErrorResult(LabelCraftErrorCode.InternalError, "预览生成发生内部错误，请查看本地诊断日志。");
            }
        }

        private static bool IsDpiExceedingSafePixelRange(LabelTemplate? template, int dpi)
        {
            if (template?.Page == null || dpi <= 0)
            {
                return false;
            }

            const double maxSafePixels = int.MaxValue / 4.0;
            var page = template.Page;
            var pageMmValid = !double.IsNaN(page.LabelWidthMm) && !double.IsInfinity(page.LabelWidthMm) && page.LabelWidthMm > 0
                && !double.IsNaN(page.LabelHeightMm) && !double.IsInfinity(page.LabelHeightMm) && page.LabelHeightMm > 0
                && page.Rows >= 1
                && page.Columns >= 1
                && page.SlotsPerPageLong <= PageSetup.MaxSlotsPerPage
                && Enum.IsDefined(typeof(PageOrientation), page.Orientation)
                && Enum.IsDefined(typeof(LabelPageShape), page.LabelShape)
                && Enum.IsDefined(typeof(PagePrintOrder), page.PrintOrder)
                && !double.IsNaN(page.CornerRadiusMm) && !double.IsInfinity(page.CornerRadiusMm) && page.CornerRadiusMm >= 0
                && page.CornerRadiusMm <= (Math.Min(page.LabelWidthMm, page.LabelHeightMm) / 2.0) + 1e-6
                && !double.IsNaN(page.ColumnGapMm) && !double.IsInfinity(page.ColumnGapMm) && page.ColumnGapMm >= 0
                && !double.IsNaN(page.RowGapMm) && !double.IsInfinity(page.RowGapMm) && page.RowGapMm >= 0
                && !double.IsNaN(page.MarginLeftMm) && !double.IsInfinity(page.MarginLeftMm) && page.MarginLeftMm >= 0
                && !double.IsNaN(page.MarginRightMm) && !double.IsInfinity(page.MarginRightMm) && page.MarginRightMm >= 0
                && !double.IsNaN(page.MarginTopMm) && !double.IsInfinity(page.MarginTopMm) && page.MarginTopMm >= 0
                && !double.IsNaN(page.MarginBottomMm) && !double.IsInfinity(page.MarginBottomMm) && page.MarginBottomMm >= 0
                && !double.IsNaN(page.TotalRowWidthMm) && !double.IsInfinity(page.TotalRowWidthMm) && page.TotalRowWidthMm > 0
                && !double.IsNaN(page.TotalPaperWidthMm) && !double.IsInfinity(page.TotalPaperWidthMm) && page.TotalPaperWidthMm > 0
                && !double.IsNaN(page.TotalPaperHeightMm) && !double.IsInfinity(page.TotalPaperHeightMm) && page.TotalPaperHeightMm > 0;

            if (pageMmValid)
            {
                var effectiveDims = PageLayoutGeometry.GetEffectiveDimensionsMm(page);
                var rowPx = effectiveDims.PaperWidthMm / 25.4 * dpi;
                var paperHPx = effectiveDims.PaperHeightMm / 25.4 * dpi;
                var labelWPx = page.LabelWidthMm / 25.4 * dpi;
                var labelHPx = page.LabelHeightMm / 25.4 * dpi;
                if (double.IsNaN(rowPx) || double.IsInfinity(rowPx) || rowPx > maxSafePixels
                    || double.IsNaN(paperHPx) || double.IsInfinity(paperHPx) || paperHPx > maxSafePixels
                    || double.IsNaN(labelWPx) || double.IsInfinity(labelWPx) || labelWPx > maxSafePixels
                    || double.IsNaN(labelHPx) || double.IsInfinity(labelHPx) || labelHPx > maxSafePixels)
                {
                    return true;
                }
            }

            if (template.CalibrationOffset != null)
            {
                var ox = template.CalibrationOffset.OffsetXMm;
                var oy = template.CalibrationOffset.OffsetYMm;
                if (!double.IsNaN(ox) && !double.IsInfinity(ox) && !double.IsNaN(oy) && !double.IsInfinity(oy))
                {
                    var oxPx = Math.Abs(ox) / 25.4 * dpi;
                    var oyPx = Math.Abs(oy) / 25.4 * dpi;
                    if (double.IsNaN(oxPx) || double.IsInfinity(oxPx) || oxPx > maxSafePixels
                        || double.IsNaN(oyPx) || double.IsInfinity(oyPx) || oyPx > maxSafePixels)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsNonFatalPreviewPreCheckIssue(LabelCraftErrorCode code)
        {
            return code == LabelCraftErrorCode.FieldRequiredEmpty
                || code == LabelCraftErrorCode.FieldLengthMismatch
                || code == LabelCraftErrorCode.TextOverflow;
        }

        private static SdkPreviewResult PreviewErrorResult(
            LabelCraftErrorCode code,
            string message,
            string? fieldName = null,
            string? elementId = null)
        {
            var res = new SdkPreviewResult
            {
                Succeeded = false,
                ErrorCode = code,
                ErrorMessage = message,
                PngBytes = null,
                WidthPx = 0,
                HeightPx = 0
            };
            res.ValidationErrors.Add(new FieldValidationError
            {
                ErrorCode = code,
                FieldName = fieldName,
                ElementId = elementId,
                Message = message
            });
            return res;
        }

        public void Dispose()
        {
            _disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(LabelCraftClient));
            }
        }

        private static SdkPrintResult ErrorResult(
            LabelCraftErrorCode code,
            string message,
            string? fieldName = null,
            string? elementId = null)
        {
            var res = new SdkPrintResult
            {
                Submitted = false,
                ErrorCode = code,
                ErrorMessage = message
            };
            res.ValidationErrors.Add(new FieldValidationError
            {
                ErrorCode = code,
                FieldName = fieldName,
                ElementId = elementId,
                Message = message
            });
            return res;
        }
    }
}
