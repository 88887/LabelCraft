using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Storage
{
    public sealed class GlobalDataSourceDocument
    {
        public const int CurrentSchemaVersion = 1;
        public const int MaxSupportedSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public List<TemplateField> DataSources { get; set; } = new List<TemplateField>();
        public TemplateRuntimeState RuntimeState { get; set; } = new TemplateRuntimeState();

        public GlobalDataSourceDocument Clone()
        {
            var copy = new GlobalDataSourceDocument
            {
                SchemaVersion = SchemaVersion,
                UpdatedAtUtc = UpdatedAtUtc,
                DataSources = DataSources?.Select(f => f.Clone()).ToList() ?? new List<TemplateField>(),
                RuntimeState = CloneRuntimeState(RuntimeState)
            };
            return copy;
        }

        public static TemplateRuntimeState CloneRuntimeState(TemplateRuntimeState? source)
        {
            var copy = new TemplateRuntimeState();
            if (source == null) return copy;

            if (source.LastManualValues != null)
            {
                foreach (var kv in source.LastManualValues)
                {
                    copy.LastManualValues[kv.Key] = kv.Value;
                }
            }

            if (source.SerialProgressMap != null)
            {
                foreach (var kv in source.SerialProgressMap)
                {
                    if (kv.Value == null) continue;
                    copy.SerialProgressMap[kv.Key] = kv.Value.Clone();
                }
            }

            return copy;
        }
    }

    public sealed class GlobalDataSourceExchangePackage
    {
        public const string ExpectedPackageKind = "LabelCraft.GlobalDataSources";
        public const int CurrentSchemaVersion = 1;
        public const int MaxSupportedSchemaVersion = 1;

        public string PackageKind { get; set; } = ExpectedPackageKind;
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
        public bool IncludesRuntimeState { get; set; }
        public List<TemplateField> DataSources { get; set; } = new List<TemplateField>();

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TemplateRuntimeState? RuntimeState { get; set; }
    }

    public enum GlobalDataSourceImportConflictPolicy
    {
        SkipExisting = 0,
        OverwriteExisting = 1
    }

    public sealed class GlobalDataSourceImportOptions
    {
        public GlobalDataSourceImportConflictPolicy ConflictPolicy { get; set; } = GlobalDataSourceImportConflictPolicy.SkipExisting;
        public bool OverwriteSerialProgress { get; set; } = false;
    }

    public sealed class GlobalDataSourceImportResult
    {
        public int AddedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int SkippedCount { get; set; }
        public int SerialProgressUpdatedCount { get; set; }
        public GlobalDataSourceDocument Document { get; set; } = new GlobalDataSourceDocument();
    }

    public interface IGlobalDataSourceStore
    {
        string ResolveStorePath(string? overridePath = null);
        Task<GlobalDataSourceDocument> LoadAsync(string? storePath = null, CancellationToken ct = default);
        Task<GlobalDataSourceDocument> LoadUnlockedAsync(string resolvedPath, CancellationToken ct = default);
        Task SaveAsync(GlobalDataSourceDocument document, string? storePath = null, CancellationToken ct = default);
        Task SaveUnlockedAsync(string resolvedPath, GlobalDataSourceDocument document, CancellationToken ct = default);
        Task<GlobalDataSourceDocument> UpdateAsync(Func<GlobalDataSourceDocument, GlobalDataSourceDocument> mutator, string? storePath = null, CancellationToken ct = default);
        Task<string> ExportToJsonAsync(bool includeRuntimeState = false, IReadOnlyCollection<string>? selectedIds = null, string? storePath = null, CancellationToken ct = default);
        Task ExportToFileAsync(string exportFilePath, bool includeRuntimeState = false, IReadOnlyCollection<string>? selectedIds = null, string? storePath = null, CancellationToken ct = default);
        Task<GlobalDataSourceImportResult> ImportFromJsonAsync(string json, GlobalDataSourceImportOptions? options = null, string? storePath = null, CancellationToken ct = default);
        Task<GlobalDataSourceImportResult> ImportFromFileAsync(string importFilePath, GlobalDataSourceImportOptions? options = null, string? storePath = null, CancellationToken ct = default);
    }

    public sealed class FileGlobalDataSourceStore : IGlobalDataSourceStore
    {
        public const string DefaultFileName = "global-data-sources.json";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly ITemplateLockProvider _lockProvider;
        private readonly string? _defaultOverridePath;
        private readonly TimeSpan _lockTimeout;

        public FileGlobalDataSourceStore(
            string? defaultOverridePath = null,
            ITemplateLockProvider? lockProvider = null,
            TimeSpan? lockTimeout = null)
        {
            _defaultOverridePath = string.IsNullOrWhiteSpace(defaultOverridePath) ? null : defaultOverridePath!.Trim();
            _lockProvider = lockProvider ?? new CrossProcessTemplateLockProvider();
            _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(15);
        }

        public static string GetDefaultStorePath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LabelCraft",
                DefaultFileName);
        }

        public static string GetLegacyDefaultStorePath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoLabel",
                DefaultFileName);
        }

        public string ResolveStorePath(string? overridePath = null)
        {
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                return Path.GetFullPath(overridePath!.Trim());
            }

            if (!string.IsNullOrWhiteSpace(_defaultOverridePath))
            {
                return Path.GetFullPath(_defaultOverridePath!);
            }

            var defaultPath = Path.GetFullPath(GetDefaultStorePath());
            if (!File.Exists(defaultPath))
            {
                TemplateFileExtensions.TryMigrateLegacyFileIfNeeded(defaultPath, GetLegacyDefaultStorePath());
            }

            return defaultPath;
        }

        public async Task<GlobalDataSourceDocument> LoadAsync(string? storePath = null, CancellationToken ct = default)
        {
            var resolved = ResolveStorePath(storePath);
            using (await AcquireReadLockAsync(resolved, ct).ConfigureAwait(false))
            {
                return await LoadUnlockedAsync(resolved, ct).ConfigureAwait(false);
            }
        }

        public Task<GlobalDataSourceDocument> LoadUnlockedAsync(string resolvedPath, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(resolvedPath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "全局数据源库路径不能为空。");
            }

            if (!File.Exists(resolvedPath))
            {
                return Task.FromResult(new GlobalDataSourceDocument());
            }

            try
            {
                var json = File.ReadAllText(resolvedPath, Encoding.UTF8);
                var doc = ParseAndValidateDocument(json);
                return Task.FromResult(doc);
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "全局数据源库文件已损坏或无法读取，已安全拒绝加载。");
            }
        }

        public async Task SaveAsync(GlobalDataSourceDocument document, string? storePath = null, CancellationToken ct = default)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var resolved = ResolveStorePath(storePath);
            using (await _lockProvider.AcquireAsync(resolved, _lockTimeout, ct).ConfigureAwait(false))
            {
                await SaveUnlockedAsync(resolved, document, ct).ConfigureAwait(false);
            }
        }

        public Task SaveUnlockedAsync(string resolvedPath, GlobalDataSourceDocument document, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (string.IsNullOrWhiteSpace(resolvedPath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "全局数据源库路径不能为空。");
            }

            ValidateDataSources(document.DataSources, allowEmpty: true);

            var normalized = new GlobalDataSourceDocument
            {
                SchemaVersion = GlobalDataSourceDocument.CurrentSchemaVersion,
                UpdatedAtUtc = DateTime.UtcNow,
                DataSources = document.DataSources.Select(f => f.Clone()).ToList(),
                RuntimeState = PruneRuntimeState(document.DataSources, document.RuntimeState)
            };

            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            WriteFileAtomically(resolvedPath, json);
            return Task.CompletedTask;
        }

        public async Task<GlobalDataSourceDocument> UpdateAsync(
            Func<GlobalDataSourceDocument, GlobalDataSourceDocument> mutator,
            string? storePath = null,
            CancellationToken ct = default)
        {
            if (mutator == null) throw new ArgumentNullException(nameof(mutator));
            var resolved = ResolveStorePath(storePath);
            using (await _lockProvider.AcquireAsync(resolved, _lockTimeout, ct).ConfigureAwait(false))
            {
                var current = await LoadUnlockedAsync(resolved, ct).ConfigureAwait(false);
                var updated = mutator(current.Clone());
                if (updated == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "全局数据源更新结果不能为空。");
                }

                await SaveUnlockedAsync(resolved, updated, ct).ConfigureAwait(false);
                return await LoadUnlockedAsync(resolved, ct).ConfigureAwait(false);
            }
        }

        public async Task<string> ExportToJsonAsync(
            bool includeRuntimeState = false,
            IReadOnlyCollection<string>? selectedIds = null,
            string? storePath = null,
            CancellationToken ct = default)
        {
            var doc = await LoadAsync(storePath, ct).ConfigureAwait(false);
            HashSet<string>? filter = null;
            if (selectedIds != null && selectedIds.Count > 0)
            {
                filter = new HashSet<string>(selectedIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
            }

            var exportedFields = (filter == null
                    ? doc.DataSources
                    : doc.DataSources.Where(f => filter.Contains(f.Id)))
                .Select(f => f.Clone())
                .ToList();

            TemplateRuntimeState? exportedRuntime = null;
            if (includeRuntimeState)
            {
                exportedRuntime = PruneRuntimeState(exportedFields, doc.RuntimeState);
            }

            var package = new GlobalDataSourceExchangePackage
            {
                PackageKind = GlobalDataSourceExchangePackage.ExpectedPackageKind,
                SchemaVersion = GlobalDataSourceExchangePackage.CurrentSchemaVersion,
                ExportedAtUtc = DateTime.UtcNow,
                IncludesRuntimeState = includeRuntimeState,
                DataSources = exportedFields,
                RuntimeState = exportedRuntime
            };

            return JsonSerializer.Serialize(package, JsonOptions);
        }

        public async Task ExportToFileAsync(
            string exportFilePath,
            bool includeRuntimeState = false,
            IReadOnlyCollection<string>? selectedIds = null,
            string? storePath = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(exportFilePath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "导出文件路径不能为空。");
            }

            var resolvedExportPath = Path.GetFullPath(exportFilePath.Trim());
            var resolvedStorePath = ResolveStorePath(storePath);
            if (string.Equals(resolvedExportPath, resolvedStorePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "导出目标文件不能与当前全局数据源库为同一路径，请选择其他保存位置。");
            }

            var json = await ExportToJsonAsync(includeRuntimeState, selectedIds, storePath, ct).ConfigureAwait(false);
            WriteFileAtomically(resolvedExportPath, json);
        }

        public async Task<GlobalDataSourceImportResult> ImportFromJsonAsync(
            string json,
            GlobalDataSourceImportOptions? options = null,
            string? storePath = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "导入文件内容为空，无法导入全局数据源。");
            }

            var package = ParseAndValidateExchangePackage(json);
            var effectiveOptions = options ?? new GlobalDataSourceImportOptions();
            var resolved = ResolveStorePath(storePath);

            using (await _lockProvider.AcquireAsync(resolved, _lockTimeout, ct).ConfigureAwait(false))
            {
                var current = await LoadUnlockedAsync(resolved, ct).ConfigureAwait(false);
                var result = MergeImportedPackage(current, package, effectiveOptions);
                await SaveUnlockedAsync(resolved, result.Document, ct).ConfigureAwait(false);
                result.Document = await LoadUnlockedAsync(resolved, ct).ConfigureAwait(false);
                return result;
            }
        }

        public async Task<GlobalDataSourceImportResult> ImportFromFileAsync(
            string importFilePath,
            GlobalDataSourceImportOptions? options = null,
            string? storePath = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(importFilePath) || !File.Exists(importFilePath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateNotFound, "指定的全局数据源导入文件不存在或无法访问。");
            }

            string json;
            try
            {
                json = File.ReadAllText(importFilePath, Encoding.UTF8);
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "无法读取指定的全局数据源导入文件。");
            }

            return await ImportFromJsonAsync(json, options, storePath, ct).ConfigureAwait(false);
        }

        public static GlobalDataSourceDocument ParseAndValidateDocument(string json)
        {
            int schemaVersion;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库根结构必须是 JSON 对象。");
                }

                if (!TryReadIntPropertyCaseInsensitive(doc.RootElement, "schemaVersion", out schemaVersion))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库缺少 schemaVersion 字段。");
                }

                if (!HasArrayPropertyCaseInsensitive(doc.RootElement, "dataSources"))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库缺少必需的 dataSources 数组节点，已拒绝加载。");
                }
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库 JSON 语法损坏，无法加载。");
            }

            if (schemaVersion <= 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库 schemaVersion 无效。");
            }

            if (schemaVersion > GlobalDataSourceDocument.MaxSupportedSchemaVersion)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateVersionUnsupported,
                    $"全局数据源库版本（v{schemaVersion}）高于当前软件支持的最高版本（v{GlobalDataSourceDocument.MaxSupportedSchemaVersion}），请升级软件后重试。");
            }

            GlobalDataSourceDocument? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<GlobalDataSourceDocument>(json, JsonOptions);
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库反序列化失败，文件已损坏。");
            }

            if (parsed == null || parsed.DataSources == null)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源库内容缺失 dataSources 节点。");
            }

            parsed.RuntimeState ??= new TemplateRuntimeState();
            parsed.RuntimeState.LastManualValues ??= new Dictionary<string, string>(StringComparer.Ordinal);
            parsed.RuntimeState.SerialProgressMap ??= new Dictionary<string, SerialProgress>(StringComparer.Ordinal);
            ValidateDataSources(parsed.DataSources, allowEmpty: true);
            ValidateRuntimeState(parsed.RuntimeState, parsed.DataSources, strictUnknownKeys: false);
            return parsed;
        }

        public static GlobalDataSourceExchangePackage ParseAndValidateExchangePackage(string json)
        {
            int schemaVersion;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件根结构必须是 JSON 对象。");
                }

                if (!TryReadIntPropertyCaseInsensitive(doc.RootElement, "schemaVersion", out schemaVersion))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件缺少 schemaVersion 字段。");
                }

                if (!TryReadStringPropertyCaseInsensitive(doc.RootElement, "packageKind", out var kind) ||
                    string.IsNullOrWhiteSpace(kind) ||
                    !string.Equals(kind, GlobalDataSourceExchangePackage.ExpectedPackageKind, StringComparison.Ordinal))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "导入文件缺少或包含无效的 packageKind 类型标识，不是有效的 LabelCraft 全局数据源包。");
                }

                if (!HasArrayPropertyCaseInsensitive(doc.RootElement, "dataSources"))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件缺少必需的 dataSources 数组节点，已拒绝导入。");
                }
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件 JSON 语法损坏，已拒绝导入。");
            }

            if (schemaVersion <= 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件 schemaVersion 无效。");
            }

            if (schemaVersion > GlobalDataSourceExchangePackage.MaxSupportedSchemaVersion)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateVersionUnsupported,
                    $"全局数据源导入文件版本（v{schemaVersion}）高于当前软件支持的最高版本（v{GlobalDataSourceExchangePackage.MaxSupportedSchemaVersion}），请升级软件后重试。");
            }

            GlobalDataSourceExchangePackage? package;
            try
            {
                package = JsonSerializer.Deserialize<GlobalDataSourceExchangePackage>(json, JsonOptions);
            }
            catch (Exception)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件解析失败，已拒绝导入。");
            }

            if (package == null || package.DataSources == null)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源导入文件缺少 dataSources 列表。");
            }

            ValidateDataSources(package.DataSources, allowEmpty: false);
            if (package.IncludesRuntimeState)
            {
                if (package.RuntimeState == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "导入文件声明包含运行态但缺少 runtimeState 节点，已拒绝导入。");
                }
                ValidateRuntimeState(package.RuntimeState, package.DataSources, strictUnknownKeys: true);
            }
            return package;
        }

        public static void ValidateRuntimeState(
            TemplateRuntimeState? runtimeState,
            IReadOnlyList<TemplateField> dataSources,
            bool strictUnknownKeys)
        {
            if (runtimeState == null) return;

            var byId = dataSources
                .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Id))
                .ToDictionary(f => f.Id.Trim(), StringComparer.Ordinal);

            if (runtimeState.LastManualValues != null)
            {
                foreach (var kv in runtimeState.LastManualValues)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "运行态 lastManualValues 包含空字段键。");
                    }

                    if (strictUnknownKeys && (!byId.TryGetValue(kv.Key.Trim(), out var f) || f.SourceType != FieldSourceType.ManualInput))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"运行态 lastManualValues 引用了不存在或非文本类型的全局数据源「{kv.Key}」。");
                    }
                }
            }

            if (runtimeState.SerialProgressMap != null)
            {
                foreach (var kv in runtimeState.SerialProgressMap)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "运行态 serialProgressMap 包含空的键或进度对象。");
                    }

                    var progress = kv.Value;
                    if (progress.LastUsedNumber < 0)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态进度 LastUsedNumber 不能为负数。");
                    }

                    if (progress.RuleDigitLengthSnapshot <= 0 || progress.RuleDigitLengthSnapshot > 18)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态规则快照位数无效（须在 1~18 之间）。");
                    }

                    if (progress.CopiesUsed.HasValue && progress.CopiesUsed.Value <= 0)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态 CopiesUsed 必须为正整数。");
                    }

                    if (progress.RuleRadixSnapshot.HasValue && !BatchDataExpander.IsSupportedRadix(progress.RuleRadixSnapshot.Value))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态进制快照无效。");
                    }

                    if (progress.RuleDirectionSnapshot.HasValue && !Enum.IsDefined(typeof(SerialDirection), progress.RuleDirectionSnapshot.Value))
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态方向快照无效。");
                    }

                    if (progress.RuleResetAtSnapshot.HasValue && progress.RuleResetAtSnapshot.Value < 0)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态到达重置快照无效。");
                    }

                    if (progress.RuleCopiesPerNumberSnapshot.HasValue && progress.RuleCopiesPerNumberSnapshot.Value <= 0)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局流水号「{kv.Key}」运行态每号份数快照必须为正整数。");
                    }

                    if (strictUnknownKeys)
                    {
                        if (!byId.TryGetValue(kv.Key.Trim(), out var field) || field.SourceType != FieldSourceType.SerialNumber || field.SerialRule == null)
                        {
                            throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"运行态 serialProgressMap 引用了不存在或非流水号类型的全局数据源「{kv.Key}」。");
                        }

                        var radix = progress.RuleRadixSnapshot ?? field.SerialRule.EffectiveRadix;
                        var maxVal = BatchDataExpander.ComputeMaxSerialValue(progress.RuleDigitLengthSnapshot, radix);
                        if (progress.LastUsedNumber > maxVal)
                        {
                            throw new LabelCraftException(LabelCraftErrorCode.SerialLimitExceeded, $"全局流水号「{field.DisplayName}」导入进度超出规则快照位数上限。");
                        }
                    }
                }
            }
        }

        public static void ValidateDataSources(IReadOnlyList<TemplateField>? dataSources, bool allowEmpty)
        {
            if (dataSources == null)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源列表不能为空。");
            }

            if (!allowEmpty && dataSources.Count == 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "全局数据源列表为空，没有可导入的数据源。");
            }

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < dataSources.Count; i++)
            {
                var field = dataSources[i];
                if (field == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源第 {i + 1} 项为空。");
                }

                if (string.IsNullOrWhiteSpace(field.Id))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源第 {i + 1} 项缺少唯一标识 ID。");
                }

                if (!seenIds.Add(field.Id.Trim()))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源存在重复 ID「{field.Id}」。");
                }

                var displayName = (field.DisplayName ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源第 {i + 1} 项名称不能为空。");
                }

                if (!seenNames.Add(displayName))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源名称「{displayName}」重复（不区分大小写）。");
                }

                if (!Enum.IsDefined(typeof(FieldSourceType), field.SourceType))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源「{displayName}」来源类型无效。");
                }

                if (field.FixedLength.HasValue && field.FixedLength.Value <= 0)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, $"全局数据源「{displayName}」固定长度必须为正整数。");
                }

                if (field.SourceType == FieldSourceType.SerialNumber)
                {
                    if (!BatchDataExpander.ValidateSerialRule(field.SerialRule, displayName, out var code, out var msg))
                    {
                        throw new LabelCraftException(code, msg ?? $"全局流水号「{displayName}」规则无效。", fieldName: displayName);
                    }
                }
            }
        }

        private static GlobalDataSourceImportResult MergeImportedPackage(
            GlobalDataSourceDocument current,
            GlobalDataSourceExchangePackage package,
            GlobalDataSourceImportOptions options)
        {
            var merged = current.Clone();
            var result = new GlobalDataSourceImportResult { Document = merged };

            var importedRuntime = package.IncludesRuntimeState ? package.RuntimeState : null;

            foreach (var incomingRaw in package.DataSources)
            {
                var incoming = incomingRaw.Clone();
                incoming.Id = incoming.Id.Trim();
                incoming.DisplayName = incoming.DisplayName.Trim();
                if (incoming.SourceType == FieldSourceType.ManualInput && string.IsNullOrWhiteSpace(incoming.SdkFieldName))
                {
                    incoming.SdkFieldName = incoming.DisplayName;
                }

                var byIdIndex = merged.DataSources.FindIndex(f => string.Equals(f.Id, incoming.Id, StringComparison.Ordinal));
                var byNameIndex = merged.DataSources.FindIndex(f => string.Equals((f.DisplayName ?? string.Empty).Trim(), incoming.DisplayName, StringComparison.OrdinalIgnoreCase));

                var existingIndex = byIdIndex >= 0 ? byIdIndex : byNameIndex;
                if (existingIndex < 0)
                {
                    merged.DataSources.Add(incoming);
                    result.AddedCount++;

                    if (importedRuntime != null)
                    {
                        ApplyImportedRuntimeForField(merged.RuntimeState, incoming.Id, incomingRaw.Id, incoming.SourceType, importedRuntime, isExisting: false, overwriteSerialProgress: true, out var serialUpdated);
                        if (serialUpdated) result.SerialProgressUpdatedCount++;
                    }
                    continue;
                }

                if (options.ConflictPolicy == GlobalDataSourceImportConflictPolicy.SkipExisting)
                {
                    result.SkippedCount++;
                    continue;
                }

                // OverwriteExisting: if matched by ID, ensure no duplicate name with ANOTHER existing entry.
                if (byIdIndex >= 0 && byNameIndex >= 0 && byIdIndex != byNameIndex)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"导入项「{incoming.DisplayName}」与现有另一全局数据源名称冲突，已拒绝导入以避免破坏引用。");
                }

                var existing = merged.DataSources[existingIndex];
                var targetId = existing.Id; // Preserve existing ID when matched by name so local templates stay bound.
                incoming.Id = targetId;
                merged.DataSources[existingIndex] = incoming;
                result.UpdatedCount++;

                if (incoming.SourceType != FieldSourceType.SerialNumber)
                {
                    merged.RuntimeState.SerialProgressMap.Remove(targetId);
                }

                if (incoming.SourceType != FieldSourceType.ManualInput)
                {
                    merged.RuntimeState.LastManualValues.Remove(targetId);
                }

                if (importedRuntime != null)
                {
                    ApplyImportedRuntimeForField(
                        merged.RuntimeState,
                        targetId,
                        incomingRaw.Id,
                        incoming.SourceType,
                        importedRuntime,
                        isExisting: true,
                        overwriteSerialProgress: options.OverwriteSerialProgress,
                        out var serialUpdated);
                    if (serialUpdated) result.SerialProgressUpdatedCount++;
                }
            }

            ValidateDataSources(merged.DataSources, allowEmpty: true);
            return result;
        }

        private static void ApplyImportedRuntimeForField(
            TemplateRuntimeState targetRuntime,
            string targetId,
            string sourceId,
            FieldSourceType sourceType,
            TemplateRuntimeState importedRuntime,
            bool isExisting,
            bool overwriteSerialProgress,
            out bool serialUpdated)
        {
            serialUpdated = false;
            if (sourceType == FieldSourceType.ManualInput)
            {
                if (importedRuntime.LastManualValues != null &&
                    importedRuntime.LastManualValues.TryGetValue(sourceId, out var lastVal))
                {
                    targetRuntime.LastManualValues[targetId] = lastVal;
                }
            }
            else if (sourceType == FieldSourceType.SerialNumber)
            {
                var hasExistingProgress = isExisting && targetRuntime.SerialProgressMap.ContainsKey(targetId);
                if ((!hasExistingProgress || overwriteSerialProgress) &&
                    importedRuntime.SerialProgressMap != null &&
                    importedRuntime.SerialProgressMap.TryGetValue(sourceId, out var progress) &&
                    progress != null)
                {
                    targetRuntime.SerialProgressMap[targetId] = progress.Clone();
                    serialUpdated = true;
                }
            }
        }

        private static TemplateRuntimeState PruneRuntimeState(
            IReadOnlyList<TemplateField> fields,
            TemplateRuntimeState? source)
        {
            var result = new TemplateRuntimeState();
            if (source == null || fields == null) return result;

            var byId = fields.Where(f => f != null && !string.IsNullOrWhiteSpace(f.Id))
                .ToDictionary(f => f.Id, StringComparer.Ordinal);

            if (source.LastManualValues != null)
            {
                foreach (var kv in source.LastManualValues)
                {
                    if (byId.TryGetValue(kv.Key, out var f) && f.SourceType == FieldSourceType.ManualInput)
                    {
                        result.LastManualValues[kv.Key] = kv.Value;
                    }
                }
            }

            if (source.SerialProgressMap != null)
            {
                foreach (var kv in source.SerialProgressMap)
                {
                    if (kv.Value == null) continue;
                    if (byId.TryGetValue(kv.Key, out var f) && f.SourceType == FieldSourceType.SerialNumber)
                    {
                        result.SerialProgressMap[kv.Key] = kv.Value.Clone();
                    }
                }
            }

            return result;
        }

        private Task<IDisposable> AcquireReadLockAsync(string resolvedPath, CancellationToken ct)
        {
            if (_lockProvider is IReadOnlyTemplateLockProvider readOnlyLock)
            {
                return readOnlyLock.AcquireReadOnlyAsync(resolvedPath, _lockTimeout, ct);
            }

            return _lockProvider.AcquireAsync(resolvedPath, _lockTimeout, ct);
        }

        private static void WriteFileAtomically(string targetPath, string content)
        {
            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tempPath = Path.Combine(
                string.IsNullOrEmpty(dir) ? "." : dir!,
                $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    writer.Write(content);
                    writer.Flush();
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(targetPath))
                {
                    File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, targetPath);
                }
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法原子写入全局数据源库文件，已保留原有文件不变。");
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        private static bool TryReadIntPropertyCaseInsensitive(JsonElement obj, string name, out int value)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.Number &&
                    prop.Value.TryGetInt32(out value))
                {
                    return true;
                }
            }

            value = 0;
            return false;
        }

        private static bool HasArrayPropertyCaseInsensitive(JsonElement obj, string name)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return prop.Value.ValueKind == JsonValueKind.Array;
                }
            }

            return false;
        }

        private static bool TryReadStringPropertyCaseInsensitive(JsonElement obj, string name, out string? value)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    value = prop.Value.GetString();
                    return true;
                }
            }

            value = null;
            return false;
        }
    }
}
