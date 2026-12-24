using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using LabelCraft.Rendering.Layout;
using SkiaSharp;

namespace LabelCraft.Mcp.Services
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

        private static readonly JsonSerializerOptions PatchSerializeJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly HashSet<string> PatchAllowedProperties = new HashSet<string>(
            new[] { "name", "page", "calibrationOffset", "layers", "upsertLayers", "removeLayerIds", "upsertFields", "removeFieldIds", "upsertElements", "patchElements", "removeElementIds", "upsertAssets", "removeAssetNames" },
            StringComparer.Ordinal);

        private const int MaxAssetSizeBytes = 10 * 1024 * 1024;

        private static readonly HashSet<string> AllowedImageAssetExtensions = new HashSet<string>(
            new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> AssetDescriptorAllowedProperties = new HashSet<string>(
            new[] { "base64", "filePath" },
            StringComparer.Ordinal);

        private static readonly Regex DataImageBase64PrefixRegex = new Regex(
            @"^data:image/[A-Za-z0-9.+\-]+;base64,",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly HashSet<string> PatchPageAllowedProperties = new HashSet<string>(
            new[] { "labelWidthMm", "labelHeightMm", "columns", "columnGapMm", "rowGapMm", "totalRowWidthMm" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> PatchCalibrationOffsetAllowedProperties = new HashSet<string>(
            new[] { "offsetXMm", "offsetYMm" },
            StringComparer.Ordinal);

        private static readonly Regex UnmappedPropertyRegex = new Regex(
            @"The JSON property '([A-Za-z0-9_\-]+)' could not be mapped",
            RegexOptions.Compiled);

        private static readonly Regex SafeJsonPathRegex = new Regex(
            @"^\$(?:(?:\.[A-Za-z0-9_\-]+)|(?:\[\d+\]))*$",
            RegexOptions.Compiled);

        private static readonly Dictionary<string, HashSet<string>> ToolAllowedProperties = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["get_label_schema"] = new HashSet<string>(StringComparer.Ordinal),
            ["list_printers"] = new HashSet<string>(StringComparer.Ordinal),
            ["inspect_label"] = new HashSet<string>(new[] { "templatePath" }, StringComparer.Ordinal),
            ["create_label"] = new HashSet<string>(new[] { "templatePath", "template", "assets", "overwrite", "previewDpi", "previewFieldValues" }, StringComparer.Ordinal),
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
            }, StringComparer.Ordinal),
            ["export_albl_to_bartender"] = new HashSet<string>(new[]
            {
                "sourcePath",
                "outputPath",
                "targetVersion",
                "renderDpi",
                "exportSpecJson",
                "overwrite",
                "fieldValues"
            }, StringComparer.Ordinal)
        };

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
        private readonly IBarTenderBtwExporter _barTenderBtwExporter;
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
            IBarTenderSdkProbe? barTenderSdkProbe = null,
            IBarTenderBtwExporter? barTenderBtwExporter = null)
        {
            _pathGuard = pathGuard ?? throw new ArgumentNullException(nameof(pathGuard));
            _repository = repository ?? new AlblTemplateRepository();
            _lockProvider = lockProvider ?? new CrossProcessTemplateLockProvider();
            _validator = validator ?? new LabelValidator(new SkiaTextOverflowEvaluator());
            _expander = expander ?? new BatchDataExpander();
            _fontChecker = fontChecker ?? new SkiaFontChecker();
            _renderer = renderer ?? new SkiaLabelRenderer(_expander, new ZXingBarcodeEncoder(), _fontChecker);
            _logger = logger ?? new FileDiagnosticLogger();
            _printBackend = printBackend ?? new AutoRoutingPrintBackend(_renderer, _logger, _expander);
            _printerEnumerator = printerEnumerator ?? new WindowsPrinterEnumerator(_printBackend);
            _clock = clock ?? SystemClock.Instance;
            _barTenderSdkProbe = barTenderSdkProbe ?? LocalBarTender2016SdkProbe.Instance;
            _barTenderBtwExporter = barTenderBtwExporter ?? NativeBarTenderBtwExporter.Instance;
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
                    "export_albl_to_bartender" => await HandleExportAlblToBarTenderAsync(arguments, ct).ConfigureAwait(false),
                    _ => CreateErrorResult(LabelCraftErrorCode.InvalidArgument, $"未知工具：{name}")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("McpTools", ex.ErrorCode.ToString(), ex.Message);
                return CreateErrorResult(ex.ErrorCode, ex.Message, fieldName: ex.FieldName, elementId: ex.ElementId);
            }
            catch (JsonException ex)
            {
                _logger.LogError("McpTools", LabelCraftErrorCode.InvalidArgument.ToString(), "工具参数 JSON 格式非法。", ex);
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, FormatJsonDeserializationError(ex, "工具参数 JSON"));
            }
            catch (Exception ex)
            {
                _logger.LogError("McpTools", LabelCraftErrorCode.InternalError.ToString(), $"MCP 工具 {name} 发生未预期内部异常。", ex);
                return CreateErrorResult(LabelCraftErrorCode.InternalError, "服务处理发生内部错误，请查看本地诊断日志。");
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
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（previewDpi）必须为大于零的整数。");
            }

            Dictionary<string, byte[]>? incomingAssets = null;
            if (args.HasValue && TryGetPropertyCaseInsensitive(args.Value, "assets", out var assetsProp) && assetsProp.ValueKind != JsonValueKind.Null)
            {
                incomingAssets = ParseAssetsObject(assetsProp, "assets");
            }

            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: false);

            var template = DeserializeTemplateStrictly(templateElement);
            TemplateMergeHelper.NormalizeIdsAndFieldNames(template);

            if (IsDpiExceedingSafePixelRange(template, previewDpi))
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（previewDpi）超出可渲染像素尺寸范围。");
            }

            using (await _lockProvider.AcquireAsync(safePath, _lockTimeout, ct).ConfigureAwait(false))
            {
                // Re-validate whitelist, parent chain reparse points, and hard links INSIDE lock (prevents TOCTOU).
                var verifiedPath = RevalidatePathInsideLock(templatePath, safePath, requireExistingFile: false);

                Guid effectiveId = template.TemplateId != Guid.Empty ? template.TemplateId : Guid.NewGuid();
                DateTime createdAtUtc = DateTime.UtcNow;
                var runtimeState = new TemplateRuntimeState();
                var mergedAssets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

                if (File.Exists(verifiedPath))
                {
                    if (!overwrite)
                    {
                        return CreateErrorResult(
                            LabelCraftErrorCode.SerialStateWriteFailed,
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
                    mergedAssets = TemplateMergeHelper.CloneAssets(existing.Assets);
                }

                if (incomingAssets != null)
                {
                    foreach (var kv in incomingAssets)
                    {
                        mergedAssets[kv.Key] = kv.Value;
                    }
                }

                ValidateImageElementAssets(template, mergedAssets);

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
                    Assets = mergedAssets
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
                    assetNames = loaded.Assets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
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
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（previewDpi）必须为大于零的整数。");
            }

            Guid? expectedTemplateId = null;
            if (!string.IsNullOrWhiteSpace(expectedTemplateIdRaw))
            {
                if (!Guid.TryParse(expectedTemplateIdRaw, out var parsedGuid))
                {
                    return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "expectedTemplateId 必须为有效的 GUID 字符串。");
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
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "目标模板文件已被外部替换为其他模板，已阻止盲目覆盖；请重新调用 inspect_label 获取最新状态。");
                }

                if (!string.Equals(diskFingerprint, expectedFingerprint, StringComparison.Ordinal))
                {
                    return CreateErrorResult(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "目标模板设计内容已被外部修改（设计态指纹不匹配），已阻止盲目覆盖；请重新调用 inspect_label 后重试。");
                }

                var updatedTemplate = TemplateMergeHelper.CloneTemplate(diskLoaded.Template);
                var clonedAssets = TemplateMergeHelper.CloneAssets(diskLoaded.Assets);
                ApplyPatch(updatedTemplate, clonedAssets, patchElement);
                TemplateMergeHelper.NormalizeIdsAndFieldNames(updatedTemplate);
                ValidateImageElementAssets(updatedTemplate, clonedAssets);

                if (IsDpiExceedingSafePixelRange(updatedTemplate, previewDpi))
                {
                    return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（previewDpi）超出可渲染像素尺寸范围。");
                }

                var effectiveId = diskTemplateId != Guid.Empty ? diskTemplateId : Guid.NewGuid();
                updatedTemplate.TemplateId = effectiveId;
                var schemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(updatedTemplate);
                updatedTemplate.SchemaVersion = schemaVersion;

                // Preserve & prune authoritative disk runtime state (Latest LastUsedNumber / SerialProgressMap / LastManualValues).
                var mergedRuntimeState = TemplateMergeHelper.ReconcileRuntimeState(updatedTemplate, diskLoaded.RuntimeState);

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
                    assetNames = mergedLoaded.Assets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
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
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（dpi）必须为大于零的整数。");
            }
            if (maxWidthPx.HasValue && maxWidthPx.Value <= 0)
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "缩略图最大宽度（maxWidthPx）必须为大于零的整数。");
            }
            if (maxHeightPx.HasValue && maxHeightPx.Value <= 0)
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "缩略图最大高度（maxHeightPx）必须为大于零的整数。");
            }

            var safePath = _pathGuard.ResolveAndValidatePath(templatePath, requireExistingFile: true);

            using (await AcquireReadOnlyLockAsync(safePath, ct).ConfigureAwait(false))
            {
                // Re-validate whitelist, parent chain reparse points, and hard links INSIDE lock (prevents TOCTOU).
                var verifiedPath = RevalidatePathInsideLock(templatePath, safePath, requireExistingFile: true);
                var rawLoaded = await _repository.LoadAsync(verifiedPath, ct).ConfigureAwait(false);
                var loaded = rawLoaded;
                if (GlobalDataSourceResolver.HasGlobalReferences(rawLoaded.Template))
                {
                    var globalStore = new FileGlobalDataSourceStore(lockProvider: _lockProvider);
                    var globalDoc = await globalStore.LoadAsync(ct: ct).ConfigureAwait(false);
                    var projected = GlobalDataSourceResolver.Project(rawLoaded.Template, rawLoaded.RuntimeState, globalDoc);
                    if (projected.MissingReferences.Count > 0 && strictValidation)
                    {
                        var missingIssues = GlobalDataSourceResolver.BuildMissingValidationIssues(projected.MissingReferences);
                        return CreateErrorResult(
                            missingIssues[0].ErrorCode,
                            missingIssues[0].Message,
                            validationIssues: missingIssues);
                    }

                    loaded = new LoadedTemplate
                    {
                        Manifest = rawLoaded.Manifest,
                        Template = projected.EffectiveTemplate,
                        RuntimeState = projected.EffectiveRuntimeState,
                        Assets = rawLoaded.Assets,
                        PreviewPng = rawLoaded.PreviewPng
                    };
                }

                if (IsDpiExceedingSafePixelRange(loaded.Template, dpi))
                {
                    return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（dpi）超出可渲染像素尺寸范围。");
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
                    return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "不支持的打印模式（mode）。");
                }
            }

            if (mode == PrintMode.FixedContent || mode == PrintMode.SdkFixedSerial)
            {
                if (fixedQuantity <= 0)
                {
                    return CreateErrorResult(LabelCraftErrorCode.QuantityInvalid, "打印份数必须为大于零的整数。");
                }
            }
            else if (mode == PrintMode.SerialIncrement)
            {
                if (serialCount <= 0 || copiesPerSerial <= 0)
                {
                    return CreateErrorResult(LabelCraftErrorCode.QuantityInvalid, "流水号个数和每号份数必须为大于零的整数。");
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
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（previewDpi）必须为大于零的整数。");
            }

            if (labelWidthMm.HasValue && !BarTenderTemplateMigrationService.IsFinitePositive(labelWidthMm.Value))
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "标签宽度（labelWidthMm）必须为大于 0 的有限数值。");
            }

            if (labelHeightMm.HasValue && !BarTenderTemplateMigrationService.IsFinitePositive(labelHeightMm.Value))
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "标签高度（labelHeightMm）必须为大于 0 的有限数值。");
            }

            var safeSourcePath = _pathGuard.ResolveAndValidatePath(sourcePath, requireExistingFile: true);
            ValidateBarTenderSourceExtension(safeSourcePath);
            var safeOutputPath = _pathGuard.ResolveAndValidatePath(outputPath, requireExistingFile: false);

            if (string.Equals(safeSourcePath, safeOutputPath, StringComparison.OrdinalIgnoreCase))
            {
                return CreateErrorResult(
                    LabelCraftErrorCode.InvalidArgument,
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
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "等待锁期间源文件路径发生变化，已拒绝操作。");
                }

                if (string.Equals(verifiedSourcePath, verifiedOutputPath, StringComparison.OrdinalIgnoreCase))
                {
                    return CreateErrorResult(
                        LabelCraftErrorCode.InvalidArgument,
                        "禁止将目标输出路径设为源文件本身，请指定新的 .albl 输出路径。");
                }

                Guid? existingTemplateId = null;
                DateTime? existingCreatedAtUtc = null;
                if (File.Exists(verifiedOutputPath))
                {
                    if (!overwrite)
                    {
                        return CreateErrorResult(
                            LabelCraftErrorCode.SerialStateWriteFailed,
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
                        built.ErrorCode != LabelCraftErrorCode.None ? built.ErrorCode : LabelCraftErrorCode.InvalidArgument,
                        built.ErrorMessage ?? "生成 BarTender 迁移草稿失败。");
                }

                var loaded = built.Draft;
                TemplateMergeHelper.NormalizeIdsAndFieldNames(loaded.Template);

                if (IsDpiExceedingSafePixelRange(loaded.Template, previewDpi))
                {
                    return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "预览分辨率（previewDpi）超出可渲染像素尺寸范围。");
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

        private async Task<McpToolCallResult> HandleExportAlblToBarTenderAsync(JsonElement? args, CancellationToken ct)
        {
            var sourcePath = RequireStringArg(args, "sourcePath");
            var outputPath = RequireStringArg(args, "outputPath");
            var targetVersionRaw = GetOptionalStringArg(args, "targetVersion");
            var renderDpi = GetOptionalIntArg(args, "renderDpi", defaultValue: AlblToBtwExportOptions.DefaultRenderDpi);
            var exportSpecJson = GetOptionalBoolArg(args, "exportSpecJson", defaultValue: false);
            var overwrite = GetOptionalBoolArg(args, "overwrite", defaultValue: false);
            var fieldValues = GetOptionalStringDictArg(args, "fieldValues");

            var targetVersion = BarTenderTargetVersion.Version2016R1;
            if (!string.IsNullOrWhiteSpace(targetVersionRaw))
            {
                if (!BarTenderTargetVersionExtensions.TryParse(targetVersionRaw, out targetVersion))
                {
                    return CreateErrorResult(
                        LabelCraftErrorCode.InvalidArgument,
                        "不支持的 targetVersion，仅允许 2016R1 或 10.1。");
                }
            }

            if (renderDpi < AlblToBtwExportOptions.MinRenderDpi || renderDpi > AlblToBtwExportOptions.MaxRenderDpi)
            {
                return CreateErrorResult(
                    LabelCraftErrorCode.InvalidArgument,
                    $"导出分辨率（renderDpi）必须在 {AlblToBtwExportOptions.MinRenderDpi}～{AlblToBtwExportOptions.MaxRenderDpi} 之间。");
            }

            var safeSourcePath = _pathGuard.ResolveAndValidatePath(sourcePath, requireExistingFile: true);
            if (!TemplateFileExtensions.IsSupportedTemplatePath(safeSourcePath))
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "源文件扩展名必须为 .lcf 或 .albl。");
            }

            var safeOutputPath = _pathGuard.ResolveAndValidatePath(outputPath, requireExistingFile: false);
            if (!string.Equals(Path.GetExtension(safeOutputPath), ".btw", StringComparison.OrdinalIgnoreCase))
            {
                return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "目标文件扩展名必须为 .btw。");
            }

            if (string.Equals(safeSourcePath, safeOutputPath, StringComparison.OrdinalIgnoreCase))
            {
                return CreateErrorResult(
                    LabelCraftErrorCode.InvalidArgument,
                    "禁止将目标输出路径设为源文件本身，请指定新的 .btw 输出路径。");
            }

            using (await _lockProvider.AcquireAsync(safeOutputPath, _lockTimeout, ct).ConfigureAwait(false))
            {
                // Re-validate output path and open handle-bound verified read-only source INSIDE lock (eliminates TOCTOU).
                var verifiedOutputPath = RevalidatePathInsideLock(outputPath, safeOutputPath, requireExistingFile: false);
                using var verifiedSourceStream = _pathGuard.OpenVerifiedReadOnlySource(sourcePath, out var verifiedSourcePath);

                if (!string.Equals(verifiedSourcePath, safeSourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "等待锁期间源文件路径发生变化，已拒绝操作。");
                }

                if (string.Equals(verifiedSourcePath, verifiedOutputPath, StringComparison.OrdinalIgnoreCase))
                {
                    return CreateErrorResult(
                        LabelCraftErrorCode.InvalidArgument,
                        "禁止将目标输出路径设为源文件本身，请指定新的 .btw 输出路径。");
                }

                if (exportSpecJson)
                {
                    var expectedSpecPath = AlblToBtwExportService.BuildCompanionSpecJsonPath(verifiedOutputPath);
                    var validatedSpecPath = _pathGuard.ResolveAndValidatePath(expectedSpecPath, requireExistingFile: false);
                    if (!string.Equals(validatedSpecPath, expectedSpecPath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            "伴随设计规格 JSON 路径未通过工作区安全校验，已拒绝导出。");
                    }
                }

                if (File.Exists(verifiedOutputPath) && !overwrite)
                {
                    return CreateErrorResult(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "目标 .btw 文件已存在，默认拒绝覆盖；如需覆盖请显式设置 overwrite=true。");
                }

                // Always load directly from handle-bound verifiedSourceStream (eliminates path re-open TOCTOU unconditionally, R1-01).
                var streamLoader = _repository as AlblTemplateRepository ?? new AlblTemplateRepository();
                var loaded = await streamLoader.LoadFromStreamAsync(verifiedSourceStream, ct).ConfigureAwait(false);
                if (IsDpiExceedingSafePixelRange(loaded.Template, renderDpi))
                {
                    return CreateErrorResult(LabelCraftErrorCode.InvalidArgument, "导出分辨率（renderDpi）超出可渲染像素尺寸范围。");
                }

                var exportResult = await AlblToBtwExportService.ExportFromLoadedTemplateAsync(
                    loaded: loaded,
                    sourceAlblPath: verifiedSourcePath,
                    outputBtwPath: verifiedOutputPath,
                    renderPngProvider: (template, assets, dpi, fv) =>
                    {
                        var rendered = RenderTemplatePreviewCore(
                            loaded,
                            fv != null ? new Dictionary<string, string>(fv, StringComparer.OrdinalIgnoreCase) : null,
                            dpi: dpi,
                            maxWidthPx: null,
                            maxHeightPx: null,
                            use1bpp: false,
                            strictValidation: false,
                            allowDesignEmptyRequired: true,
                            ct: ct,
                            allowDraftLayoutWarnings: true);

                        if (!rendered.Succeeded || rendered.PngBytes == null)
                        {
                            throw new LabelCraftException(
                                rendered.ErrorCode != LabelCraftErrorCode.None ? rendered.ErrorCode : LabelCraftErrorCode.InternalError,
                                rendered.ErrorMessage ?? "渲染源 .albl 模板失败，无法导出 .btw。");
                        }

                        return rendered.PngBytes;
                    },
                    options: new AlblToBtwExportOptions
                    {
                        TargetVersion = targetVersion,
                        RenderDpi = renderDpi,
                        Overwrite = overwrite,
                        ExportSpecJson = exportSpecJson,
                        WorkspaceRootToExclude = _pathGuard.CanonicalRoot,
                        FieldValues = fieldValues
                    },
                    exporter: _barTenderBtwExporter,
                    diagnosticLog: msg => _logger.LogInfo("McpAlblToBtwExport", msg),
                    ct: ct).ConfigureAwait(false);

                return CreateSuccessTextResult(new
                {
                    succeeded = true,
                    sourceFileName = Path.GetFileName(verifiedSourcePath),
                    outputFileName = Path.GetFileName(exportResult.OutputBtwPath),
                    outputSha256 = exportResult.OutputSha256,
                    targetVersion = exportResult.TargetVersion.ToProtocolToken(),
                    requestedTargetVersion = exportResult.RequestedTargetVersion.ToProtocolToken(),
                    actualFormatVersion = exportResult.ActualFormatVersionLabel,
                    compatibleVersion = exportResult.CompatibleVersionLabel,
                    renderDpi = exportResult.RenderDpi,
                    page = new
                    {
                        labelWidthMm = exportResult.LabelWidthMm,
                        labelHeightMm = exportResult.LabelHeightMm,
                        columns = exportResult.Columns,
                        columnGapMm = exportResult.ColumnGapMm,
                        rowGapMm = exportResult.RowGapMm
                    },
                    specJsonFileName = string.IsNullOrWhiteSpace(exportResult.SpecJsonPath)
                        ? null
                        : Path.GetFileName(exportResult.SpecJsonPath),
                    isStaticRasterImageOnly = exportResult.IsStaticRasterImageOnly,
                    warnings = exportResult.Warnings
                });
            }
        }

        private static void ValidateBarTenderSourceExtension(string canonicalPath)
        {
            var ext = Path.GetExtension(canonicalPath);
            if (!string.Equals(ext, ".btw", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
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
            var printableElements = TemplateLayerResolver.GetOrderedElementsForPrint(loaded.Template, mergedManualInputs);
            var missingFonts = _fontChecker.FindMissingFonts(loaded.Template, printableElements);

            var virtualMedia = new PrinterMediaInfo
            {
                PrinterName = "LabelCraftMcpPreviewVirtual",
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
                    var enrichedIssues = EnrichValidationIssues(loaded.Template, preCheck.Issues);
                    var first = enrichedIssues[0];
                    return new PreviewRenderOutcome
                    {
                        Succeeded = false,
                        ErrorCode = first.ErrorCode,
                        ErrorMessage = first.Message,
                        ValidationIssues = enrichedIssues
                    };
                }

                var allowTextOverflowPreCheck = !allowDesignEmptyRequired || allowDraftLayoutWarnings;
                var hardError = preCheck.Issues.FirstOrDefault(i => !IsNonFatalPreviewPreCheckIssue(i.ErrorCode, allowTextOverflowPreCheck));
                if (hardError != null)
                {
                    var enrichedIssues = EnrichValidationIssues(loaded.Template, preCheck.Issues);
                    var enrichedHard = enrichedIssues.FirstOrDefault(i => !IsNonFatalPreviewPreCheckIssue(i.ErrorCode, allowTextOverflowPreCheck)) ?? enrichedIssues[0];
                    return new PreviewRenderOutcome
                    {
                        Succeeded = false,
                        ErrorCode = enrichedHard.ErrorCode,
                        ErrorMessage = enrichedHard.Message,
                        ValidationIssues = enrichedIssues
                    };
                }

                nonFatalIssues.AddRange(EnrichValidationIssues(loaded.Template, preCheck.Issues));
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
                    ErrorCode = LabelCraftErrorCode.TemplateCorrupted,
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
                    : (code, msg, elementId) =>
                    {
                        if (nonFatalIssues.Any(i => i.ErrorCode == code && string.Equals(i.ElementId, elementId, StringComparison.Ordinal)))
                        {
                            return;
                        }
                        nonFatalIssues.Add(new ValidationIssue
                        {
                            ErrorCode = code,
                            ElementId = elementId,
                            Message = msg
                        });
                    }
            };

            ct.ThrowIfCancellationRequested();
            SKBitmap rendered;
            try
            {
                rendered = _renderer.RenderLabel(loaded.Template, expanded, loaded.Assets, renderOptions);
            }
            catch (LabelCraftException ex)
            {
                var enrichedMessage = EnrichValidationMessage(loaded.Template, ex.Message, ex.FieldName, ex.ElementId);
                return new PreviewRenderOutcome
                {
                    Succeeded = false,
                    ErrorCode = ex.ErrorCode,
                    ErrorMessage = enrichedMessage,
                    ValidationIssues = new List<ValidationIssue>
                    {
                        new ValidationIssue
                        {
                            ErrorCode = ex.ErrorCode,
                            FieldName = ex.FieldName,
                            ElementId = ex.ElementId,
                            Message = enrichedMessage
                        }
                    }
                };
            }
            using var renderedDisposable = rendered;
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
                            ErrorCode = LabelCraftErrorCode.InternalError,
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
                            ErrorCode = LabelCraftErrorCode.InternalError,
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
                var sanitizedJson = StripReadOnlyTemplateProperties(templateElement);
                template = JsonSerializer.Deserialize<LabelTemplate>(sanitizedJson, InputJsonOptions);
            }
            catch (JsonException ex)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    FormatJsonDeserializationError(ex, "模板结构 JSON"));
            }
            catch (NotSupportedException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "模板元素缺少有效的 type 类型标识（支持 text/barcode/image/line/rect），请调用 get_label_schema 核对。");
            }

            if (template == null ||
                template.Page == null ||
                template.CalibrationOffset == null ||
                template.Fields == null ||
                template.Elements == null)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板核心结构缺失（page、calibrationOffset、fields 或 elements 不能为空）。");
            }

            if (template.Fields.Any(f => f == null))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "模板字段列表包含空项。");
            }

            foreach (var el in template.Elements)
            {
                if (el == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "模板元素列表包含空项。");
                }
                if (el is TextElement t && (t.Segments == null || t.Segments.Any(s => s == null)))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "文字元素缺少有效数据段列表。");
                }
                if (el is BarcodeElement b && (b.Segments == null || b.Segments.Any(s => s == null)))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "条码元素缺少有效数据段列表。");
                }
            }

            return template;
        }

        private static string StripReadOnlyTemplateProperties(JsonElement templateElement)
        {
            var raw = templateElement.GetRawText();
            if (!TryGetPropertyCaseInsensitive(templateElement, "page", out var pageEl) ||
                pageEl.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyCaseInsensitive(pageEl, "totalRowWidthMm", out _))
            {
                return raw;
            }

            if (JsonNode.Parse(raw) is JsonObject rootObj)
            {
                var pageKey = FindKeyCaseInsensitive(rootObj, "page");
                if (pageKey != null && rootObj[pageKey] is JsonObject pageObj)
                {
                    var totalRowKey = FindKeyCaseInsensitive(pageObj, "totalRowWidthMm");
                    if (totalRowKey != null)
                    {
                        pageObj.Remove(totalRowKey);
                    }
                }
                return rootObj.ToJsonString();
            }

            return raw;
        }

        private void ApplyPatch(LabelTemplate target, Dictionary<string, byte[]> assets, JsonElement patch)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (assets == null) throw new ArgumentNullException(nameof(assets));
            if (patch.ValueKind != JsonValueKind.Object)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch 必须为 JSON 对象。");
            }

            ValidateAllowedProperties(patch, PatchAllowedProperties, "patch");
            var touched = false;

            if (TryGetPropertyCaseInsensitive(patch, "name", out var nameProp))
            {
                if (nameProp.ValueKind != JsonValueKind.String)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.name 必须为字符串。");
                }
                target.Name = nameProp.GetString() ?? string.Empty;
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "page", out var pageProp))
            {
                if (pageProp.ValueKind != JsonValueKind.Object)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.page 必须为对象。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.calibrationOffset 必须为对象。");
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

            if (TryGetPropertyCaseInsensitive(patch, "layers", out var layersProp))
            {
                if (layersProp.ValueKind == JsonValueKind.Null)
                {
                    target.Layers = null;
                }
                else if (layersProp.ValueKind == JsonValueKind.Array)
                {
                    List<LabelLayer>? layers;
                    try
                    {
                        layers = JsonSerializer.Deserialize<List<LabelLayer>>(layersProp.GetRawText(), InputJsonOptions);
                    }
                    catch (JsonException ex)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            FormatJsonDeserializationError(ex, "patch.layers"));
                    }
                    if (layers == null || layers.Any(l => l == null))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.layers 包含空项。");
                    }
                    target.Layers = layers;
                }
                else
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.layers 必须为数组或 null。");
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeLayerIds", out var remLayersProp))
            {
                var ids = DeserializeStringList(remLayersProp, "patch.removeLayerIds");
                var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
                target.Layers?.RemoveAll(l => l != null && idSet.Contains(l.Id));
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertLayers", out var upsertLayersProp))
            {
                if (upsertLayersProp.ValueKind != JsonValueKind.Array)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertLayers 必须为数组。");
                }
                List<LabelLayer>? layers;
                try
                {
                    layers = JsonSerializer.Deserialize<List<LabelLayer>>(upsertLayersProp.GetRawText(), InputJsonOptions);
                }
                catch (JsonException ex)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        FormatJsonDeserializationError(ex, "patch.upsertLayers"));
                }
                if (layers == null || layers.Any(l => l == null))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertLayers 包含空项。");
                }

                target.Layers ??= new List<LabelLayer> { LabelLayer.CreateImplicitDefault() };
                foreach (var layer in layers)
                {
                    var idx = string.IsNullOrWhiteSpace(layer.Id)
                        ? -1
                        : target.Layers.FindIndex(l => l != null && string.Equals(l.Id, layer.Id, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        target.Layers[idx] = layer;
                    }
                    else
                    {
                        target.Layers.Add(layer);
                    }
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertFields", out var upsertFieldsProp))
            {
                if (upsertFieldsProp.ValueKind != JsonValueKind.Array)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertFields 必须为数组。");
                }
                List<TemplateField>? fields;
                try
                {
                    fields = JsonSerializer.Deserialize<List<TemplateField>>(upsertFieldsProp.GetRawText(), InputJsonOptions);
                }
                catch (JsonException ex)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        FormatJsonDeserializationError(ex, "patch.upsertFields"));
                }
                if (fields == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "无法解析 patch.upsertFields。");
                }

                foreach (var field in fields)
                {
                    if (field == null)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertFields 包含空项。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.upsertElements 必须为数组。");
                }
                List<LabelElement>? elements;
                try
                {
                    elements = JsonSerializer.Deserialize<List<LabelElement>>(upsertElProp.GetRawText(), InputJsonOptions);
                }
                catch (JsonException ex)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        FormatJsonDeserializationError(ex, "patch.upsertElements"));
                }
                catch (NotSupportedException)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "patch.upsertElements 中的元素缺少有效的 type 类型标识（text/barcode/image/line/rect），请调用 get_label_schema 核对。");
                }
                if (elements == null || elements.Any(e => e == null))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertElements 包含空项。");
                }

                foreach (var el in elements)
                {
                    if (el is TextElement t && (t.Segments == null || t.Segments.Any(s => s == null)))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertElements 中的文字元素缺少有效数据段列表。");
                    }
                    if (el is BarcodeElement b && (b.Segments == null || b.Segments.Any(s => s == null)))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "patch.upsertElements 中的条码元素缺少有效数据段列表。");
                    }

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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.patchElements 必须为数组。");
                }

                foreach (var item in patchElProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.patchElements 的每一项必须为对象。");
                    }

                    if (!TryGetPropertyCaseInsensitive(item, "id", out var idProp) ||
                        idProp.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(idProp.GetString()))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch.patchElements 的每一项必须包含非空 id。");
                    }

                    var id = idProp.GetString()!;
                    var existingIdx = target.Elements.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
                    if (existingIdx < 0)
                    {
                        var safeMissingId = SanitizeDisplayToken(id);
                        throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"未找到要修改的画布元素：{safeMissingId}。", elementId: safeMissingId);
                    }

                    target.Elements[existingIdx] = ApplyElementPatch(target.Elements[existingIdx], item);
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "upsertAssets", out var upsertAssetsProp) &&
                upsertAssetsProp.ValueKind != JsonValueKind.Null)
            {
                var parsedAssets = ParseAssetsObject(upsertAssetsProp, "patch.upsertAssets");
                foreach (var kv in parsedAssets)
                {
                    assets[kv.Key] = kv.Value;
                }
                touched = true;
            }

            if (TryGetPropertyCaseInsensitive(patch, "removeAssetNames", out var removeAssetsProp) &&
                removeAssetsProp.ValueKind != JsonValueKind.Null)
            {
                var names = DeserializeStringList(removeAssetsProp, "patch.removeAssetNames");
                foreach (var rawName in names)
                {
                    ValidateSafeAssetFileName(rawName, "patch.removeAssetNames");
                    var referencingEl = target.Elements
                        .OfType<ImageElement>()
                        .FirstOrDefault(img => string.Equals(img.AssetFileName, rawName, StringComparison.OrdinalIgnoreCase));
                    if (referencingEl != null)
                    {
                        var safeAssetName = SanitizeDisplayToken(rawName);
                        var safeElementId = SanitizeDisplayToken(referencingEl.Id);
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            $"图片资源 {safeAssetName} 仍被图片元素 {safeElementId} 引用，无法删除；请先移除该元素或更新其 assetFileName 后再删除。",
                            elementId: safeElementId);
                    }
                    assets.Remove(rawName);
                }
                touched = true;
            }

            if (!touched)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "patch 未包含任何可识别的增量修改项。");
            }
        }

        private Dictionary<string, byte[]> ParseAssetsObject(JsonElement assetsProp, string context)
        {
            if (assetsProp.ValueKind != JsonValueKind.Object)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context} 必须为 JSON 对象（键为图片资源文件名，值为 Base64 字符串或 {{ base64 }} / {{ filePath }} 对象）。");
            }

            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in assetsProp.EnumerateObject())
            {
                var assetName = prop.Name;
                ValidateSafeAssetFileName(assetName, context);
                var safeAssetName = SanitizeDisplayToken(assetName);

                if (result.ContainsKey(assetName))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"{context} 包含重复的图片资源文件名（忽略大小写）：{safeAssetName}。");
                }

                var bytes = ResolveSingleAssetBytes(prop.Value, safeAssetName, context);
                ValidateDecodableImageBytes(bytes, safeAssetName, context);
                result[assetName] = bytes;
            }

            return result;
        }

        private byte[] ResolveSingleAssetBytes(JsonElement assetValue, string safeAssetName, string context)
        {
            if (assetValue.ValueKind == JsonValueKind.String)
            {
                return DecodeBase64ImageBytes(assetValue.GetString(), safeAssetName, context);
            }

            if (assetValue.ValueKind == JsonValueKind.Object)
            {
                ValidateAllowedProperties(assetValue, AssetDescriptorAllowedProperties, $"{context}.{safeAssetName}");

                var hasBase64 = assetValue.TryGetProperty("base64", out var base64Prop);
                var hasFilePath = assetValue.TryGetProperty("filePath", out var filePathProp);
                if (hasBase64 == hasFilePath)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"{context}.{safeAssetName} 必须且仅能指定 base64 或 filePath 之一。");
                }

                if (hasBase64)
                {
                    if (base64Prop.ValueKind != JsonValueKind.String)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            $"{context}.{safeAssetName}.base64 必须为字符串。");
                    }
                    return DecodeBase64ImageBytes(base64Prop.GetString(), safeAssetName, context);
                }

                if (filePathProp.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(filePathProp.GetString()))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"{context}.{safeAssetName}.filePath 必须为非空字符串。");
                }

                return ReadVerifiedWorkspaceImageBytes(filePathProp.GetString()!, safeAssetName, context);
            }

            throw new LabelCraftException(
                LabelCraftErrorCode.InvalidArgument,
                $"{context}.{safeAssetName} 必须为 Base64 字符串，或包含 base64 / filePath 的 JSON 对象。");
        }

        private static byte[] DecodeBase64ImageBytes(string? raw, string safeAssetName, string context)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 的 Base64 图片数据不能为空。");
            }

            var trimmed = raw!.Trim();
            if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var match = DataImageBase64PrefixRegex.Match(trimmed);
                if (!match.Success)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"{context}.{safeAssetName} 的 data URI 格式非法，仅支持 data:image/<type>;base64,<data>。");
                }
                trimmed = trimmed.Substring(match.Length).Trim();
            }

            if (string.IsNullOrEmpty(trimmed))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 的 Base64 图片数据不能为空。");
            }

            if (trimmed.Length > MaxAssetSizeBytes * 2)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 大小超出单张图片上限（10 MB）。");
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(trimmed);
            }
            catch (FormatException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 的 Base64 编码格式非法。");
            }

            if (bytes.Length == 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 的图片内容为空。");
            }

            if (bytes.Length > MaxAssetSizeBytes)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 大小超出单张图片上限（10 MB）。");
            }

            return bytes;
        }

        private byte[] ReadVerifiedWorkspaceImageBytes(string requestedFilePath, string safeAssetName, string context)
        {
            using var stream = _pathGuard.OpenVerifiedReadOnlySource(requestedFilePath, out _);
            if (stream.CanSeek && stream.Length > MaxAssetSizeBytes)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 大小超出单张图片上限（10 MB）。");
            }

            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            var totalRead = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalRead += read;
                if (totalRead > MaxAssetSizeBytes)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"{context}.{safeAssetName} 大小超出单张图片上限（10 MB）。");
                }
                ms.Write(buffer, 0, read);
            }

            var bytes = ms.ToArray();
            if (bytes.Length == 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context}.{safeAssetName} 的图片文件内容为空。");
            }

            return bytes;
        }

        private static void ValidateDecodableImageBytes(byte[] bytes, string safeAssetName, string context)
        {
            SKBitmap? decoded = null;
            try
            {
                decoded = SKBitmap.Decode(bytes);
            }
            catch
            {
                decoded = null;
            }

            using (decoded)
            {
                if (decoded == null || decoded.Width <= 0 || decoded.Height <= 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"{context}.{safeAssetName} 不是合法可解码的图片文件（仅支持有效 PNG/JPEG/BMP/GIF/WEBP 图片）。");
                }
            }
        }

        private static void ValidateSafeAssetFileName(string? assetFileName, string context)
        {
            var safeName = SanitizeDisplayToken(assetFileName);
            if (string.IsNullOrWhiteSpace(assetFileName))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context} 包含非法的图片资源文件名：{safeName}。");
            }

            try
            {
                LoadedTemplate.ValidateSafeAssetFileName(assetFileName!);
            }
            catch (Exception ex) when (ex is LabelCraftException || ex is ArgumentException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context} 包含非法的图片资源文件名：{safeName}。");
            }

            var dotIndex = assetFileName!.LastIndexOf('.');
            if (dotIndex <= 0 || dotIndex == assetFileName.Length - 1)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context} 中的图片资源 {safeName} 缺少合法的图片扩展名（支持 .png/.jpg/.jpeg/.bmp/.gif/.webp）。");
            }

            var ext = assetFileName.Substring(dotIndex);
            if (!AllowedImageAssetExtensions.Contains(ext))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"{context} 中的图片资源 {safeName} 使用了不支持的扩展名（仅支持 .png/.jpg/.jpeg/.bmp/.gif/.webp）。");
            }
        }

        private static void ValidateImageElementAssets(LabelTemplate template, IReadOnlyDictionary<string, byte[]> assets)
        {
            foreach (var img in template.Elements.OfType<ImageElement>())
            {
                var safeElementId = SanitizeDisplayToken(img.Id);
                if (string.IsNullOrWhiteSpace(img.AssetFileName))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"图片元素 {safeElementId} 缺少 assetFileName，请指定图片资源文件名并通过 assets（create_label）或 patch.upsertAssets（update_label）传入 Base64 图片或工作区相对 filePath。",
                        elementId: safeElementId);
                }

                ValidateSafeAssetFileName(img.AssetFileName, $"图片元素 {safeElementId}");

                if (!assets.TryGetValue(img.AssetFileName, out var bytes) || bytes == null || bytes.Length == 0)
                {
                    var safeAssetName = SanitizeDisplayToken(img.AssetFileName);
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"图片元素 {safeElementId} 引用的图片资源 {safeAssetName} 不存在，请通过 assets（create_label）或 patch.upsertAssets（update_label）传入 Base64 图片或工作区相对 filePath。",
                        elementId: safeElementId);
                }
            }
        }

        private static LabelElement ApplyElementPatch(LabelElement existing, JsonElement patchItem)
        {
            var expectedType = GetElementTypeDiscriminator(existing);
            var existingJson = JsonSerializer.Serialize<LabelElement>(existing, PatchSerializeJsonOptions);
            var existingObj = JsonNode.Parse(existingJson) as JsonObject
                ?? throw new LabelCraftException(LabelCraftErrorCode.InternalError, "无法序列化目标画布元素。");

            // Ensure polymorphic type discriminator is placed first.
            var merged = new JsonObject
            {
                ["type"] = expectedType
            };
            foreach (var kv in existingObj.ToList())
            {
                if (string.Equals(kv.Key, "type", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                existingObj.Remove(kv.Key);
                merged[kv.Key] = kv.Value;
            }

            var supportsTextShorthand = existing is TextElement || existing is BarcodeElement;
            var hasExplicitSegments = TryGetPropertyCaseInsensitive(patchItem, "segments", out _);

            var safeExistingId = SanitizeDisplayToken(existing.Id);
            foreach (var prop in patchItem.EnumerateObject())
            {
                if (string.Equals(prop.Name, "type", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value.ValueKind != JsonValueKind.String ||
                        !string.Equals(prop.Value.GetString(), expectedType, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            $"patchElements 不允许修改元素 {safeExistingId} 的类型（原类型: {expectedType}）。",
                            elementId: safeExistingId);
                    }
                    continue;
                }

                if (string.Equals(prop.Name, "id", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value.ValueKind != JsonValueKind.String ||
                        !string.Equals(prop.Value.GetString(), existing.Id, StringComparison.Ordinal))
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            $"patchElements 不允许修改元素 {safeExistingId} 的 id。",
                            elementId: safeExistingId);
                    }
                    continue;
                }

                if (supportsTextShorthand && string.Equals(prop.Name, "text", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            $"patch.patchElements[{safeExistingId}] 的字段 text 必须为字符串。",
                            elementId: safeExistingId);
                    }
                    if (!hasExplicitSegments)
                    {
                        RemoveKeyCaseInsensitive(merged, "segments");
                        merged["segments"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["isFieldReference"] = false,
                                ["value"] = prop.Value.GetString() ?? string.Empty
                            }
                        };
                    }
                    continue;
                }

                RemoveKeyCaseInsensitive(merged, prop.Name);
                merged[prop.Name] = JsonNode.Parse(prop.Value.GetRawText());
            }

            LabelElement? deserialized;
            try
            {
                deserialized = JsonSerializer.Deserialize<LabelElement>(merged.ToJsonString(), InputJsonOptions);
            }
            catch (JsonException ex)
            {
                var safeElementId = SanitizeDisplayToken(existing.Id);
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    FormatJsonDeserializationError(ex, $"patch.patchElements[{safeElementId}]"),
                    elementId: safeElementId);
            }

            if (deserialized == null || deserialized.GetType() != existing.GetType())
            {
                var safeElementId = SanitizeDisplayToken(existing.Id);
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"无法应用元素 {safeElementId} 的局部补丁，结果类型无效。",
                    elementId: safeElementId);
            }

            if (deserialized is TextElement t && (t.Segments == null || t.Segments.Any(s => s == null)))
            {
                var safeElementId = SanitizeDisplayToken(existing.Id);
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"元素 {safeElementId} 的 segments 列表包含空项。",
                    elementId: safeElementId);
            }
            if (deserialized is BarcodeElement b && (b.Segments == null || b.Segments.Any(s => s == null)))
            {
                var safeElementId = SanitizeDisplayToken(existing.Id);
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"元素 {safeElementId} 的 segments 列表包含空项。",
                    elementId: safeElementId);
            }

            return deserialized;
        }

        private static string GetElementTypeDiscriminator(LabelElement element) => element switch
        {
            TextElement => "text",
            BarcodeElement => "barcode",
            ImageElement => "image",
            LineElement => "line",
            RectElement => "rect",
            _ => throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"不支持的元素类型：{element.GetType().Name}。")
        };

        private static string? FindKeyCaseInsensitive(JsonObject obj, string key)
        {
            foreach (var kv in obj)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return kv.Key;
                }
            }
            return null;
        }

        private static void RemoveKeyCaseInsensitive(JsonObject obj, string key)
        {
            var existingKey = FindKeyCaseInsensitive(obj, key);
            if (existingKey != null)
            {
                obj.Remove(existingKey);
            }
        }

        private static string FormatJsonDeserializationError(JsonException ex, string contextLabel)
        {
            string? unknownProperty = null;
            if (!string.IsNullOrEmpty(ex.Message))
            {
                var match = UnmappedPropertyRegex.Match(ex.Message);
                if (match.Success)
                {
                    unknownProperty = match.Groups[1].Value;
                }
            }

            string? safePath = null;
            if (!string.IsNullOrWhiteSpace(ex.Path) && SafeJsonPathRegex.IsMatch(ex.Path!))
            {
                safePath = ex.Path;
            }

            string? location = safePath;
            if (!string.IsNullOrEmpty(unknownProperty))
            {
                if (string.IsNullOrEmpty(location))
                {
                    location = "$." + unknownProperty;
                }
                else if (!location!.EndsWith("." + unknownProperty, StringComparison.OrdinalIgnoreCase))
                {
                    location = location + "." + unknownProperty;
                }
            }

            string message;
            if (!string.IsNullOrEmpty(unknownProperty))
            {
                message = $"{contextLabel} 存在未知属性 '{unknownProperty}'（位置: {location}），请调用 get_label_schema 核对合法字段名。";
            }
            else if (!string.IsNullOrEmpty(location))
            {
                message = $"{contextLabel} 存在未知属性或类型不匹配（位置: {location}），请调用 get_label_schema 核对合法字段名。";
            }
            else
            {
                message = $"{contextLabel} 存在未知属性或类型不匹配，请调用 get_label_schema 核对合法字段名。";
            }

            return McpErrorSanitizer.SanitizeMessage(message, $"{contextLabel} 存在未知属性或类型不匹配，请调用 get_label_schema 核对合法字段名。");
        }

        private static List<ValidationIssue> EnrichValidationIssues(LabelTemplate template, IReadOnlyList<ValidationIssue> issues)
        {
            return issues.Select(i => new ValidationIssue
            {
                ErrorCode = i.ErrorCode,
                FieldName = i.FieldName,
                ElementId = i.ElementId,
                Message = EnrichValidationMessage(template, i.Message, i.FieldName, i.ElementId)
            }).ToList();
        }

        private static string EnrichValidationMessage(LabelTemplate template, string? message, string? fieldName, string? elementId)
        {
            var baseMsg = McpErrorSanitizer.SanitizeMessage(message, "模板校验失败。");
            var prefixParts = new List<string>();

            if (!string.IsNullOrWhiteSpace(elementId) &&
                baseMsg.IndexOf(elementId!, StringComparison.OrdinalIgnoreCase) < 0)
            {
                var el = template.Elements?.FirstOrDefault(e => string.Equals(e.Id, elementId, StringComparison.Ordinal));
                var elLabel = !string.IsNullOrWhiteSpace(el?.Name)
                    ? $"元素「{el!.Name}」(id: {elementId})"
                    : $"元素(id: {elementId})";
                prefixParts.Add(elLabel);
            }

            if (!string.IsNullOrWhiteSpace(fieldName) &&
                baseMsg.IndexOf(fieldName!, StringComparison.OrdinalIgnoreCase) < 0)
            {
                prefixParts.Add($"字段「{fieldName}」");
            }

            if (prefixParts.Count == 0)
            {
                return baseMsg;
            }

            return McpErrorSanitizer.SanitizeMessage($"{string.Join(" / ", prefixParts)}：{baseMsg}", baseMsg);
        }

        private string RevalidatePathInsideLock(string rawTemplatePath, string lockedCanonicalPath, bool requireExistingFile)
        {
            var revalidated = _pathGuard.ResolveAndValidatePath(rawTemplatePath, requireExistingFile: requireExistingFile);
            if (!string.Equals(revalidated, lockedCanonicalPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"工具 {toolName} 的参数必须为 JSON 对象。");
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
                    var safePropName = SanitizeDisplayToken(prop.Name);
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        $"参数 {context} 包含未声明的未知属性：{safePropName}。");
                }
            }
        }

        private static string SanitizeDisplayToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "<empty>";
            }

            var trimmed = raw!.Trim();
            if (trimmed.Contains('\\') || trimmed.Contains('/') || trimmed.Contains(':') || trimmed.Contains(".."))
            {
                return "<redacted>";
            }

            var sanitized = McpErrorSanitizer.SanitizeMessage(trimmed, "<redacted>");
            if (sanitized.Length > 64)
            {
                return sanitized.Substring(0, 64) + "...";
            }

            return sanitized;
        }

        private async Task<IDisposable> AcquireReadOnlyLockAsync(string safePath, CancellationToken ct)
        {
            if (_lockProvider is IReadOnlyTemplateLockProvider readOnlyLockProvider)
            {
                return await readOnlyLockProvider.AcquireReadOnlyAsync(safePath, _lockTimeout, ct).ConfigureAwait(false);
            }
            return await _lockProvider.AcquireAsync(safePath, _lockTimeout, ct).ConfigureAwait(false);
        }

        private static bool IsNonFatalPreviewPreCheckIssue(LabelCraftErrorCode code, bool allowTextOverflow = false) =>
            code == LabelCraftErrorCode.FieldRequiredEmpty ||
            code == LabelCraftErrorCode.FieldLengthMismatch ||
            (allowTextOverflow && code == LabelCraftErrorCode.TextOverflow);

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
            LabelCraftErrorCode code,
            string message,
            string? fieldName = null,
            string? elementId = null,
            IReadOnlyList<ValidationIssue>? validationIssues = null,
            Dictionary<string, object?>? extraFields = null)
        {
            var safeMessage = McpErrorSanitizer.SanitizeMessage(message);
            var safeFieldName = string.IsNullOrWhiteSpace(fieldName) ? null : SanitizeDisplayToken(fieldName);
            var safeElementId = string.IsNullOrWhiteSpace(elementId) ? null : SanitizeDisplayToken(elementId);
            var issuesList = validationIssues != null && validationIssues.Count > 0
                ? FormatIssues(validationIssues)
                : new object[]
                {
                    new
                    {
                        errorCode = McpErrorSanitizer.ToErrorCodeString(code),
                        errorCodeName = code.ToString(),
                        fieldName = safeFieldName,
                        elementId = safeElementId,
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
                fieldName = string.IsNullOrWhiteSpace(i.FieldName) ? null : SanitizeDisplayToken(i.FieldName),
                elementId = string.IsNullOrWhiteSpace(i.ElementId) ? null : SanitizeDisplayToken(i.ElementId),
                message = McpErrorSanitizer.SanitizeMessage(i.Message)
            }).ToArray();
        }

        private static string RequireStringArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) ||
                prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"缺少必需的字符串参数：{name}。");
            }
            return prop.GetString()!;
        }

        private static JsonElement RequireObjectArg(JsonElement? args, string name)
        {
            if (!args.HasValue || !TryGetPropertyCaseInsensitive(args.Value, name, out var prop) ||
                prop.ValueKind != JsonValueKind.Object)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"缺少必需的对象参数：{name}。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为字符串。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为布尔值。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为整数。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为整数。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为整数。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为数值。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为布尔值。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为字符串键值对象。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name}.{kv.Name} 必须为字符串。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为整数键值对象。");
            }

            var dict = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var kv in prop.EnumerateObject())
            {
                if (kv.Value.ValueKind != JsonValueKind.Number || !kv.Value.TryGetInt64(out var val))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name}.{kv.Name} 必须为整数。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"参数 {name} 必须为对象。");
            }

            var result = JsonSerializer.Deserialize<Dictionary<string, SerialRuleConfirmation>>(prop.GetRawText(), InputJsonOptions);
            return result;
        }

        private static List<string> DeserializeStringList(JsonElement prop, string paramName)
        {
            if (prop.ValueKind != JsonValueKind.Array)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"{paramName} 必须为字符串数组。");
            }
            var list = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"{paramName} 仅允许字符串项。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为字符串。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为布尔值。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为整数。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为整数或 null。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为数值。");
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
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 必须为数值或 null。");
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
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, $"字段 {name} 包含不支持的枚举值。");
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
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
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
            public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
            public string? ErrorMessage { get; set; }
            public byte[]? PngBytes { get; set; }
            public int WidthPx { get; set; }
            public int HeightPx { get; set; }
            public Dictionary<string, string> ResolvedFieldValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
            public List<ValidationIssue> ValidationIssues { get; set; } = new List<ValidationIssue>();
        }
    }
}
