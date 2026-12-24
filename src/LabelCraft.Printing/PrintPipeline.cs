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
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using LabelCraft.Rendering.Layout;

namespace LabelCraft.Printing
{
    public sealed class PrintPipelineRequest
    {
        public string TemplatePath { get; set; } = string.Empty;
        public LoadedTemplate? InMemoryTemplate { get; set; }
        public string? GlobalDataSourceStorePath { get; set; }
        public GlobalDataSourceDocument? InMemoryGlobalDataSources { get; set; }
        public string PrinterName { get; set; } = string.Empty;
        public PrintExecutionPlan Plan { get; set; } = new PrintExecutionPlan();
        public Dictionary<string, string>? SdkFieldValues { get; set; }
        public bool PersistManualInputs { get; set; } = true;
        public int ResultBatchSize { get; set; } = 500;
        public Action<IReadOnlyList<ExpandedLabelData>>? OnLabelBatchResolved { get; set; }
    }

    public sealed class PrintPipelineResult
    {
        public bool Submitted { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string? ErrorMessage { get; set; }
        public List<ValidationIssue> ValidationIssues { get; } = new List<ValidationIssue>();
        public int TotalLabelsSubmitted { get; set; }
        public bool SerialProgressPersisted { get; set; }
        public bool SubmissionAttempted { get; set; }
    }

    public sealed class PrintPipelineCanceledException : OperationCanceledException
    {
        public bool SerialProgressPersisted { get; }
        public bool SubmissionAttempted { get; }

        public PrintPipelineCanceledException(
            string message,
            bool serialProgressPersisted,
            bool submissionAttempted = false,
            Exception? innerException = null,
            CancellationToken token = default)
            : base(message, innerException, token)
        {
            SerialProgressPersisted = serialProgressPersisted;
            SubmissionAttempted = submissionAttempted;
        }
    }

    public sealed class PrintPipeline
    {
        private readonly ILabelTemplateRepository _repository;
        private readonly IGlobalDataSourceStore _globalDataSourceStore;
        private readonly ITemplateLockProvider _lockProvider;
        private readonly ILabelValidator _validator;
        private readonly IBatchDataExpander _expander;
        private readonly ILabelRenderer _renderer;
        private readonly IFontChecker _fontChecker;
        private readonly IPrintBackend _backend;
        private readonly IClock _clock;
        private readonly IDiagnosticLogger _logger;
        private readonly TimeSpan _lockTimeout;

        public PrintPipeline(
            ILabelTemplateRepository? repository = null,
            ITemplateLockProvider? lockProvider = null,
            ILabelValidator? validator = null,
            IBatchDataExpander? expander = null,
            ILabelRenderer? renderer = null,
            IFontChecker? fontChecker = null,
            IPrintBackend? backend = null,
            IClock? clock = null,
            IDiagnosticLogger? logger = null,
            TimeSpan? lockTimeout = null,
            IGlobalDataSourceStore? globalDataSourceStore = null)
        {
            _repository = repository ?? new AlblTemplateRepository();
            _lockProvider = lockProvider ?? new CrossProcessTemplateLockProvider();
            _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(15);
            _globalDataSourceStore = globalDataSourceStore ?? new FileGlobalDataSourceStore(lockProvider: _lockProvider, lockTimeout: _lockTimeout);
            _validator = validator ?? new LabelValidator(new SkiaTextOverflowEvaluator());
            _expander = expander ?? new BatchDataExpander();
            _renderer = renderer ?? new SkiaLabelRenderer(_expander, new ZXingBarcodeEncoder(), fontChecker);
            _fontChecker = fontChecker ?? new SkiaFontChecker();
            _logger = logger ?? new FileDiagnosticLogger();
            _backend = backend ?? new AutoRoutingPrintBackend(_renderer, _logger, _expander);
            _clock = clock ?? SystemClock.Instance;
        }

        public async Task<PrintPipelineResult> ExecuteAsync(PrintPipelineRequest request, CancellationToken ct = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var serialPersisted = false;
            var submissionAttempted = false;
            try
            {
                var isInMemoryDraft = request.InMemoryTemplate != null;
                var isSdkModeRequest = request.Plan.Mode == PrintMode.SdkFixedSerial;
                using (isInMemoryDraft ? null : await _lockProvider.AcquireAsync(request.TemplatePath, _lockTimeout, ct).ConfigureAwait(false))
                {
                    var rawLoaded = request.InMemoryTemplate ?? await _repository.LoadAsync(request.TemplatePath, ct).ConfigureAwait(false);
                    var hasGlobalRefs = GlobalDataSourceResolver.HasGlobalReferences(rawLoaded.Template);

                    string? resolvedGlobalPath = null;
                    IDisposable? globalLockHandle = null;
                    GlobalDataSourceDocument? globalDoc = null;

                    try
                    {
                        if (hasGlobalRefs)
                        {
                            if (request.InMemoryGlobalDataSources != null)
                            {
                                globalDoc = request.InMemoryGlobalDataSources;
                            }
                            else
                            {
                                // ADR-0008: fixed lock order Template Lock -> Global Store Lock to prevent deadlocks.
                                resolvedGlobalPath = _globalDataSourceStore.ResolveStorePath(request.GlobalDataSourceStorePath);
                                var readOnlyGlobal = isInMemoryDraft || isSdkModeRequest;
                                globalLockHandle = readOnlyGlobal && _lockProvider is IReadOnlyTemplateLockProvider roLock
                                    ? await roLock.AcquireReadOnlyAsync(resolvedGlobalPath, _lockTimeout, ct).ConfigureAwait(false)
                                    : await _lockProvider.AcquireAsync(resolvedGlobalPath, _lockTimeout, ct).ConfigureAwait(false);
                                globalDoc = await _globalDataSourceStore.LoadUnlockedAsync(resolvedGlobalPath, ct).ConfigureAwait(false);
                            }
                        }

                        var projected = GlobalDataSourceResolver.Project(rawLoaded.Template, rawLoaded.RuntimeState, globalDoc);
                        if (projected.MissingReferences.Count > 0)
                        {
                            var missingIssues = GlobalDataSourceResolver.BuildMissingValidationIssues(projected.MissingReferences);
                            var firstMissing = missingIssues[0];
                            _logger.LogError("PrintPipeline", firstMissing.ErrorCode.ToString(), firstMissing.Message);
                            var missingFail = new PrintPipelineResult
                            {
                                Submitted = false,
                                ErrorCode = firstMissing.ErrorCode,
                                ErrorMessage = firstMissing.Message
                            };
                            missingFail.ValidationIssues.AddRange(missingIssues);
                            return missingFail;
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

                        var media = _backend.QueryPrinterMedia(request.PrinterName);
                        if (media.IsAvailable && media.DpiX > 0 && media.DpiY > 0 && media.DpiX != media.DpiY)
                        {
                            var dpiMsg = $"当前打印机水平与垂直分辨率不一致（{media.DpiX}×{media.DpiY} dpi），暂不支持非等轴 DPI 打印。";
                            var dpiFail = new PrintPipelineResult
                            {
                                Submitted = false,
                                ErrorCode = LabelCraftErrorCode.PaperSizeUnavailable,
                                ErrorMessage = dpiMsg
                            };
                            dpiFail.ValidationIssues.Add(new ValidationIssue
                            {
                                ErrorCode = LabelCraftErrorCode.PaperSizeUnavailable,
                                Message = dpiMsg
                            });
                            return dpiFail;
                        }

                        // If SDK field values are provided, map them INSIDE the locks (no TOCTOU!)
                        var providedInputs = NormalizeDictKeysForProjection(request.Plan.ResolvedManualInputs, projected);
                        if (request.SdkFieldValues != null)
                        {
                            var mapError = TryMapSdkFieldValues(loaded.Template, request.SdkFieldValues, out providedInputs);
                            if (mapError != null)
                            {
                                return mapError;
                            }
                        }

                        var isSdkInputMode = request.SdkFieldValues != null || request.Plan.Mode == PrintMode.SdkFixedSerial;
                        var mergedManualInputs = MergeManualInputs(loaded, providedInputs, isSdkInputMode);
                        var printablePreCheckElements = TemplateLayerResolver.GetOrderedElementsForPrint(loaded.Template, mergedManualInputs);
                        var missingFonts = _fontChecker.FindMissingFonts(loaded.Template, printablePreCheckElements);
                        var preCheck = _validator.ValidateBeforeExpand(loaded.Template, media, mergedManualInputs, missingFonts);
                        if (!preCheck.IsValid)
                        {
                            var first = preCheck.Issues[0];
                            _logger.LogError("PrintPipeline", first.ErrorCode.ToString(), first.Message);
                            var fail = new PrintPipelineResult
                            {
                                Submitted = false,
                                ErrorCode = first.ErrorCode,
                                ErrorMessage = first.Message
                            };
                            fail.ValidationIssues.AddRange(preCheck.Issues);
                            return fail;
                        }

                        // Build effective plan with merged manual inputs and normalized global keys
                        var effectivePlan = new PrintExecutionPlan
                        {
                            Mode = request.Plan.Mode,
                            FixedQuantity = request.Plan.FixedQuantity,
                            SerialCount = request.Plan.SerialCount,
                            CopiesPerSerial = request.Plan.CopiesPerSerial,
                            ManualSerialStarts = NormalizeDictKeysForProjection(request.Plan.ManualSerialStarts, projected),
                            SerialRuleConfirmations = NormalizeDictKeysForProjection(CloneSerialRuleConfirmations(request.Plan.SerialRuleConfirmations), projected),
                            ResolvedManualInputs = mergedManualInputs
                        };

                        var targetDpi = media.DpiX > 0 ? media.DpiX : 203;
                        var renderValidateOptions = new RenderOptions
                        {
                            Dpi = targetDpi,
                            Mode = RenderMode.Print1bpp,
                            ThrowOnMissingFont = true,
                            ThrowOnTextOverflow = true
                        };

                        // Expand labels & validate each distinct label's text overflow + barcode validity/clarity
                        var allExpanded = new List<ExpandedLabelData>();
                        var batchBuffer = new List<ExpandedLabelData>();
                        var batchSize = request.ResultBatchSize > 0 ? request.ResultBatchSize : 500;
                        var validatedSignatures = new HashSet<string>(StringComparer.Ordinal);

                        foreach (var labelData in _expander.Expand(loaded.Template, loaded.RuntimeState, effectivePlan, _clock))
                        {
                            ct.ThrowIfCancellationRequested();

                            // Render-validate first label and any label whose resolved content (serial/date/time/segments) changes
                            var signature = PrintRowRunCompressor.ComputeLabelContentSignature(loaded.Template, _expander, labelData);
                            if (validatedSignatures.Add(signature))
                            {
                                using (_renderer.RenderLabel(loaded.Template, labelData, loaded.Assets, renderValidateOptions))
                                {
                                    // Disposed immediately; validates text overflow & barcode clarity
                                }
                            }

                            allExpanded.Add(labelData);
                        }

                        // Persist runtime state atomically BEFORE submitting to Windows print queue
                        var isSdkMode = effectivePlan.Mode == PrintMode.SdkFixedSerial;
                        if (!isInMemoryDraft && !isSdkMode && (effectivePlan.Mode == PrintMode.SerialIncrement || request.PersistManualInputs))
                        {
                            var updatedState = CloneRuntimeState(loaded.RuntimeState);
                            if (request.PersistManualInputs)
                            {
                                foreach (var kv in mergedManualInputs)
                                {
                                    updatedState.LastManualValues[kv.Key] = kv.Value;
                                }
                            }

                            var shouldPersistSerial = effectivePlan.Mode == PrintMode.SerialIncrement && allExpanded.Count > 0;
                            if (shouldPersistSerial)
                            {
                                var lastLabel = allExpanded[allExpanded.Count - 1];
                                foreach (var sf in loaded.Template.Fields.Where(f => f.SourceType == FieldSourceType.SerialNumber && f.SerialRule != null))
                                {
                                    if (lastLabel.SerialNumbersUsed.TryGetValue(sf.Id, out var lastNum))
                                    {
                                        var rule = sf.SerialRule!;
                                        int? persistedCopiesUsed = null;
                                        var effectiveCopies = rule.CopiesPerNumber.HasValue && rule.CopiesPerNumber.Value > 1
                                            ? rule.CopiesPerNumber.Value
                                            : Math.Max(1, effectivePlan.CopiesPerSerial);
                                        if (lastLabel.SerialCopiesUsed.TryGetValue(sf.Id, out var usedCopies) &&
                                            (rule.EffectiveCopiesPerNumber > 1 || (effectiveCopies > 1 && usedCopies < effectiveCopies)))
                                        {
                                            persistedCopiesUsed = usedCopies;
                                        }

                                        updatedState.SerialProgressMap[sf.Id] = new SerialProgress
                                        {
                                            LastUsedNumber = lastNum,
                                            RulePrefixSnapshot = rule.Prefix ?? string.Empty,
                                            RuleSuffixSnapshot = rule.Suffix ?? string.Empty,
                                            RuleDigitLengthSnapshot = rule.DigitLength,
                                            RequiresManualConfirmation = false,
                                            LastUsedDateLocal = lastLabel.TimestampSnapshot.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                                            CopiesUsed = persistedCopiesUsed,
                                            RuleDirectionSnapshot = rule.Direction != SerialDirection.Ascending ? rule.Direction : (SerialDirection?)null,
                                            RuleRadixSnapshot = rule.EffectiveRadix != 10 ? rule.EffectiveRadix : (int?)null,
                                            RuleResetAtSnapshot = rule.ResetAt,
                                            RuleCopiesPerNumberSnapshot = rule.EffectiveCopiesPerNumber != 1 ? rule.EffectiveCopiesPerNumber : (int?)null
                                        };
                                    }
                                }
                            }

                            if (!projected.HasGlobalReferences)
                            {
                                await _repository.SaveRuntimeStateAtomicAsync(request.TemplatePath, updatedState, ct).ConfigureAwait(false);
                                if (shouldPersistSerial)
                                {
                                    serialPersisted = true;
                                }
                            }
                            else
                            {
                                GlobalDataSourceResolver.SplitUpdatedRuntimeState(
                                    projected,
                                    updatedState,
                                    rawLoaded.RuntimeState,
                                    globalDoc ?? new GlobalDataSourceDocument(),
                                    out var nextLocalState,
                                    out var localChanged,
                                    out var nextGlobalStore,
                                    out var globalChanged);

                                if (localChanged)
                                {
                                    await _repository.SaveRuntimeStateAtomicAsync(request.TemplatePath, nextLocalState, ct).ConfigureAwait(false);
                                    if (shouldPersistSerial && rawLoaded.Template.Fields.Any(f => f.SourceType == FieldSourceType.SerialNumber))
                                    {
                                        serialPersisted = true;
                                    }
                                }

                                if (globalChanged && resolvedGlobalPath != null)
                                {
                                    await _globalDataSourceStore.SaveUnlockedAsync(resolvedGlobalPath, nextGlobalStore, ct).ConfigureAwait(false);
                                    if (shouldPersistSerial)
                                    {
                                        serialPersisted = true;
                                    }
                                }
                            }
                        }

                        // Pack into physical pages (Rows * Columns slots per page; equals Columns when Rows == 1)
                        var rows = _expander.PackIntoRows(allExpanded, loaded.Template.Page.SlotsPerPage).ToList();
                        ct.ThrowIfCancellationRequested();
                        submissionAttempted = true;
                        var submitResult = await _backend.SubmitAsync(new PrintJobContext
                        {
                            PrinterName = request.PrinterName,
                            DocumentName = string.IsNullOrWhiteSpace(loaded.Template.Name) ? "LabelCraft" : loaded.Template.Name,
                            Template = loaded.Template,
                            Assets = loaded.Assets,
                            Rows = rows,
                            TargetDpi = targetDpi,
                            DriverPhysicalOffsetXDots = media.PhysicalOffsetXDots,
                            DriverPhysicalOffsetYDots = media.PhysicalOffsetYDots,
                            DriverPaperWidthMm = media.PaperSizeAvailable ? media.PaperWidthMm : 0.0
                        }, ct).ConfigureAwait(false);

                        if (!submitResult.Submitted)
                        {
                            // Per REQ-PRT-02: NEVER roll back already-persisted serial progress on spooler failure!
                            _logger.LogError("PrintPipeline", submitResult.ErrorCode.ToString(), submitResult.ErrorMessage ?? "打印队列提交失败");
                            return new PrintPipelineResult
                            {
                                Submitted = false,
                                ErrorCode = submitResult.ErrorCode,
                                ErrorMessage = submitResult.ErrorMessage ?? "提交打印队列失败。",
                                SerialProgressPersisted = serialPersisted,
                                SubmissionAttempted = submissionAttempted
                            };
                        }

                        // Emit resolved label batches to SDK callback if requested (unwrap projected global field IDs)
                        if (request.OnLabelBatchResolved != null)
                        {
                            for (var i = 0; i < allExpanded.Count; i++)
                            {
                                batchBuffer.Add(UnwrapExpandedLabelIds(allExpanded[i], projected));
                                if (batchBuffer.Count >= batchSize)
                                {
                                    request.OnLabelBatchResolved(batchBuffer.ToList());
                                    batchBuffer.Clear();
                                }
                            }

                            if (batchBuffer.Count > 0)
                            {
                                request.OnLabelBatchResolved(batchBuffer.ToList());
                                batchBuffer.Clear();
                            }
                        }

                        _logger.LogInfo("PrintPipeline", $"Print job submitted: {allExpanded.Count} labels ({rows.Count} rows) to {request.PrinterName}.");
                        return new PrintPipelineResult
                        {
                            Submitted = true,
                            ErrorCode = LabelCraftErrorCode.None,
                            TotalLabelsSubmitted = allExpanded.Count,
                            SerialProgressPersisted = serialPersisted,
                            SubmissionAttempted = submissionAttempted
                        };
                    }
                    finally
                    {
                        globalLockHandle?.Dispose();
                    }
                }
            }
            catch (OperationCanceledException ex)
            {
                if (serialPersisted || submissionAttempted)
                {
                    string logDetail;
                    string safeMessage;
                    if (serialPersisted && submissionAttempted)
                    {
                        logDetail = "流水号进度已原子落盘，且已进入打印队列提交后被取消（提交结果不确定，已保存进度不回退）。";
                        safeMessage = "打印提交已取消，队列提交结果不确定，流水号进度已保存且不自动回退。";
                    }
                    else if (submissionAttempted)
                    {
                        logDetail = "已进入打印队列提交后被取消（提交结果不确定，未涉及流水号进度落盘）。";
                        safeMessage = "打印提交已取消，队列提交结果不确定，请检查打印机队列以防重复打印。";
                    }
                    else
                    {
                        logDetail = "流水号进度已原子落盘，但在提交打印队列前被取消（未提交打印队列，已保存进度不回退）。";
                        safeMessage = "打印已取消，未提交至打印队列，但流水号进度已保存且不自动回退。";
                    }

                    _logger.LogError(
                        "PrintPipeline",
                        LabelCraftErrorCode.SpoolerSubmitFailed.ToString(),
                        logDetail,
                        ex);
                    throw new PrintPipelineCanceledException(
                        safeMessage,
                        serialProgressPersisted: serialPersisted,
                        submissionAttempted: submissionAttempted,
                        innerException: ex,
                        token: ex.CancellationToken);
                }

                throw;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("PrintPipeline", ex.ErrorCode.ToString(), ex.Message);
                var result = new PrintPipelineResult
                {
                    Submitted = false,
                    ErrorCode = ex.ErrorCode,
                    ErrorMessage = ex.Message,
                    SerialProgressPersisted = serialPersisted,
                    SubmissionAttempted = submissionAttempted
                };
                result.ValidationIssues.Add(new ValidationIssue
                {
                    ErrorCode = ex.ErrorCode,
                    Message = ex.Message,
                    FieldName = ex.FieldName,
                    ElementId = ex.ElementId
                });
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError("PrintPipeline", LabelCraftErrorCode.InternalError.ToString(), "打印执行发生未预期异常。", ex);
                return new PrintPipelineResult
                {
                    Submitted = false,
                    ErrorCode = LabelCraftErrorCode.InternalError,
                    ErrorMessage = "打印处理发生内部错误，请查看本地诊断日志。",
                    SerialProgressPersisted = serialPersisted,
                    SubmissionAttempted = submissionAttempted
                };
            }
        }

        public static PrintPipelineResult? TryMapSdkFieldValues(
            LabelTemplate template,
            Dictionary<string, string> sdkFieldValues,
            out Dictionary<string, string> resolvedByFieldId)
        {
            resolvedByFieldId = new Dictionary<string, string>(StringComparer.Ordinal);
            var normalizedInput = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var kv in sdkFieldValues)
            {
                if (normalizedInput.ContainsKey(kv.Key))
                {
                    var res = new PrintPipelineResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SdkFieldDuplicateCase,
                        ErrorMessage = $"传入了大小写不同但同名的重复 SDK 字段：{kv.Key}。"
                    };
                    res.ValidationIssues.Add(new ValidationIssue
                    {
                        ErrorCode = res.ErrorCode,
                        FieldName = kv.Key,
                        Message = res.ErrorMessage
                    });
                    return res;
                }
                normalizedInput[kv.Key] = kv.Value ?? string.Empty;
            }

            var fieldsBySdkName = new Dictionary<string, List<TemplateField>>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in template.Fields)
            {
                if (field.SourceType != FieldSourceType.ManualInput || string.IsNullOrWhiteSpace(field.SdkFieldName))
                {
                    continue;
                }

                if (!fieldsBySdkName.TryGetValue(field.SdkFieldName!, out var bucket))
                {
                    bucket = new List<TemplateField>();
                    fieldsBySdkName[field.SdkFieldName!] = bucket;
                }
                bucket.Add(field);
            }

            foreach (var kv in normalizedInput)
            {
                if (!fieldsBySdkName.TryGetValue(kv.Key, out var targets))
                {
                    var res = new PrintPipelineResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SdkFieldUnknown,
                        ErrorMessage = $"模板中不存在指定的 SDK 字段名：{kv.Key}。"
                    };
                    res.ValidationIssues.Add(new ValidationIssue
                    {
                        ErrorCode = res.ErrorCode,
                        FieldName = kv.Key,
                        Message = res.ErrorMessage
                    });
                    return res;
                }

                foreach (var targetField in targets)
                {
                    resolvedByFieldId[targetField.Id] = kv.Value;
                }
            }

            return null;
        }

        public static Dictionary<string, string> MergeManualInputs(LoadedTemplate loaded, Dictionary<string, string> provided, bool isSdkMode)
        {
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in loaded.Template.Fields)
            {
                if (field.SourceType != FieldSourceType.ManualInput) continue;

                if (provided != null && provided.TryGetValue(field.Id, out var val))
                {
                    merged[field.Id] = val ?? string.Empty;
                }
                else if (isSdkMode && field.DefaultValue != null)
                {
                    // REQ-SDK-03 / TC-DS-08b: when external interface omits a variable, use configured DefaultValue even if LastManualValues exists.
                    merged[field.Id] = field.DefaultValue;
                }
                else if (loaded.RuntimeState.LastManualValues.TryGetValue(field.Id, out var lastVal))
                {
                    merged[field.Id] = lastVal ?? string.Empty;
                }
                else if (field.DefaultValue != null)
                {
                    merged[field.Id] = field.DefaultValue;
                }
                else
                {
                    merged[field.Id] = string.Empty;
                }
            }
            return merged;
        }

        private static Dictionary<string, SerialRuleConfirmation> CloneSerialRuleConfirmations(
            Dictionary<string, SerialRuleConfirmation>? source)
        {
            var clone = new Dictionary<string, SerialRuleConfirmation>(StringComparer.Ordinal);
            if (source == null)
            {
                return clone;
            }

            foreach (var kv in source)
            {
                if (kv.Value == null) continue;
                clone[kv.Key] = new SerialRuleConfirmation
                {
                    RulePrefix = kv.Value.RulePrefix,
                    RuleSuffix = kv.Value.RuleSuffix,
                    RuleDigitLength = kv.Value.RuleDigitLength,
                    RuleDirection = kv.Value.RuleDirection,
                    RuleRadix = kv.Value.RuleRadix,
                    RuleResetAt = kv.Value.RuleResetAt,
                    RuleCopiesPerNumber = kv.Value.RuleCopiesPerNumber,
                    ProgressLastUsedNumber = kv.Value.ProgressLastUsedNumber,
                    ProgressRulePrefixSnapshot = kv.Value.ProgressRulePrefixSnapshot,
                    ProgressRuleSuffixSnapshot = kv.Value.ProgressRuleSuffixSnapshot,
                    ProgressRuleDigitLengthSnapshot = kv.Value.ProgressRuleDigitLengthSnapshot,
                    ProgressRequiresManualConfirmation = kv.Value.ProgressRequiresManualConfirmation,
                    ProgressCopiesUsed = kv.Value.ProgressCopiesUsed,
                    ProgressRuleDirectionSnapshot = kv.Value.ProgressRuleDirectionSnapshot,
                    ProgressRuleRadixSnapshot = kv.Value.ProgressRuleRadixSnapshot,
                    ProgressRuleResetAtSnapshot = kv.Value.ProgressRuleResetAtSnapshot,
                    ProgressRuleCopiesPerNumberSnapshot = kv.Value.ProgressRuleCopiesPerNumberSnapshot
                };
            }

            return clone;
        }

        private static TemplateRuntimeState CloneRuntimeState(TemplateRuntimeState source)
        {
            var clone = new TemplateRuntimeState();
            foreach (var kv in source.LastManualValues)
            {
                clone.LastManualValues[kv.Key] = kv.Value;
            }
            foreach (var kv in source.SerialProgressMap)
            {
                clone.SerialProgressMap[kv.Key] = kv.Value.Clone();
            }
            return clone;
        }

        private static Dictionary<string, T> NormalizeDictKeysForProjection<T>(
            Dictionary<string, T>? source,
            ProjectedTemplateContext projected)
        {
            var dict = new Dictionary<string, T>(StringComparer.Ordinal);
            if (source == null) return dict;
            foreach (var kv in source)
            {
                if (projected.GlobalToProjectedId.TryGetValue(kv.Key, out var projectedId))
                {
                    dict[projectedId] = kv.Value;
                }
                else
                {
                    dict[kv.Key] = kv.Value;
                }
            }
            return dict;
        }

        private static ExpandedLabelData UnwrapExpandedLabelIds(ExpandedLabelData source, ProjectedTemplateContext projected)
        {
            if (!projected.HasGlobalReferences) return source;
            var unwrapped = new ExpandedLabelData
            {
                SequenceIndex = source.SequenceIndex,
                TimestampSnapshot = source.TimestampSnapshot
            };
            foreach (var kv in source.FieldValues)
            {
                var key = projected.ProjectedToGlobalId.TryGetValue(kv.Key, out var gid) ? gid : kv.Key;
                unwrapped.FieldValues[key] = kv.Value;
            }
            foreach (var kv in source.SerialNumbersUsed)
            {
                var key = projected.ProjectedToGlobalId.TryGetValue(kv.Key, out var gid) ? gid : kv.Key;
                unwrapped.SerialNumbersUsed[key] = kv.Value;
            }
            foreach (var kv in source.SerialCopiesUsed)
            {
                var key = projected.ProjectedToGlobalId.TryGetValue(kv.Key, out var gid) ? gid : kv.Key;
                unwrapped.SerialCopiesUsed[key] = kv.Value;
            }
            foreach (var kv in source.ElementValues)
            {
                unwrapped.ElementValues[kv.Key] = kv.Value;
            }
            foreach (var kv in source.ElementSegmentValues)
            {
                unwrapped.ElementSegmentValues[kv.Key] = kv.Value;
            }
            return unwrapped;
        }
    }
}
