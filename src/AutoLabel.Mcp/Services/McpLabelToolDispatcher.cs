using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Diagnostics;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;
using AutoLabel.Core.Validation;
using AutoLabel.Mcp.Protocol;
using AutoLabel.Mcp.Security;
using AutoLabel.Printing;
using AutoLabel.Printing.Backends;
using AutoLabel.Rendering;
using AutoLabel.Rendering.Barcodes;
using AutoLabel.Rendering.Fonts;
using SkiaSharp;

namespace AutoLabel.Mcp.Services
{
    public sealed class McpLabelToolDispatcher : IMcpToolDispatcher
    {
        private static readonly JsonSerializerOptions OutputJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly JsonSerializerOptions InputJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly Dictionary<string, HashSet<string>> ToolAllowedProperties = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["get_label_schema"] = new HashSet<string>(StringComparer.Ordinal),
            ["list_printers"] = new HashSet<string>(StringComparer.Ordinal),
            ["inspect_label"] = new HashSet<string>(new[] { "templatePath" }, StringComparer.Ordinal),
            ["create_label"] = new HashSet<string>(new[] { "templatePath", "template", "overwrite", "previewDpi", "previewFieldValues" }, StringComparer.Ordinal),
            ["update_label"] = new HashSet<string>(new[] { "templatePath", "expectedDesignFingerprint", "expectedTemplateId", "patch", "previewDpi", "previewFieldValues" }, StringComparer.Ordinal),
            ["render_label_preview"] = new HashSet<string>(new[] { "templatePath", "fieldValues", "dpi", "maxWidthPx", "maxHeightPx", "use1bpp", "strictValidation" }, StringComparer.Ordinal),
            ["print_label"] = new HashSet<string>(new[] { "templatePath", "printerName", "mode", "fixedQuantity", "serialCount", "copiesPerSerial", "fieldValues", "manualSerialStarts", "serialRuleConfirmations", "persistManualInputs" }, StringComparer.Ordinal),
            ["analyze_bartender_template"] = new HashSet<string>(new[] { "sourcePath" }, StringComparer.Ordinal),
            ["convert_bartender_template"] = new HashSet<string>(new[]
            {
                "sourcePath",
                "outputPath",
                "templateName",
                "labelWidthMm",
                "labelHeightMm",
                "includeSerialField",
                "serialFieldName",
                "serialPrefix",
                "serialSuffix",
                "serialDigitLength",
                "initialSerialStart",
                "overwrite",
                "previewDpi"
            }, StringComparer.Ordinal)
        };

        private static readonly HashSet<string> PatchAllowedProperties = new HashSet<string>(
            new[] { "name", "page", "calibrationOffset", "upsertFields", "removeFieldIds", "upsertElements", "patchElements", "removeElementIds" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> PatchPageAllowedProperties = new HashSet<string>(
            new[] { "labelWidthMm", "labelHeightMm", "columns", "columnGapMm", "rowGapMm" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> PatchCalibrationOffsetAllowedProperties = new HashSet<string>(
            new[] { "offsetXMm", "offsetYMm" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> CommonElementPatchProperties = new HashSet<string>(
            new[] { "id", "name", "xMm", "yMm", "widthMm", "heightMm", "zIndex", "rotation" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> TextElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "fontFamily", "fontSizePt", "isBold", "isItalic", "alignment", "lineSpacing", "wordWrap", "text", "segments" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> BarcodeElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "symbology", "showHumanReadableText", "hriPosition", "hriFontSizePt", "hriFontFamily", "xDimensionMm", "wideToNarrowRatio", "qrErrorCorrection", "textEncoding", "text", "segments" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> LineElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "strokeThicknessMm", "isHorizontal" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> RectElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "strokeThicknessMm", "cornerRadiusMm", "shapeKind", "dashStyle", "isFilled", "innerRatio", "adjustRatio1", "adjustRatio2", "sides", "arcStartAngleDeg", "arcSweepAngleDeg", "arcClosure", "isDoubleArrow" }),
            StringComparer.Ordinal);

        private static readonly HashSet<string> ImageElementPatchProperties = new HashSet<string>(
            CommonElementPatchProperties.Concat(new[] { "keepAspectRatio" }),
            StringComparer.Ordinal);

        private readonly IWorkspacePathGuard _pathGuard;
        private readonly ILabelTemplateRepository _repository;
        private readonly ITemplateLockProvider _lockProvider;
        private readonly ILabelValidator _validator;
        private readonly IBatchDataExpander _expander;
        private readonly ILabelRenderer _renderer;
        private readonly IFontChecker _fontChecker;
        private readonly IPrintBackend _printBackend;
        private readonly IPrinterEnumerator _printerEnumerator;
        private readonly IClock _clock;
        private readonly IDiagnosticLogger _logger;
        private readonly IBarTenderSdkProbe _barTenderSdkProbe;
        private readonly PrintPipeline _printPipeline;
        private readonly TimeSpan _lockTimeout;
        private readonly IReadOnlyList<McpToolDefinition> _toolDefinitions;
        private readonly HashSet<string> _toolNames;

        public McpLabelToolDispatcher(
            IWorkspacePathGuard pathGuard,
            ILabelTemplateRepository? repository = null,
            ITemplateLockProvider? lockProvider = null,
            ILabelValidator? validator = null,
            IBatchDataExpander? expander = null,
            ILabelRenderer? renderer = null,
            IFontChecker? fontChecker = null,
            IPrintBackend? printBackend = null,
            IPrinterEnumerator? printerEnumerator = null,
            IClock? clock = null,
            IDiagnosticLogger? logger = null,
            TimeSpan? lockTimeout = null,
            IBarTenderSdkProbe? barTenderSdkProbe = null)
        {
            _pathGuard = pathGuard ?? throw new ArgumentNullException(nameof(pathGuard));
            _repository = repository ?? new AlblTemplateRepository();
            _lockProvider = lockProvider ?? new CrossProcessTemplateLockProvider();
            _validator = validator ?? new LabelValidator();
            _expander = expander ?? new BatchDataExpander();
            _fontChecker = fontChecker ?? new SkiaFontChecker();
            _renderer = renderer ?? new SkiaLabelRenderer(_expander, new ZXingBarcodeEncoder(), _fontChecker);
            _printBackend = printBackend ?? new WindowsDriverPrintBackend(_renderer);
            _printerEnumerator = printerEnumerator ?? new WindowsPrinterEnumerator(_printBackend);
            _clock = clock ?? SystemClock.Instance;
            _logger = logger ?? new FileDiagnosticLogger();
            _barTenderSdkProbe = barTenderSdkProbe ?? LocalBarTender2016SdkProbe.Instance;
            _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(15);

            _printPipeline = new PrintPipeline(
                repository: _repository,
                lockProvider: new GuardedTemplateLockProvider(_lockProvider, _pathGuard),
                validator: _validator,
                expander: _expander,
                renderer: _renderer,
                fontChecker: _fontChecker,
                backend: _printBackend,
                clock: _clock,
                logger: _logger,
                lockTimeout: _lockTimeout);

            _toolDefinitions = McpToolSchemas.CreateToolDefinitions();
            _toolNames = new HashSet<string>(_toolDefinitions.Select(t => t.Name), StringComparer.Ordinal);
        }

        public IReadOnlyList<McpToolDefinition> ListTools() => _toolDefinitions;

        public bool HasTool(string name) => !string.IsNullOrEmpty(name) && _toolNames.Contains(name);

        public async Task<McpToolCallResult> CallToolAsync(string name, JsonElement? arguments, CancellationToken ct)
        {
            try
            {
                ValidateToolTopLevelArguments(name, arguments);

                return name switch
                {
                    "get_label_schema" => HandleGetLabelSchema(),
                    "inspect_label" => await HandleInspectLabelAsync(arguments, ct).ConfigureAwait(false),
                    "create_label" => await HandleCreateLabelAsync(arguments, ct).ConfigureAwait(false),
                    "update_label" => await HandleUpdateLabelAsync(arguments, ct).ConfigureAwait(false),
                    "render_label_preview" => await HandleRenderLabelPreviewAsync(arguments, ct).ConfigureAwait(false),
                    "list_printers" => HandleListPrinters(),
                    "print_label" => await HandlePrintLabelAsync(arguments, ct).ConfigureAwait(false),
                    "analyze_bartender_template" => HandleAnalyzeBarTenderTemplate(arguments, ct),
                    "convert_bartender_template" => await HandleConvertBarTenderTemplateAsync(arguments, ct).ConfigureAwait(false),
                    _ => CreateErrorResult(AutoLabelErrorCode.InvalidArgument, $"未知工具：{name}")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (AutoLabelException ex)
            {
                _logger.LogError("McpTools", ex.ErrorCode.ToString(), ex.Message);
                return CreateErrorResult(ex.ErrorCode, ex.Message, fieldName: ex.FieldName, elementId: ex.ElementId);
            }
            catch (JsonException ex)
            {
                _logger.LogError("McpTools", AutoLabelErrorCode.InvalidArgument.ToString(), "工具参数 JSON 格式非法。", ex);
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "工具参数格式非法或包含无效字段类型。");
            }
            catch (Exception ex)
            {
                _logger.LogError("McpTools", AutoLabelErrorCode.InternalError.ToString(), $"MCP 工具 {name} 发生未预期内部异常。", ex);
                return CreateErrorResult(AutoLabelErrorCode.InternalError, "服务处理发生内部错误，请查看本地诊断日志。");
            }
        }

        private static McpToolCallResult HandleGetLabelSchema()
        {
            var schema = McpToolSchemas.BuildLabelSchemaDocument();
            return CreateSuccessTextResult(new
            {
                succeeded = true,
                schema
            });
        }

        private async Task<McpToolCallResult> HandleInspectLabelAsync(JsonElement? args, CancellationToken ct)
        {
            var templatePath = RequireStringArg(args, "templatePath");
            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: true);

            using (await AcquireReadOnlyLockAsync(safePath, ct).ConfigureAwait(false))
            {
                // Re-validate whitelist, parent chain reparse points, and hard links INSIDE lock (prevents TOCTOU).
                var verifiedPath = RevalidatePathInsideLock(templatePath, safePath, requireExistingFile: true);
                var loaded = await _repository.LoadAsync(verifiedPath, ct).ConfigureAwait(false);
                var fingerprint = TemplateMergeHelper.ComputeDesignFingerprint(loaded.Template, loaded.Assets);
                var templateId = TemplateMergeHelper.ResolveTemplateId(loaded);

                return CreateSuccessTextResult(new
                {
                    succeeded = true,
                    templateId,
                    schemaVersion = loaded.Manifest.SchemaVersion,
                    designFingerprint = fingerprint,
                    createdAtUtc = loaded.Manifest.CreatedAtUtc,
                    updatedAtUtc = loaded.Manifest.UpdatedAtUtc,
                    template = loaded.Template,
                    assetNames = loaded.Assets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
                    runtimeState = loaded.RuntimeState
                });
            }
        }

        private async Task<McpToolCallResult> HandleCreateLabelAsync(JsonElement? args, CancellationToken ct)
        {
            var templatePath = RequireStringArg(args, "templatePath");
            var templateElement = RequireObjectArg(args, "template");
            var overwrite = GetOptionalBoolArg(args, "overwrite", defaultValue: false);
            var previewDpi = GetOptionalIntArg(args, "previewDpi", defaultValue: 203);
            var previewFieldValues = GetOptionalStringDictArg(args, "previewFieldValues");

            if (previewDpi <= 0)
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（previewDpi）必须为大于零的整数。");
            }

            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: false);

            var template = DeserializeTemplateStrictly(templateElement);
            TemplateMergeHelper.NormalizeIdsAndFieldNames(template);

            if (IsDpiExceedingSafePixelRange(template, previewDpi))
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（previewDpi）超出可渲染像素尺寸范围。");
            }

            using (await _lockProvider.AcquireAsync(safePath, _lockTimeout, ct).ConfigureAwait(false))
            {
                // Re-validate whitelist, parent chain reparse points, and hard links INSIDE lock (prevents TOCTOU).
                var verifiedPath = RevalidatePathInsideLock(templatePath, safePath, requireExistingFile: false);

                Guid effectiveId = template.TemplateId != Guid.Empty ? template.TemplateId : Guid.NewGuid();
                DateTime createdAtUtc = DateTime.UtcNow;
                var runtimeState = new TemplateRuntimeState();

                if (File.Exists(verifiedPath))
                {
                    if (!overwrite)
                    {
                        return CreateErrorResult(
                            AutoLabelErrorCode.SerialStateWriteFailed,
                            "目标模板文件已存在，默认拒绝覆盖；如需覆盖请显式设置 overwrite=true。");
                    }

                    // Fail-closed if existing file is corrupted or higher schema version before overwriting.
                    var existing = await _repository.LoadAsync(verifiedPath, ct).ConfigureAwait(false);
                    var existingId = TemplateMergeHelper.ResolveTemplateId(existing);
                    if (existingId != Guid.Empty)
                    {
                        effectiveId = existingId;
                    }
                    createdAtUtc = existing.Manifest.CreatedAtUtc;
                    runtimeState = TemplateMergeHelper.ReconcileRuntimeState(template, existing.RuntimeState);
                }

                template.TemplateId = effectiveId;
                var schemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(template);
                template.SchemaVersion = schemaVersion;

                var loaded = new LoadedTemplate
                {
                    Manifest = new TemplateManifest
                    {
                        SchemaVersion = schemaVersion,
                        TemplateId = effectiveId,
                        CreatedAtUtc = createdAtUtc,
                        UpdatedAtUtc = DateTime.UtcNow
                    },
                    Template = template,
                    RuntimeState = runtimeState,
                    Assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                };

                // Validate structure & render real PNG preview BEFORE touching disk (fail-closed).
                var preview = RenderTemplatePreviewCore(
                    loaded,
                    previewFieldValues,
                    dpi: previewDpi,
                    maxWidthPx: null,
                    maxHeightPx: null,
                    use1bpp: false,
                    strictValidation: false,
                    allowDesignEmptyRequired: true,
                    ct: ct);

                if (!preview.Succeeded || preview.PngBytes == null)
                {
                    return CreateErrorResult(
                        preview.ErrorCode,
                        preview.ErrorMessage ?? "模板校验或渲染失败，未写入文件。",
                        validationIssues: preview.ValidationIssues);
                }

                await _repository.SaveTemplateAsync(verifiedPath, loaded, preview.PngBytes, ct).ConfigureAwait(false);
                var fingerprint = TemplateMergeHelper.ComputeDesignFingerprint(loaded.Template, loaded.Assets);

                return CreateSuccessImageResult(new
                {
                    succeeded = true,
                    templateId = effectiveId,
                    schemaVersion,
                    designFingerprint = fingerprint,
                    widthPx = preview.WidthPx,
                    heightPx = preview.HeightPx,
                    dpi = previewDpi,
                    validationWarnings = preview.ValidationIssues.Count > 0 ? FormatIssues(preview.ValidationIssues) : null
                }, preview.PngBytes);
            }
        }

        private async Task<McpToolCallResult> HandleUpdateLabelAsync(JsonElement? args, CancellationToken ct)
        {
            var templatePath = RequireStringArg(args, "templatePath");
            var patchElement = RequireObjectArg(args, "patch");
            var expectedFingerprint = RequireStringArg(args, "expectedDesignFingerprint").Trim();
            var expectedTemplateIdRaw = GetOptionalStringArg(args, "expectedTemplateId");
            var previewDpi = GetOptionalIntArg(args, "previewDpi", defaultValue: 203);
            var previewFieldValues = GetOptionalStringDictArg(args, "previewFieldValues");

            if (previewDpi <= 0)
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（previewDpi）必须为大于零的整数。");
            }

            Guid? expectedTemplateId = null;
            if (!string.IsNullOrWhiteSpace(expectedTemplateIdRaw))
            {
                if (!Guid.TryParse(expectedTemplateIdRaw, out var parsedGuid))
                {
                    return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "expectedTemplateId 必须为有效的 GUID 字符串。");
                }
                expectedTemplateId = parsedGuid;
            }

            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: true);

            using (await _lockProvider.AcquireAsync(safePath, _lockTimeout, ct).ConfigureAwait(false))
            {
                // Re-validate whitelist, parent chain reparse points, and hard links INSIDE lock (prevents TOCTOU).
                var verifiedPath = RevalidatePathInsideLock(templatePath, safePath, requireExistingFile: true);

                // Re-read authoritative disk file inside lock (fail-closed on corrupted or higher schema version).
                var diskLoaded = await _repository.LoadAsync(verifiedPath, ct).ConfigureAwait(false);
                var diskTemplateId = TemplateMergeHelper.ResolveTemplateId(diskLoaded);
                var diskFingerprint = TemplateMergeHelper.ComputeDesignFingerprint(diskLoaded.Template, diskLoaded.Assets);

                if (expectedTemplateId.HasValue && diskTemplateId != expectedTemplateId.Value)
                {
                    return CreateErrorResult(
                        AutoLabelErrorCode.SerialStateWriteFailed,
                        "目标模板文件已被外部替换为其他模板，已阻止盲目覆盖；请重新调用 inspect_label 获取最新状态。");
                }

                if (!string.Equals(diskFingerprint, expectedFingerprint, StringComparison.Ordinal))
                {
                    return CreateErrorResult(
                        AutoLabelErrorCode.SerialStateWriteFailed,
                        "目标模板设计内容已被外部修改（设计态指纹不匹配），已阻止盲目覆盖；请重新调用 inspect_label 后重试。");
                }

                var updatedTemplate = TemplateMergeHelper.CloneTemplate(diskLoaded.Template);
                ApplyPatch(updatedTemplate, patchElement);
                TemplateMergeHelper.NormalizeIdsAndFieldNames(updatedTemplate);

                if (IsDpiExceedingSafePixelRange(updatedTemplate, previewDpi))
                {
                    return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（previewDpi）超出可渲染像素尺寸范围。");
                }

                var effectiveId = diskTemplateId != Guid.Empty ? diskTemplateId : Guid.NewGuid();
                updatedTemplate.TemplateId = effectiveId;
                var schemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(updatedTemplate);
                updatedTemplate.SchemaVersion = schemaVersion;

                // Preserve & prune authoritative disk runtime state (Latest LastUsedNumber / SerialProgressMap / LastManualValues).
                var mergedRuntimeState = TemplateMergeHelper.ReconcileRuntimeState(updatedTemplate, diskLoaded.RuntimeState);
                var clonedAssets = TemplateMergeHelper.CloneAssets(diskLoaded.Assets);

                var mergedLoaded = new LoadedTemplate
                {
                    Manifest = new TemplateManifest
                    {
                        SchemaVersion = schemaVersion,
                        TemplateId = effectiveId,
                        CreatedAtUtc = diskLoaded.Manifest.CreatedAtUtc,
                        UpdatedAtUtc = DateTime.UtcNow
                    },
                    Template = updatedTemplate,
                    RuntimeState = mergedRuntimeState,
                    Assets = clonedAssets
                };

                var preview = RenderTemplatePreviewCore(
                    mergedLoaded,
                    previewFieldValues,
                    dpi: previewDpi,
                    maxWidthPx: null,
                    maxHeightPx: null,
                    use1bpp: false,
                    strictValidation: false,
                    allowDesignEmptyRequired: true,
                    ct: ct);

                if (!preview.Succeeded || preview.PngBytes == null)
                {
                    return CreateErrorResult(
                        preview.ErrorCode,
                        preview.ErrorMessage ?? "模板更新后校验或渲染失败，原文件未修改。",
                        validationIssues: preview.ValidationIssues);
                }

                await _repository.SaveTemplateAsync(verifiedPath, mergedLoaded, preview.PngBytes, ct).ConfigureAwait(false);
                var newFingerprint = TemplateMergeHelper.ComputeDesignFingerprint(mergedLoaded.Template, mergedLoaded.Assets);

                return CreateSuccessImageResult(new
                {
                    succeeded = true,
                    templateId = effectiveId,
                    schemaVersion,
                    previousDesignFingerprint = diskFingerprint,
                    designFingerprint = newFingerprint,
                    widthPx = preview.WidthPx,
                    heightPx = preview.HeightPx,
                    dpi = previewDpi,
                    validationWarnings = preview.ValidationIssues.Count > 0 ? FormatIssues(preview.ValidationIssues) : null
                }, preview.PngBytes);
            }
        }

        private async Task<McpToolCallResult> HandleRenderLabelPreviewAsync(JsonElement? args, CancellationToken ct)
        {
            var templatePath = RequireStringArg(args, "templatePath");
            var fieldValues = GetOptionalStringDictArg(args, "fieldValues");
            var dpi = GetOptionalIntArg(args, "dpi", defaultValue: 203);
            var maxWidthPx = GetOptionalNullableIntArg(args, "maxWidthPx");
            var maxHeightPx = GetOptionalNullableIntArg(args, "maxHeightPx");
            var use1bpp = GetOptionalBoolArg(args, "use1bpp", defaultValue: false);
            var strictValidation = GetOptionalBoolArg(args, "strictValidation", defaultValue: true);

            if (dpi <= 0)
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（dpi）必须为大于零的整数。");
            }
            if (maxWidthPx.HasValue && maxWidthPx.Value <= 0)
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "缩略图最大宽度（maxWidthPx）必须为大于零的整数。");
            }
            if (maxHeightPx.HasValue && maxHeightPx.Value <= 0)
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "缩略图最大高度（maxHeightPx）必须为大于零的整数。");
            }

            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: true);

            using (await AcquireReadOnlyLockAsync(safePath, ct).ConfigureAwait(false))
            {
                // Re-validate whitelist, parent chain reparse points, and hard links INSIDE lock (prevents TOCTOU).
                var verifiedPath = RevalidatePathInsideLock(templatePath, safePath, requireExistingFile: true);
                var loaded = await _repository.LoadAsync(verifiedPath, ct).ConfigureAwait(false);

                if (IsDpiExceedingSafePixelRange(loaded.Template, dpi))
                {
                    return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（dpi）超出可渲染像素尺寸范围。");
                }

                var preview = RenderTemplatePreviewCore(
                    loaded,
                    fieldValues,
                    dpi: dpi,
                    maxWidthPx: maxWidthPx,
                    maxHeightPx: maxHeightPx,
                    use1bpp: use1bpp,
                    strictValidation: strictValidation,
                    allowDesignEmptyRequired: false,
                    ct: ct);

                if (!preview.Succeeded || preview.PngBytes == null)
                {
                    return CreateErrorResult(
                        preview.ErrorCode,
                        preview.ErrorMessage ?? "标签预览渲染失败。",
                        validationIssues: preview.ValidationIssues);
                }

                return CreateSuccessImageResult(new
                {
                    succeeded = true,
                    widthPx = preview.WidthPx,
                    heightPx = preview.HeightPx,
                    dpi,
                    use1bpp,
                    resolvedFieldValues = preview.ResolvedFieldValues,
                    validationErrors = FormatIssues(preview.ValidationIssues)
                }, preview.PngBytes);
            }
        }

        private McpToolCallResult HandleListPrinters()
        {
            var printers = _printerEnumerator.EnumeratePrinters();
            return CreateSuccessTextResult(new
            {
                succeeded = true,
                count = printers.Count,
                printers
            });
        }

        private async Task<McpToolCallResult> HandlePrintLabelAsync(JsonElement? args, CancellationToken ct)
        {
            var templatePath = RequireStringArg(args, "templatePath");
            var printerName = RequireStringArg(args, "printerName");
            var modeStr = GetOptionalStringArg(args, "mode");
            var fixedQuantity = GetOptionalIntArg(args, "fixedQuantity", defaultValue: 1);
            var serialCount = GetOptionalIntArg(args, "serialCount", defaultValue: 1);
            var copiesPerSerial = GetOptionalIntArg(args, "copiesPerSerial", defaultValue: 1);
            var fieldValues = GetOptionalStringDictArg(args, "fieldValues");
            var manualSerialStarts = GetOptionalLongDictArg(args, "manualSerialStarts");
            var confirmations = GetOptionalConfirmationsArg(args, "serialRuleConfirmations");
            var persistManualInputs = GetOptionalBoolArg(args, "persistManualInputs", defaultValue: false);

            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: true);

            var mode = PrintMode.FixedContent;
            if (!string.IsNullOrWhiteSpace(modeStr))
            {
                if (!Enum.TryParse<PrintMode>(modeStr, ignoreCase: true, out mode))
                {
                    return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "不支持的打印模式（mode）。");
                }
            }

            if (mode == PrintMode.FixedContent || mode == PrintMode.SdkFixedSerial)
            {
                if (fixedQuantity <= 0)
                {
                    return CreateErrorResult(AutoLabelErrorCode.QuantityInvalid, "打印份数必须为大于零的整数。");
                }
            }
            else if (mode == PrintMode.SerialIncrement)
            {
                if (serialCount <= 0 || copiesPerSerial <= 0)
                {
                    return CreateErrorResult(AutoLabelErrorCode.QuantityInvalid, "流水号个数和每号份数必须为大于零的整数。");
                }
            }

            // Directly reuse PrintPipeline: NO extra quantity cap, NO confirm parameter.
            var plan = new PrintExecutionPlan
            {
                Mode = mode,
                FixedQuantity = fixedQuantity,
                SerialCount = serialCount,
                CopiesPerSerial = copiesPerSerial,
                ManualSerialStarts = manualSerialStarts ?? new Dictionary<string, long>(StringComparer.Ordinal),
                SerialRuleConfirmations = confirmations ?? new Dictionary<string, SerialRuleConfirmation>(StringComparer.Ordinal)
            };

            var pipelineResult = await _printPipeline.ExecuteAsync(new PrintPipelineRequest
            {
                TemplatePath = safePath,
                PrinterName = printerName,
                Plan = plan,
                SdkFieldValues = fieldValues,
                PersistManualInputs = persistManualInputs
            }, ct).ConfigureAwait(false);

            if (!pipelineResult.Submitted)
            {
                return CreateErrorResult(
                    pipelineResult.ErrorCode,
                    pipelineResult.ErrorMessage ?? "打印提交失败。",
                    validationIssues: pipelineResult.ValidationIssues,
                    extraFields: new Dictionary<string, object?>
                    {
                        ["submitted"] = false,
                        ["totalLabelsSubmitted"] = pipelineResult.TotalLabelsSubmitted,
                        ["serialProgressPersisted"] = pipelineResult.SerialProgressPersisted,
                        ["submissionAttempted"] = pipelineResult.SubmissionAttempted
                    });
            }

            return CreateSuccessTextResult(new
            {
                succeeded = true,
                submitted = true,
                totalLabelsSubmitted = pipelineResult.TotalLabelsSubmitted,
                serialProgressPersisted = pipelineResult.SerialProgressPersisted,
                submissionAttempted = pipelineResult.SubmissionAttempted
            });
        }

        private McpToolCallResult HandleAnalyzeBarTenderTemplate(JsonElement? args, CancellationToken ct)
        {
            var sourcePath = RequireStringArg(args, "sourcePath");
            ct.ThrowIfCancellationRequested();

            // Handle-bound read-only open (GENERIC_READ, FILE_SHARE_READ only, no write/delete share,
            // FILE_FLAG_OPEN_REPARSE_POINT) with GetFileInformationByHandle + GetFinalPathNameByHandleW
            // validation on the opened handle itself -> eliminates post-validation TOCTOU window and creates zero workspace files.
            using var verifiedSourceStream = _pathGuard.OpenVerifiedReadOnlySource(sourcePath, out var verifiedSourcePath);
            ValidateBarTenderSourceExtension(verifiedSourcePath);

            var analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(
                verifiedSourceStream,
                verifiedSourcePath,
                _barTenderSdkProbe,
                workspaceRootToExclude: _pathGuard.CanonicalRoot,
                diagnosticLog: msg => _logger.LogInfo("McpBarTenderAnalyze", msg));
            var draft = analysis.DraftResult;
            var page = draft.DraftTemplate.Template.Page;

            return CreateSuccessTextResult(new AnalyzeBarTenderResponsePayload
            {
                Succeeded = true,
                SourceFileName = analysis.SourceFileName,
                SourceSha256 = analysis.SourceSha256,
                ParseMode = analysis.ParseMode,
                DimensionsExtracted = analysis.DimensionsExtracted,
                ExtractedPage = analysis.DimensionsExtracted
                    ? new AnalyzeBarTenderPagePayload
                    {
                        LabelWidthMm = page.LabelWidthMm,
                        LabelHeightMm = page.LabelHeightMm,
                        Columns = page.Columns
                    }
                    : null,
                DefaultDraftPage = new AnalyzeBarTenderPagePayload
                {
                    LabelWidthMm = BarTenderTemplateMigrationService.DefaultDraftLabelWidthMm,
                    LabelHeightMm = BarTenderTemplateMigrationService.DefaultDraftLabelHeightMm,
                    Columns = 1
                },
                ExtractedNamedDataSources = draft.ExtractedNamedDataSources,
                TextObjectCount = draft.TextObjectCount,
                BarcodeObjectCount = draft.BarcodeObjectCount,
                Objects = BuildBarTenderObjectSummaries(draft.DraftTemplate.Template.Elements),
                Risks = FormatMigrationRisks(draft.Risks)
            });
        }

        private sealed class AnalyzeBarTenderPagePayload
        {
            public double LabelWidthMm { get; set; }
            public double LabelHeightMm { get; set; }
            public int Columns { get; set; }
        }

        private sealed class AnalyzeBarTenderResponsePayload
        {
            public bool Succeeded { get; set; }
            public string SourceFileName { get; set; } = string.Empty;
            public string SourceSha256 { get; set; } = string.Empty;
            public string ParseMode { get; set; } = string.Empty;
            public bool DimensionsExtracted { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
            public AnalyzeBarTenderPagePayload? ExtractedPage { get; set; }

            public AnalyzeBarTenderPagePayload DefaultDraftPage { get; set; } = new AnalyzeBarTenderPagePayload();
            public IReadOnlyList<string> ExtractedNamedDataSources { get; set; } = Array.Empty<string>();
            public int TextObjectCount { get; set; }
            public int BarcodeObjectCount { get; set; }
            public object[] Objects { get; set; } = Array.Empty<object>();
            public object[] Risks { get; set; } = Array.Empty<object>();
        }

        private async Task<McpToolCallResult> HandleConvertBarTenderTemplateAsync(JsonElement? args, CancellationToken ct)
        {
            var sourcePath = RequireStringArg(args, "sourcePath");
            var outputPath = RequireStringArg(args, "outputPath");
            var templateName = GetOptionalStringArg(args, "templateName");
            var labelWidthMm = GetOptionalNullableDoubleArg(args, "labelWidthMm");
            var labelHeightMm = GetOptionalNullableDoubleArg(args, "labelHeightMm");
            var includeSerialFieldArg = GetOptionalNullableBoolArg(args, "includeSerialField");
            var serialFieldName = GetOptionalStringArg(args, "serialFieldName");
            var serialPrefix = GetOptionalStringArg(args, "serialPrefix");
            var serialSuffix = GetOptionalStringArg(args, "serialSuffix");
            var serialDigitLengthArg = GetOptionalNullableIntArg(args, "serialDigitLength");
            var initialSerialStartArg = GetOptionalNullableLongArg(args, "initialSerialStart");
            var overwrite = GetOptionalBoolArg(args, "overwrite", defaultValue: false);
            var previewDpi = GetOptionalIntArg(args, "previewDpi", defaultValue: 203);

            if (previewDpi <= 0)
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（previewDpi）必须为大于零的整数。");
            }

            if (labelWidthMm.HasValue && !BarTenderTemplateMigrationService.IsFinitePositive(labelWidthMm.Value))
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "标签宽度（labelWidthMm）必须为大于 0 的有限数值。");
            }

            if (labelHeightMm.HasValue && !BarTenderTemplateMigrationService.IsFinitePositive(labelHeightMm.Value))
            {
                return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "标签高度（labelHeightMm）必须为大于 0 的有限数值。");
            }

            var safeSourcePath = _pathGuard.ResolveAndValidatePath(sourcePath, requireExistingFile: true);
            ValidateBarTenderSourceExtension(safeSourcePath);
            var safeOutputPath = _pathGuard.ResolveAndValidatePath(outputPath, requireExistingFile: false);

            if (string.Equals(safeSourcePath, safeOutputPath, StringComparison.OrdinalIgnoreCase))
            {
                return CreateErrorResult(
                    AutoLabelErrorCode.InvalidArgument,
                    "禁止将目标输出路径设为源文件本身，请指定新的 .albl 输出路径。");
            }

            using (await _lockProvider.AcquireAsync(safeOutputPath, _lockTimeout, ct).ConfigureAwait(false))
            {
                // Re-validate output path and open handle-bound verified read-only source INSIDE lock (eliminates TOCTOU).
                var verifiedOutputPath = RevalidatePathInsideLock(outputPath, safeOutputPath, requireExistingFile: false);
                using var verifiedSourceStream = _pathGuard.OpenVerifiedReadOnlySource(sourcePath, out var verifiedSourcePath);
                ValidateBarTenderSourceExtension(verifiedSourcePath);

                if (!string.Equals(verifiedSourcePath, safeSourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.SerialStateWriteFailed,
                        "等待锁期间源文件路径发生变化，已拒绝操作。");
                }

                if (string.Equals(verifiedSourcePath, verifiedOutputPath, StringComparison.OrdinalIgnoreCase))
                {
                    return CreateErrorResult(
                        AutoLabelErrorCode.InvalidArgument,
                        "禁止将目标输出路径设为源文件本身，请指定新的 .albl 输出路径。");
                }

                Guid? existingTemplateId = null;
                DateTime? existingCreatedAtUtc = null;
                if (File.Exists(verifiedOutputPath))
                {
                    if (!overwrite)
                    {
                        return CreateErrorResult(
                            AutoLabelErrorCode.SerialStateWriteFailed,
                            "目标模板文件已存在，默认拒绝覆盖；如需覆盖请显式设置 overwrite=true。");
                    }

                    // Fail-closed if existing target file is corrupted or unsupported schema version.
                    var existing = await _repository.LoadAsync(verifiedOutputPath, ct).ConfigureAwait(false);
                    var resolvedId = TemplateMergeHelper.ResolveTemplateId(existing);
                    if (resolvedId != Guid.Empty)
                    {
                        existingTemplateId = resolvedId;
                    }
                    existingCreatedAtUtc = existing.Manifest.CreatedAtUtc;
                }

                ct.ThrowIfCancellationRequested();
                var analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(
                    verifiedSourceStream,
                    verifiedSourcePath,
                    _barTenderSdkProbe,
                    workspaceRootToExclude: _pathGuard.CanonicalRoot,
                    diagnosticLog: msg => _logger.LogInfo("McpBarTenderConvert", msg));

                var hasAnySerialParam =
                    serialFieldName != null ||
                    serialPrefix != null ||
                    serialSuffix != null ||
                    serialDigitLengthArg.HasValue ||
                    initialSerialStartArg.HasValue;
                var includeSerialField = includeSerialFieldArg ?? hasAnySerialParam;

                var buildOptions = new BarTenderDraftBuildOptions
                {
                    TemplateName = templateName,
                    LabelWidthMm = labelWidthMm,
                    LabelHeightMm = labelHeightMm,
                    IncludeSerialField = includeSerialField,
                    SerialFieldName = serialFieldName,
                    SerialPrefix = serialPrefix,
                    SerialSuffix = serialSuffix,
                    SerialDigitLength = serialDigitLengthArg ?? 4,
                    InitialSerialStart = initialSerialStartArg ?? 1
                };

                var built = BarTenderTemplateMigrationService.BuildDraft(analysis, buildOptions);
                if (!built.IsValid || built.Draft == null)
                {
                    return CreateErrorResult(
                        built.ErrorCode != AutoLabelErrorCode.None ? built.ErrorCode : AutoLabelErrorCode.InvalidArgument,
                        built.ErrorMessage ?? "生成 BarTender 迁移草稿失败。");
                }

                var loaded = built.Draft;
                TemplateMergeHelper.NormalizeIdsAndFieldNames(loaded.Template);

                if (IsDpiExceedingSafePixelRange(loaded.Template, previewDpi))
                {
                    return CreateErrorResult(AutoLabelErrorCode.InvalidArgument, "预览分辨率（previewDpi）超出可渲染像素尺寸范围。");
                }

                var effectiveId = existingTemplateId ?? (loaded.Template.TemplateId != Guid.Empty ? loaded.Template.TemplateId : Guid.NewGuid());
                loaded.Template.TemplateId = effectiveId;
                var schemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(loaded.Template);
                loaded.Template.SchemaVersion = schemaVersion;
                loaded.Manifest = new TemplateManifest
                {
                    SchemaVersion = schemaVersion,
                    TemplateId = effectiveId,
                    CreatedAtUtc = existingCreatedAtUtc ?? DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                };

                var preview = RenderTemplatePreviewCore(
                    loaded,
                    fieldValues: null,
                    dpi: previewDpi,
                    maxWidthPx: null,
                    maxHeightPx: null,
                    use1bpp: false,
                    strictValidation: false,
                    allowDesignEmptyRequired: true,
                    ct: ct,
                    allowDraftLayoutWarnings: true);

                if (!preview.Succeeded || preview.PngBytes == null)
                {
                    return CreateErrorResult(
                        preview.ErrorCode,
                        preview.ErrorMessage ?? "迁移草稿渲染或校验失败，未写入目标文件。",
                        validationIssues: preview.ValidationIssues);
                }

                await _repository.SaveTemplateAsync(verifiedOutputPath, loaded, preview.PngBytes, ct).ConfigureAwait(false);
                var fingerprint = TemplateMergeHelper.ComputeDesignFingerprint(loaded.Template, loaded.Assets);
                var serialField = loaded.Template.Fields.FirstOrDefault(f => f.SourceType == FieldSourceType.SerialNumber);

                var usedDefaultDimensions = !analysis.DimensionsExtracted && (!labelWidthMm.HasValue || !labelHeightMm.HasValue);

                return CreateSuccessImageResult(new
                {
                    succeeded = true,
                    sourceFileName = analysis.SourceFileName,
                    sourceSha256 = analysis.SourceSha256,
                    parseMode = analysis.ParseMode,
                    dimensionsExtracted = analysis.DimensionsExtracted,
                    usedDefaultDimensions,
                    templateId = effectiveId,
                    schemaVersion,
                    designFingerprint = fingerprint,
                    templateName = loaded.Template.Name,
                    page = new
                    {
                        labelWidthMm = loaded.Template.Page.LabelWidthMm,
                        labelHeightMm = loaded.Template.Page.LabelHeightMm,
                        columns = loaded.Template.Page.Columns
                    },
                    extractedNamedDataSources = analysis.DraftResult.ExtractedNamedDataSources,
                    textObjectCount = analysis.DraftResult.TextObjectCount,
                    barcodeObjectCount = analysis.DraftResult.BarcodeObjectCount,
                    serialField = serialField == null
                        ? null
                        : new
                        {
                            fieldId = serialField.Id,
                            displayName = serialField.DisplayName,
                            prefix = serialField.SerialRule?.Prefix ?? string.Empty,
                            suffix = serialField.SerialRule?.Suffix ?? string.Empty,
                            digitLength = serialField.SerialRule?.DigitLength ?? 4,
                            initialStart = serialField.SerialRule?.InitialStart ?? 1
                        },
                    risks = FormatMigrationRisks(analysis.DraftResult.Risks),
                    widthPx = preview.WidthPx,
                    heightPx = preview.HeightPx,
                    dpi = previewDpi,
                    validationWarnings = preview.ValidationIssues.Count > 0 ? FormatIssues(preview.ValidationIssues) : null
                }, preview.PngBytes);
            }
        }

        private static void ValidateBarTenderSourceExtension(string canonicalPath)
        {
            var ext = Path.GetExtension(canonicalPath);
            if (!string.Equals(ext, ".btw", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.InvalidArgument,
                    "仅支持分析或转换 .btw 或 BTXML .xml 格式的 BarTender 源文件。");
            }
        }

        private static object[] BuildBarTenderObjectSummaries(IEnumerable<LabelElement> elements)
        {
            return elements.Select(el => (object)(el switch
            {
                BarcodeElement bc => new
                {
                    type = "barcode",
                    id = bc.Id,
                    name = bc.Name,
                    symbology = bc.Symbology.ToString(),
                    xMm = bc.XMm,
                    yMm = bc.YMm,
                    widthMm = bc.WidthMm,
                    heightMm = bc.HeightMm,
                    segmentCount = bc.Segments?.Count ?? 0
                },
                TextElement txt => new
                {
                    type = "text",
                    id = txt.Id,
                    name = txt.Name,
                    xMm = txt.XMm,
                    yMm = txt.YMm,
                    widthMm = txt.WidthMm,
                    heightMm = txt.HeightMm,
                    segmentCount = txt.Segments?.Count ?? 0
                },
                _ => new
                {
                    type = el.GetType().Name,
                    id = el.Id,
                    name = el.Name,
                    xMm = el.XMm,
                    yMm = el.YMm,
                    widthMm = el.WidthMm,
                    heightMm = el.HeightMm,
                    segmentCount = 0
                }
            })).ToArray();
        }

        private static object[] FormatMigrationRisks(IReadOnlyList<MigrationRiskItem> risks)
        {
            return risks.Select(r => (object)new
            {
                objectName = r.ObjectName,
                riskType = r.RiskType,
                description = McpErrorSanitizer.SanitizeMessage(r.Description, "存在需人工复核的迁移风险项。")
            }).ToArray();
        }

        private PreviewRenderOutcome RenderTemplatePreviewCore(
            LoadedTemplate loaded,
            Dictionary<string, string>? fieldValues,
            int dpi,
            int? maxWidthPx,
            int? maxHeightPx,
            bool use1bpp,
            bool strictValidation,
            bool allowDesignEmptyRequired,
            CancellationToken ct,
            bool allowDraftLayoutWarnings = false)
        {
            var nonFatalIssues = new List<ValidationIssue>();

            var providedInputs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (fieldValues != null && fieldValues.Count > 0)
            {
                var mapError = PrintPipeline.TryMapSdkFieldValues(loaded.Template, fieldValues, out providedInputs);
                if (mapError != null)
                {
                    return new PreviewRenderOutcome
                    {
                        Succeeded = false,
                        ErrorCode = mapError.ErrorCode,
                        ErrorMessage = mapError.ErrorMessage,
                        ValidationIssues = mapError.ValidationIssues
                    };
                }
            }

            var mergedManualInputs = PrintPipeline.MergeManualInputs(loaded, providedInputs, isSdkMode: true);
            var missingFonts = _fontChecker.FindMissingFonts(loaded.Template);

            var virtualMedia = new PrinterMediaInfo
            {
                PrinterName = "AutoLabelMcpPreviewVirtual",
                IsAvailable = true,
                DpiX = dpi,
                DpiY = dpi,
                PaperSizeAvailable = true,
                PaperWidthMm = loaded.Template.Page?.TotalRowWidthMm ?? 0,
                PaperHeightMm = loaded.Template.Page?.LabelHeightMm ?? 0
            };

            var preCheck = _validator.ValidateBeforeExpand(loaded.Template, virtualMedia, mergedManualInputs, missingFonts);
            if (!preCheck.IsValid)
            {
                if (strictValidation)
                {
                    var first = preCheck.Issues[0];
                    return new PreviewRenderOutcome
                    {
                        Succeeded = false,
                        ErrorCode = first.ErrorCode,
                        ErrorMessage = first.Message,
                        ValidationIssues = preCheck.Issues
                    };
                }

                var hardError = preCheck.Issues.FirstOrDefault(i => !IsNonFatalPreviewPreCheckIssue(i.ErrorCode));
                if (hardError != null)
                {
                    return new PreviewRenderOutcome
                    {
                        Succeeded = false,
                        ErrorCode = hardError.ErrorCode,
                        ErrorMessage = hardError.Message,
                        ValidationIssues = preCheck.Issues
                    };
                }

                nonFatalIssues.AddRange(preCheck.Issues);
            }

            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SdkFixedSerial,
                FixedQuantity = 1,
                ResolvedManualInputs = mergedManualInputs,
                OnNonFatalElementLengthMismatch = strictValidation
                    ? null
                    : (code, msg, elementId) => nonFatalIssues.Add(new ValidationIssue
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
                return new PreviewRenderOutcome
                {
                    Succeeded = false,
                    ErrorCode = AutoLabelErrorCode.TemplateCorrupted,
                    ErrorMessage = "无法展开模板预览数据。"
                };
            }

            var renderOptions = new RenderOptions
            {
                Dpi = dpi,
                Mode = use1bpp ? RenderMode.Print1bpp : RenderMode.Preview,
                ThrowOnMissingFont = true,
                ThrowOnTextOverflow = !allowDraftLayoutWarnings && (strictValidation || allowDesignEmptyRequired),
                ThrowOnLowBarcodeClarity = !allowDraftLayoutWarnings && (strictValidation || allowDesignEmptyRequired),
                ThrowOnBarcodeDataInvalid = true,
                AllowEmptyBarcodePlaceholder = !strictValidation || allowDesignEmptyRequired,
                OnNonFatalIssue = strictValidation
                    ? null
                    : (code, msg, elementId) => nonFatalIssues.Add(new ValidationIssue
                    {
                        ErrorCode = code,
                        ElementId = elementId,
                        Message = msg
                    })
            };

            ct.ThrowIfCancellationRequested();
            using var rendered = _renderer.RenderLabel(loaded.Template, expanded, loaded.Assets, renderOptions);
            SKBitmap? resized = null;
            try
            {
                var finalBitmap = rendered;
                var srcW = rendered.Width;
                var srcH = rendered.Height;
                double scale = 1.0;

                if (maxWidthPx.HasValue)
                {
                    scale = Math.Min(scale, (double)maxWidthPx.Value / srcW);
                }
                if (maxHeightPx.HasValue)
                {
                    scale = Math.Min(scale, (double)maxHeightPx.Value / srcH);
                }

                if (scale < 1.0)
                {
                    var targetW = Math.Max(1, (int)Math.Floor(srcW * scale));
                    var targetH = Math.Max(1, (int)Math.Floor(srcH * scale));
                    if (maxWidthPx.HasValue && targetW > maxWidthPx.Value) targetW = maxWidthPx.Value;
                    if (maxHeightPx.HasValue && targetH > maxHeightPx.Value) targetH = maxHeightPx.Value;

                    var targetInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
                    resized = rendered.Resize(targetInfo, use1bpp ? SKFilterQuality.Medium : SKFilterQuality.High);
                    if (resized == null)
                    {
                        return new PreviewRenderOutcome
                        {
                            Succeeded = false,
                            ErrorCode = AutoLabelErrorCode.InternalError,
                            ErrorMessage = "预览图缩放失败，请查看本地诊断日志。"
                        };
                    }

                    if (use1bpp)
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
                        return new PreviewRenderOutcome
                        {
                            Succeeded = false,
                            ErrorCode = AutoLabelErrorCode.InternalError,
                            ErrorMessage = "预览图 PNG 编码失败，请查看本地诊断日志。"
                        };
                    }
                    pngBytes = encoded.ToArray();
                }

                return new PreviewRenderOutcome
                {
                    Succeeded = true,
                    PngBytes = pngBytes,
                    WidthPx = finalBitmap.Width,
                    HeightPx = finalBitmap.Height,
                    ResolvedFieldValues = new Dictionary<string, string>(expanded.FieldValues, StringComparer.Ordinal),
                    ValidationIssues = nonFatalIssues
                };
            }
            finally
            {
                resized?.Dispose();
            }
        }

        private static LabelTemplate DeserializeTemplateStrictly(JsonElement templateElement)
        {
            LabelTemplate? template;
            try
            {
                template = JsonSerializer.Deserialize<LabelTemplate>(templateElement.GetRawText(), InputJsonOptions);
            }
            catch (JsonException)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.InvalidArgument,
                    "模板结构 JSON 包含未知属性或非法字段类型，无法解析页面、字段或元素定义。");
            }

            if (template == null ||
                template.Page == null ||
                template.CalibrationOffset == null ||
                template.Fields == null ||
                template.Elements == null)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.TemplateCorrupted,
                    "模板核心结构缺失（page、calibrationOffset、fields 或 elements 不能为空）。");
            }

            if (template.Fields.Any(f => f == null))
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "模板字段列表包含空项。");
            }

            foreach (var el in template.Elements)
            {
                if (el == null)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "模板元素列表包含空项。");
                }
                if (el is TextElement t && (t.Segments == null || t.Segments.Any(s => s == null)))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "文字元素缺少有效数据段列表。");
                }
                if (el is BarcodeElement b && (b.Segments == null || b.Segments.Any(s => s == null)))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "条码元素缺少有效数据段列表。");
                }
            }

            return template;
        }

        private static void ApplyPatch(LabelTemplate target, JsonElement patch)
        {
            ValidateAllowedProperties(patch, PatchAllowedProperties, "patch");
            var touched = false;

            if (TryGetPropertyCaseInsensitive(patch, "name", out var nameProp))
            {
                if (nameProp.ValueKind != JsonValueKind.String)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.name 必须为字符串。");
                }
                target.Name = nameProp.GetString() ?? string.Empty;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "page", out var pageProp))
            {
                if (pageProp.ValueKind != JsonValueKind.Object)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.page 必须为对象。");
                }
                ValidateAllowedProperties(pageProp, PatchPageAllowedProperties, "patch.page");
                if (TryGetDouble(pageProp, "labelWidthMm", out var lw)) target.Page.LabelWidthMm = lw;
                if (TryGetDouble(pageProp, "labelHeightMm", out var lh)) target.Page.LabelHeightMm = lh;
                if (TryGetInt(pageProp, "columns", out var cols)) target.Page.Columns = cols;
                if (TryGetDouble(pageProp, "columnGapMm", out var cg)) target.Page.ColumnGapMm = cg;
                if (TryGetDouble(pageProp, "rowGapMm", out var rg)) target.Page.RowGapMm = rg;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "calibrationOffset", out var offProp))
            {
                if (offProp.ValueKind != JsonValueKind.Object)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.calibrationOffset 必须为对象。");
                }
                ValidateAllowedProperties(offProp, PatchCalibrationOffsetAllowedProperties, "patch.calibrationOffset");
                if (TryGetDouble(offProp, "offsetXMm", out var ox)) target.CalibrationOffset.OffsetXMm = ox;
                if (TryGetDouble(offProp, "offsetYMm", out var oy)) target.CalibrationOffset.OffsetYMm = oy;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeFieldIds", out var remFieldsProp))
            {
                var ids = DeserializeStringList(remFieldsProp, "patch.removeFieldIds");
                var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
                target.Fields.RemoveAll(f => idSet.Contains(f.Id));
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertFields", out var upsertFieldsProp))
            {
                if (upsertFieldsProp.ValueKind != JsonValueKind.Array)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.upsertFields 必须为数组。");
                }
                var fields = JsonSerializer.Deserialize<List<TemplateField>>(upsertFieldsProp.GetRawText(), InputJsonOptions)
                    ?? throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "无法解析 patch.upsertFields。");
                foreach (var field in fields)
                {
                    if (field == null)
                    {
                        throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "patch.upsertFields 包含空项。");
                    }
                    var idx = string.IsNullOrWhiteSpace(field.Id)
                        ? -1
                        : target.Fields.FindIndex(f => string.Equals(f.Id, field.Id, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        target.Fields[idx] = field;
                    }
                    else
                    {
                        target.Fields.Add(field);
                    }
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeElementIds", out var remElProp))
            {
                var ids = DeserializeStringList(remElProp, "patch.removeElementIds");
                var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
                target.Elements.RemoveAll(e => idSet.Contains(e.Id));
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertElements", out var upsertElProp))
            {
                if (upsertElProp.ValueKind != JsonValueKind.Array)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.upsertElements 必须为数组。");
                }
                List<LabelElement>? elements;
                try
                {
                    elements = JsonSerializer.Deserialize<List<LabelElement>>(upsertElProp.GetRawText(), InputJsonOptions);
                }
                catch (JsonException)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.upsertElements 包含未知属性或非法字段类型。");
                }
                if (elements == null || elements.Any(e => e == null))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "patch.upsertElements 包含空项。");
                }

                foreach (var el in elements)
                {
                    var idx = string.IsNullOrWhiteSpace(el.Id)
                        ? -1
                        : target.Elements.FindIndex(e => string.Equals(e.Id, el.Id, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        target.Elements[idx] = el;
                    }
                    else
                    {
                        target.Elements.Add(el);
                    }
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "patchElements", out var patchElProp))
            {
                if (patchElProp.ValueKind != JsonValueKind.Array)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.patchElements 必须为数组。");
                }

                foreach (var item in patchElProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.patchElements 的每一项必须为对象。");
                    }

                    if (!TryGetPropertyCaseInsensitive(item, "id", out var idProp) ||
                        idProp.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(idProp.GetString()))
                    {
                        throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch.patchElements 的每一项必须包含非空 id。");
                    }

                    var id = idProp.GetString()!;
                    var existing = target.Elements.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
                    if (existing == null)
                    {
                        throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"未找到要修改的画布元素：{id}。", elementId: id);
                    }

                    ApplyElementPatch(existing, item);
                }
                touched = true;
            }

            if (!touched)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, "patch 未包含任何可识别的增量修改项。");
            }
        }

        private static void ApplyElementPatch(LabelElement el, JsonElement patch)
        {
            var allowed = el switch
            {
                TextElement => TextElementPatchProperties,
                BarcodeElement => BarcodeElementPatchProperties,
                LineElement => LineElementPatchProperties,
                RectElement => RectElementPatchProperties,
                ImageElement => ImageElementPatchProperties,
                _ => CommonElementPatchProperties
            };
            ValidateAllowedProperties(patch, allowed, $"patch.patchElements[{el.Id}]");

            if (TryGetString(patch, "name", out var name)) el.Name = name;
            if (TryGetDouble(patch, "xMm", out var x)) el.XMm = x;
            if (TryGetDouble(patch, "yMm", out var y)) el.YMm = y;
            if (TryGetDouble(patch, "widthMm", out var w)) el.WidthMm = w;
            if (TryGetDouble(patch, "heightMm", out var h)) el.HeightMm = h;
            if (TryGetInt(patch, "zIndex", out var z)) el.ZIndex = z;
            if (TryGetEnum<RotationDegrees>(patch, "rotation", out var rot)) el.Rotation = rot;

            switch (el)
            {
                case TextElement textEl:
                    if (TryGetString(patch, "fontFamily", out var ff)) textEl.FontFamily = ff;
                    if (TryGetDouble(patch, "fontSizePt", out var fs)) textEl.FontSizePt = fs;
                    if (TryGetBool(patch, "isBold", out var bold)) textEl.IsBold = bold;
                    if (TryGetBool(patch, "isItalic", out var italic)) textEl.IsItalic = italic;
                    if (TryGetEnum<TextAlignment>(patch, "alignment", out var align)) textEl.Alignment = align;
                    if (TryGetDouble(patch, "lineSpacing", out var ls)) textEl.LineSpacing = ls;
                    if (TryGetBool(patch, "wordWrap", out var wrap)) textEl.WordWrap = wrap;
                    if (TryGetString(patch, "text", out var literalText))
                    {
                        textEl.Segments = new List<DataSegment> { DataSegment.Fixed(literalText) };
                    }
                    if (TryGetPropertyCaseInsensitive(patch, "segments", out var textSegs))
                    {
                        textEl.Segments = DeserializeSegments(textSegs);
                    }
                    break;

                case BarcodeElement bcEl:
                    if (TryGetEnum<BarcodeSymbology>(patch, "symbology", out var sym)) bcEl.Symbology = sym;
                    if (TryGetBool(patch, "showHumanReadableText", out var showHri)) bcEl.ShowHumanReadableText = showHri;
                    if (TryGetEnum<HriPosition>(patch, "hriPosition", out var hriPos)) bcEl.HriPosition = hriPos;
                    if (TryGetDouble(patch, "hriFontSizePt", out var hriFs)) bcEl.HriFontSizePt = hriFs;
                    if (TryGetString(patch, "hriFontFamily", out var hriFf)) bcEl.HriFontFamily = hriFf;
                    if (TryGetNullableDouble(patch, "xDimensionMm", out var xDim)) bcEl.XDimensionMm = xDim;
                    if (TryGetNullableDouble(patch, "wideToNarrowRatio", out var ratio)) bcEl.WideToNarrowRatio = ratio;
                    if (TryGetEnum<QrErrorCorrectionLevel>(patch, "qrErrorCorrection", out var qrEc)) bcEl.QrErrorCorrection = qrEc;
                    if (TryGetEnum<BarcodeTextEncoding>(patch, "textEncoding", out var enc)) bcEl.TextEncoding = enc;
                    if (TryGetString(patch, "text", out var bcLiteral))
                    {
                        bcEl.Segments = new List<DataSegment> { DataSegment.Fixed(bcLiteral) };
                    }
                    if (TryGetPropertyCaseInsensitive(patch, "segments", out var bcSegs))
                    {
                        bcEl.Segments = DeserializeSegments(bcSegs);
                    }
                    break;

                case LineElement lineEl:
                    if (TryGetDouble(patch, "strokeThicknessMm", out var lStroke)) lineEl.StrokeThicknessMm = lStroke;
                    if (TryGetBool(patch, "isHorizontal", out var isHoriz)) lineEl.IsHorizontal = isHoriz;
                    break;

                case RectElement rectEl:
                    if (TryGetDouble(patch, "strokeThicknessMm", out var rStroke)) rectEl.StrokeThicknessMm = rStroke;
                    if (TryGetDouble(patch, "cornerRadiusMm", out var radius)) rectEl.CornerRadiusMm = radius;
                    if (TryGetEnum<ShapeKind>(patch, "shapeKind", out var kind)) rectEl.ShapeKind = kind;
                    if (TryGetEnum<ShapeDashStyle>(patch, "dashStyle", out var dash)) rectEl.DashStyle = dash;
                    if (TryGetBool(patch, "isFilled", out var filled)) rectEl.IsFilled = filled;
                    if (TryGetNullableDouble(patch, "innerRatio", out var inner)) rectEl.InnerRatio = inner;
                    if (TryGetNullableDouble(patch, "adjustRatio1", out var adj1)) rectEl.AdjustRatio1 = adj1;
                    if (TryGetNullableDouble(patch, "adjustRatio2", out var adj2)) rectEl.AdjustRatio2 = adj2;
                    if (TryGetNullableInt(patch, "sides", out var sides)) rectEl.Sides = sides;
                    if (TryGetNullableDouble(patch, "arcStartAngleDeg", out var arcStart)) rectEl.ArcStartAngleDeg = arcStart;
                    if (TryGetNullableDouble(patch, "arcSweepAngleDeg", out var arcSweep)) rectEl.ArcSweepAngleDeg = arcSweep;
                    if (TryGetEnum<ShapeArcClosure>(patch, "arcClosure", out var closure)) rectEl.ArcClosure = closure;
                    if (TryGetBool(patch, "isDoubleArrow", out var dblArrow)) rectEl.IsDoubleArrow = dblArrow;
                    break;

                case ImageElement imgEl:
                    if (TryGetBool(patch, "keepAspectRatio", out var keepAspect)) imgEl.KeepAspectRatio = keepAspect;
                    break;
            }
        }

        private static List<DataSegment> DeserializeSegments(JsonElement segProp)
        {
            if (segProp.ValueKind != JsonValueKind.Array)
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "segments 必须为数组。");
            }
            var segments = JsonSerializer.Deserialize<List<DataSegment>>(segProp.GetRawText(), InputJsonOptions);
            if (segments == null || segments.Any(s => s == null))
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "segments 包含无效空项。");
            }
            return segments;
        }

        private string RevalidatePathInsideLock(string rawTemplatePath, string lockedCanonicalPath, bool requireExistingFile)
        {
            var revalidated = _pathGuard.ResolveAndValidatePath(rawTemplatePath, requireExistingFile: requireExistingFile);
            if (!string.Equals(revalidated, lockedCanonicalPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.InvalidArgument,
                    "目标路径在等待跨进程锁期间发生变化，已拒绝访问。");
            }
            return revalidated;
        }

        private static void ValidateToolTopLevelArguments(string toolName, JsonElement? arguments)
        {
            if (!ToolAllowedProperties.TryGetValue(toolName, out var allowed))
            {
                return;
            }

            if (!arguments.HasValue || arguments.Value.ValueKind == JsonValueKind.Null || arguments.Value.ValueKind == JsonValueKind.Undefined)
            {
                return;
            }

            if (arguments.Value.ValueKind != JsonValueKind.Object)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"工具 {toolName} 的参数必须为 JSON 对象。");
            }

            ValidateAllowedProperties(arguments.Value, allowed, toolName);
        }

        private static void ValidateAllowedProperties(JsonElement obj, HashSet<string> allowedProperties, string context)
        {
            if (obj.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (!allowedProperties.Contains(prop.Name))
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.InvalidArgument,
                        $"参数 {context} 包含未声明的未知属性：{prop.Name}。");
                }
            }
        }

        private async Task<IDisposable> AcquireReadOnlyLockAsync(string safePath, CancellationToken ct)
        {
            if (_lockProvider is IReadOnlyTemplateLockProvider readOnlyLockProvider)
            {
                return await readOnlyLockProvider.AcquireReadOnlyAsync(safePath, _lockTimeout, ct).ConfigureAwait(false);
            }
            return await _lockProvider.AcquireAsync(safePath, _lockTimeout, ct).ConfigureAwait(false);
        }

        private static bool IsNonFatalPreviewPreCheckIssue(AutoLabelErrorCode code) =>
            code == AutoLabelErrorCode.FieldRequiredEmpty ||
            code == AutoLabelErrorCode.FieldLengthMismatch;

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
                && page.Columns >= 1
                && !double.IsNaN(page.ColumnGapMm) && !double.IsInfinity(page.ColumnGapMm) && page.ColumnGapMm >= 0
                && !double.IsNaN(page.RowGapMm) && !double.IsInfinity(page.RowGapMm) && page.RowGapMm >= 0
                && !double.IsNaN(page.TotalRowWidthMm) && !double.IsInfinity(page.TotalRowWidthMm) && page.TotalRowWidthMm > 0;

            if (pageMmValid)
            {
                var rowPx = page.TotalRowWidthMm / 25.4 * dpi;
                var labelWPx = page.LabelWidthMm / 25.4 * dpi;
                var labelHPx = page.LabelHeightMm / 25.4 * dpi;
                if (double.IsNaN(rowPx) || double.IsInfinity(rowPx) || rowPx > maxSafePixels ||
                    double.IsNaN(labelWPx) || double.IsInfinity(labelWPx) || labelWPx > maxSafePixels ||
                    double.IsNaN(labelHPx) || double.IsInfinity(labelHPx) || labelHPx > maxSafePixels)
                {
                    return true;
                }
            }

            return false;
        }

        private static McpToolCallResult CreateSuccessTextResult(object payload)
        {
            var json = JsonSerializer.Serialize(payload, OutputJsonOptions);
            return new McpToolCallResult
            {
                IsError = false,
                Content = new List<McpContentBlock>
                {
                    McpContentBlock.CreateText(json)
                }
            };
        }

        private static McpToolCallResult CreateSuccessImageResult(object payload, byte[] pngBytes)
        {
            var json = JsonSerializer.Serialize(payload, OutputJsonOptions);
            return new McpToolCallResult
            {
                IsError = false,
                Content = new List<McpContentBlock>
                {
                    McpContentBlock.CreateText(json),
                    McpContentBlock.CreatePngImage(pngBytes)
                }
            };
        }

        private static McpToolCallResult CreateErrorResult(
            AutoLabelErrorCode code,
            string message,
            string? fieldName = null,
            string? elementId = null,
            IReadOnlyList<ValidationIssue>? validationIssues = null,
            Dictionary<string, object?>? extraFields = null)
        {
            var safeMessage = McpErrorSanitizer.SanitizeMessage(message);
            var issuesList = validationIssues != null && validationIssues.Count > 0
                ? FormatIssues(validationIssues)
                : new object[]
                {
                    new
                    {
                        errorCode = McpErrorSanitizer.ToErrorCodeString(code),
                        errorCodeName = code.ToString(),
                        fieldName,
                        elementId,
                        message = safeMessage
                    }
                };

            var payload = new Dictionary<string, object?>
            {
                ["succeeded"] = false,
                ["errorCode"] = McpErrorSanitizer.ToErrorCodeString(code),
                ["errorCodeName"] = code.ToString(),
                ["message"] = safeMessage,
                ["validationErrors"] = issuesList
            };

            if (extraFields != null)
            {
                foreach (var kv in extraFields)
                {
                    payload[kv.Key] = kv.Value;
                }
            }

            return new McpToolCallResult
            {
                IsError = true,
                Content = new List<McpContentBlock>
                {
                    McpContentBlock.CreateText(JsonSerializer.Serialize(payload, OutputJsonOptions))
                }
            };
        }

        private static object[] FormatIssues(IReadOnlyList<ValidationIssue> issues)
        {
            return issues.Select(i => (object)new
            {
                errorCode = McpErrorSanitizer.ToErrorCodeString(i.ErrorCode),
                errorCodeName = i.ErrorCode.ToString(),
                fieldName = i.FieldName,
                elementId = i.ElementId,
                message = McpErrorSanitizer.SanitizeMessage(i.Message)
            }).ToArray();
        }

        private static string RequireStringArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) ||
                prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"缺少必需的字符串参数：{name}。");
            }
            return prop.GetString()!;
        }

        private static JsonElement RequireObjectArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) ||
                prop.ValueKind != JsonValueKind.Object)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"缺少必需的对象参数：{name}。");
            }
            return prop;
        }

        private static string? GetOptionalStringArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.String)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为字符串。");
            }
            return prop.GetString();
        }

        private static bool GetOptionalBoolArg(JsonElement? args, string name, bool defaultValue)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return defaultValue;
            }
            if (prop.ValueKind != JsonValueKind.True && prop.ValueKind != JsonValueKind.False)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为布尔值。");
            }
            return prop.GetBoolean();
        }

        private static int GetOptionalIntArg(JsonElement? args, string name, int defaultValue)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return defaultValue;
            }
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var val))
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为整数。");
            }
            return val;
        }

        private static int? GetOptionalNullableIntArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var val))
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为整数。");
            }
            return val;
        }

        private static long? GetOptionalNullableLongArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out var val))
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为整数。");
            }
            return val;
        }

        private static double? GetOptionalNullableDoubleArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out var val))
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为数值。");
            }
            return val;
        }

        private static bool? GetOptionalNullableBoolArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.True && prop.ValueKind != JsonValueKind.False)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为布尔值。");
            }
            return prop.GetBoolean();
        }

        private static Dictionary<string, string>? GetOptionalStringDictArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.Object)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为字符串键值对象。");
            }

            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in prop.EnumerateObject())
            {
                if (kv.Value.ValueKind == JsonValueKind.Null)
                {
                    dict[kv.Name] = string.Empty;
                }
                else if (kv.Value.ValueKind == JsonValueKind.String)
                {
                    dict[kv.Name] = kv.Value.GetString() ?? string.Empty;
                }
                else
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name}.{kv.Name} 必须为字符串。");
                }
            }
            return dict;
        }

        private static Dictionary<string, long>? GetOptionalLongDictArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.Object)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为整数键值对象。");
            }

            var dict = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var kv in prop.EnumerateObject())
            {
                if (kv.Value.ValueKind != JsonValueKind.Number || !kv.Value.TryGetInt64(out var val))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name}.{kv.Name} 必须为整数。");
                }
                dict[kv.Name] = val;
            }
            return dict;
        }

        private static Dictionary<string, SerialRuleConfirmation>? GetOptionalConfirmationsArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (prop.ValueKind != JsonValueKind.Object)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"参数 {name} 必须为对象。");
            }

            var result = JsonSerializer.Deserialize<Dictionary<string, SerialRuleConfirmation>>(prop.GetRawText(), InputJsonOptions);
            return result;
        }

        private static List<string> DeserializeStringList(JsonElement prop, string paramName)
        {
            if (prop.ValueKind != JsonValueKind.Array)
            {
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"{paramName} 必须为字符串数组。");
            }
            var list = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"{paramName} 仅允许字符串项。");
                }
                list.Add(item.GetString() ?? string.Empty);
            }
            return list;
        }

        private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                if (obj.TryGetProperty(name, out value))
                {
                    return true;
                }

                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }

            value = default;
            return false;
        }

        private static bool TryGetString(JsonElement obj, string name, out string value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.String)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 必须为字符串。");
                }
                value = prop.GetString() ?? string.Empty;
                return true;
            }
            value = string.Empty;
            return false;
        }

        private static bool TryGetBool(JsonElement obj, string name, out bool value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.True && prop.ValueKind != JsonValueKind.False)
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 必须为布尔值。");
                }
                value = prop.GetBoolean();
                return true;
            }
            value = false;
            return false;
        }

        private static bool TryGetInt(JsonElement obj, string name, out int value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out value))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 必须为整数。");
                }
                return true;
            }
            value = 0;
            return false;
        }

        private static bool TryGetNullableInt(JsonElement obj, string name, out int? value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Null)
                {
                    value = null;
                    return true;
                }
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var v))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 必须为整数或 null。");
                }
                value = v;
                return true;
            }
            value = null;
            return false;
        }

        private static bool TryGetDouble(JsonElement obj, string name, out double value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out value))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 必须为数值。");
                }
                return true;
            }
            value = 0;
            return false;
        }

        private static bool TryGetNullableDouble(JsonElement obj, string name, out double? value)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Null)
                {
                    value = null;
                    return true;
                }
                if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out var v))
                {
                    throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 必须为数值或 null。");
                }
                value = v;
                return true;
            }
            value = null;
            return false;
        }

        private static bool TryGetEnum<TEnum>(JsonElement obj, string name, out TEnum value) where TEnum : struct, Enum
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<TEnum>(prop.GetString(), ignoreCase: true, out value))
                {
                    return true;
                }
                if (prop.ValueKind == JsonValueKind.Number &&
                    prop.TryGetInt32(out var intVal) &&
                    Enum.IsDefined(typeof(TEnum), intVal))
                {
                    value = (TEnum)Enum.ToObject(typeof(TEnum), intVal);
                    return true;
                }
                throw new AutoLabelException(AutoLabelErrorCode.InvalidArgument, $"字段 {name} 包含不支持的枚举值。");
            }
            value = default;
            return false;
        }

        private sealed class GuardedTemplateLockProvider : ITemplateLockProvider
        {
            private readonly ITemplateLockProvider _inner;
            private readonly IWorkspacePathGuard _pathGuard;

            public GuardedTemplateLockProvider(ITemplateLockProvider inner, IWorkspacePathGuard pathGuard)
            {
                _inner = inner;
                _pathGuard = pathGuard;
            }

            public async Task<IDisposable> AcquireAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default)
            {
                var innerLock = await _inner.AcquireAsync(templatePath, timeout, ct).ConfigureAwait(false);
                try
                {
                    var revalidated = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: true);
                    if (!string.Equals(revalidated, templatePath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.InvalidArgument,
                            "目标路径在等待跨进程锁期间发生变化，已拒绝打印。");
                    }
                    return innerLock;
                }
                catch
                {
                    innerLock.Dispose();
                    throw;
                }
            }
        }

        private sealed class PreviewRenderOutcome
        {
            public bool Succeeded { get; set; }
            public AutoLabelErrorCode ErrorCode { get; set; } = AutoLabelErrorCode.None;
            public string? ErrorMessage { get; set; }
            public byte[]? PngBytes { get; set; }
            public int WidthPx { get; set; }
            public int HeightPx { get; set; }
            public Dictionary<string, string> ResolvedFieldValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
            public List<ValidationIssue> ValidationIssues { get; set; } = new List<ValidationIssue>();
        }
    }
}
