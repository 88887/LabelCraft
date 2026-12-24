using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Storage
{
    public sealed class AlblTemplateRepository : ILabelTemplateRepository
    {
        public const string ManifestEntryName = "manifest.json";
        public const string TemplateEntryName = "template.json";
        public const string RuntimeStateEntryName = "runtime-state.json";
        public const string PreviewEntryName = "preview.png";
        public const string AssetsPrefix = "assets/";
        private const int CopyBufferSize = 81920;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public Task<LoadedTemplate> LoadAsync(string filePath, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateNotFound,
                    "模板文件不存在或无法访问。");
            }

            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return LoadFromStreamAsync(stream, ct);
                }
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
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "无法打开或解析模板文件（可能已损坏）。");
            }
        }

        public Task<LoadedTemplate> LoadFromStreamAsync(Stream stream, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            if (stream == null || !stream.CanRead)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板流不可读或已损坏。");
            }

            try
            {
                if (stream.CanSeek)
                {
                    stream.Position = 0;
                }
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
                {
                    var manifestEntry = archive.GetEntry(ManifestEntryName);
                    var templateEntry = archive.GetEntry(TemplateEntryName);
                    if (manifestEntry == null || templateEntry == null)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "模板文件结构不完整或已损坏（缺少必需清单或模板定义）。");
                    }

                    var manifestJson = ReadAllText(manifestEntry, ct);
                    var manifestVersion = ReadRequiredSchemaVersion(manifestJson, "manifest");
                    ValidateSchemaVersion(manifestVersion);
                    var manifest = DeserializeJson<TemplateManifest>(manifestJson, "manifest");
                    manifest.SchemaVersion = manifestVersion;

                    var templateJson = ReadAllText(templateEntry, ct);
                    var templateVersion = ReadRequiredSchemaVersion(templateJson, "template");
                    ValidateSchemaVersion(templateVersion);
                    if (manifestVersion != templateVersion)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "模板清单与模板定义的版本号不一致。");
                    }

                    var template = DeserializeJson<LabelTemplate>(templateJson, "template");
                    template.SchemaVersion = templateVersion;
                    if (template.Page == null ||
                        template.CalibrationOffset == null ||
                        template.Fields == null ||
                        template.Elements == null)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "模板核心结构缺失或已损坏（页面设置、打印偏移、字段或元素集合为空）。");
                    }

                    if (!IsFinite(template.Page.LabelWidthMm) ||
                        !IsFinite(template.Page.LabelHeightMm) ||
                        !IsFinite(template.Page.ColumnGapMm) ||
                        !IsFinite(template.Page.RowGapMm) ||
                        !IsFinite(template.Page.MarginLeftMm) ||
                        !IsFinite(template.Page.MarginRightMm) ||
                        !IsFinite(template.Page.MarginTopMm) ||
                        !IsFinite(template.Page.MarginBottomMm) ||
                        template.Page.MarginLeftMm < 0 ||
                        template.Page.MarginRightMm < 0 ||
                        template.Page.MarginTopMm < 0 ||
                        template.Page.MarginBottomMm < 0 ||
                        !IsFinite(template.CalibrationOffset.OffsetXMm) ||
                        !IsFinite(template.CalibrationOffset.OffsetYMm))
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "模板页面尺寸或打印偏移包含非有限数值，文件已损坏。");
                    }

                    foreach (var field in template.Fields)
                    {
                        if (field == null)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                "模板字段集合包含无效的空记录，文件已损坏。");
                        }
                    }

                    foreach (var element in template.Elements)
                    {
                        if (element == null)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                "模板元素集合包含无效的空记录，文件已损坏。");
                        }

                        List<DataSegment>? segments = element switch
                        {
                            TextElement t => t.Segments,
                            BarcodeElement b => b.Segments,
                            _ => null
                        };
                        if (element is TextElement || element is BarcodeElement)
                        {
                            if (segments == null)
                            {
                                throw new LabelCraftException(
                                    LabelCraftErrorCode.TemplateCorrupted,
                                    "模板文字或条码元素缺少数据段集合，文件已损坏。");
                            }

                            foreach (var seg in segments)
                            {
                                if (seg == null)
                                {
                                    throw new LabelCraftException(
                                        LabelCraftErrorCode.TemplateCorrupted,
                                        "模板文字或条码元素包含空的数据段记录，文件已损坏。");
                                }
                            }
                        }
                    }

                    if (template.Page != null)
                    {
                        if (template.Page.Rows < 1 ||
                            template.Page.Columns < 1 ||
                            template.Page.SlotsPerPageLong > PageSetup.MaxSlotsPerPage ||
                            !Enum.IsDefined(typeof(PageOrientation), template.Page.Orientation) ||
                            !Enum.IsDefined(typeof(LabelPageShape), template.Page.LabelShape) ||
                            !Enum.IsDefined(typeof(PagePrintOrder), template.Page.PrintOrder) ||
                            double.IsNaN(template.Page.CornerRadiusMm) ||
                            double.IsInfinity(template.Page.CornerRadiusMm) ||
                            template.Page.CornerRadiusMm < 0 ||
                            (template.Page.LabelWidthMm > 0 && template.Page.LabelHeightMm > 0 &&
                             template.Page.CornerRadiusMm > (Math.Min(template.Page.LabelWidthMm, template.Page.LabelHeightMm) / 2.0) + 1e-6))
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                "模板页面布局参数（行数、方向、形状圆角或打印顺序）无效，文件已损坏。");
                        }
                    }

                    var layerIssues = TemplateLayerResolver.ValidateLayers(template);
                    if (layerIssues.Count > 0)
                    {
                        var firstLayerIssue = layerIssues[0];
                        throw new LabelCraftException(
                            firstLayerIssue.ErrorCode,
                            firstLayerIssue.Message,
                            firstLayerIssue.FieldName,
                            firstLayerIssue.ElementId);
                    }

                    var canvasIssues = ElementGroupService.ValidateCanvasInteractionMetadata(template);
                    if (canvasIssues.Count > 0)
                    {
                        var firstCanvasIssue = canvasIssues[0];
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            firstCanvasIssue.Message,
                            elementId: firstCanvasIssue.ElementId);
                    }

                    var typoIssues = TypographyV14Validator.ValidateTemplate(template);
                    if (typoIssues.Count > 0)
                    {
                        var firstTypoIssue = typoIssues[0];
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            firstTypoIssue.Message,
                            elementId: firstTypoIssue.ElementId);
                    }

                    var requiredSchemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(template);
                    if (requiredSchemaVersion > manifest.SchemaVersion)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"模板内容需要 Schema v{requiredSchemaVersion}，但文件声明版本为 v{manifest.SchemaVersion}，文件已损坏。");
                    }

                    var runtimeStateEntry = archive.GetEntry(RuntimeStateEntryName);
                    var runtimeState = runtimeStateEntry != null
                        ? DeserializeJson<TemplateRuntimeState>(ReadAllText(runtimeStateEntry, ct), "runtime-state")
                        : new TemplateRuntimeState();
                    if (runtimeState.LastManualValues == null ||
                        runtimeState.SerialProgressMap == null)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "模板运行态结构缺失或已损坏。");
                    }

                    foreach (var kv in runtimeState.LastManualValues)
                    {
                        if (kv.Value == null)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                "模板上次输入记录包含空值，文件已损坏。");
                        }
                    }

                    foreach (var kv in runtimeState.SerialProgressMap)
                    {
                        if (kv.Value == null)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                "模板流水号进度记录包含空项，文件已损坏。");
                        }
                    }

                    byte[]? previewPng = null;
                    var previewEntry = archive.GetEntry(PreviewEntryName);
                    if (previewEntry != null)
                    {
                        previewPng = ReadAllBytes(previewEntry, ct);
                    }

                    var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!entry.FullName.StartsWith(AssetsPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var assetName = entry.FullName.Substring(AssetsPrefix.Length);
                        if (string.IsNullOrEmpty(assetName) && entry.FullName.EndsWith("/", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        LoadedTemplate.ValidateSafeAssetFileName(assetName);
                        if (assets.ContainsKey(assetName))
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                "模板包含大小写冲突的重复内嵌资源文件。");
                        }

                        assets[assetName] = ReadAllBytes(entry, ct);
                    }

                    return Task.FromResult(new LoadedTemplate
                    {
                        Manifest = manifest,
                        Template = template,
                        RuntimeState = runtimeState,
                        Assets = assets,
                        PreviewPng = previewPng
                    });
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (InvalidDataException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板文件已损坏，无法读取 ZIP 归档内容。");
            }
            catch (JsonException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板文件内容格式错误，JSON 解析失败。");
            }
            catch (UnauthorizedAccessException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "无权读取模板文件，请检查文件访问权限。");
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "读取模板文件失败，请检查文件路径或占用状态。");
            }
        }

        public Task SaveTemplateAsync(string filePath, LoadedTemplate loaded, byte[]? previewPng = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "模板保存路径不能为空。");
            }
            if (loaded == null)
            {
                throw new ArgumentNullException(nameof(loaded));
            }

            ValidateAssetsForWrite(loaded.Assets);

            loaded.Manifest.SchemaVersion = TemplateManifest.ComputeRequiredSchemaVersion(loaded.Template);
            loaded.Template.SchemaVersion = loaded.Manifest.SchemaVersion;
            if (loaded.Manifest.TemplateId == Guid.Empty)
            {
                loaded.Manifest.TemplateId = loaded.Template.TemplateId != Guid.Empty
                    ? loaded.Template.TemplateId
                    : Guid.NewGuid();
            }
            loaded.Template.TemplateId = loaded.Manifest.TemplateId;
            loaded.Manifest.UpdatedAtUtc = DateTime.UtcNow;

            if (previewPng != null)
            {
                loaded.PreviewPng = previewPng;
            }

            try
            {
                WriteArchiveAtomic(filePath, loaded, ct);
                return Task.CompletedTask;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无权写入模板文件（文件可能为只读或缺少目录权限）。");
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "保存模板文件失败，请检查路径合法性、磁盘空间或网络连接。");
            }
        }

        public async Task SaveRuntimeStateAtomicAsync(string filePath, TemplateRuntimeState state, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            var loaded = await LoadAsync(filePath, ct).ConfigureAwait(false);
            loaded.RuntimeState = state;
            loaded.Manifest.UpdatedAtUtc = DateTime.UtcNow;

            try
            {
                WriteArchiveAtomic(filePath, loaded, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法将最新运行状态写入模板文件（文件可能为只读或无写入权限）。");
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法将最新运行状态写入模板文件（路径非法、共享断开或文件被占用）。");
            }
        }

        private static void ValidateAssetsForWrite(Dictionary<string, byte[]>? assets)
        {
            if (assets == null)
            {
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in assets)
            {
                LoadedTemplate.ValidateSafeAssetFileName(kv.Key);
                if (!seen.Add(kv.Key))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        "模板包含大小写冲突的重复内嵌资源文件。");
                }
            }
        }

        private static int ReadRequiredSchemaVersion(string json, string logicalName)
        {
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"模板内容 {logicalName} 格式无效。");
                }

                JsonElement versionProp = default;
                var matchCount = 0;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase))
                    {
                        versionProp = prop.Value;
                        matchCount++;
                    }
                }

                if (matchCount != 1 || versionProp.ValueKind != JsonValueKind.Number || !versionProp.TryGetInt32(out var version))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"模板内容 {logicalName} 缺少唯一且有效的 schemaVersion 字段。");
                }

                return version;
            }
        }

        private static void ValidateSchemaVersion(int version)
        {
            if (version <= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板文件版本号无效。");
            }

            if (version > TemplateManifest.MaxSupportedSchemaVersion)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateVersionUnsupported,
                    $"当前软件不支持模板格式版本 v{version}，请升级软件后再打开。");
            }
        }

        private static void WriteArchiveAtomic(string filePath, LoadedTemplate loaded, CancellationToken ct)
        {
            var fullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(fullPath))
            {
                var attrs = File.GetAttributes(fullPath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "目标模板文件为只读，无法写入。");
                }
            }

            var tempPath = Path.Combine(
                directory ?? ".",
                $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.albl.tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        WriteJsonEntry(archive, ManifestEntryName, loaded.Manifest);
                        var templateToSerialize = loaded.Template;
                        if (templateToSerialize.Layers != null && !TemplateLayerResolver.UsesLayerFeatures(templateToSerialize))
                        {
                            templateToSerialize = new LabelTemplate
                            {
                                SchemaVersion = templateToSerialize.SchemaVersion,
                                TemplateId = templateToSerialize.TemplateId,
                                Name = templateToSerialize.Name,
                                Page = templateToSerialize.Page,
                                CalibrationOffset = templateToSerialize.CalibrationOffset,
                                Fields = templateToSerialize.Fields,
                                Elements = templateToSerialize.Elements,
                                Layers = null
                            };
                        }
                        WriteJsonEntry(archive, TemplateEntryName, templateToSerialize);
                        WriteJsonEntry(archive, RuntimeStateEntryName, loaded.RuntimeState);

                        if (loaded.PreviewPng != null && loaded.PreviewPng.Length > 0)
                        {
                            WriteBinaryEntry(archive, PreviewEntryName, loaded.PreviewPng, ct);
                        }

                        if (loaded.Assets != null)
                        {
                            foreach (var kv in loaded.Assets)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (kv.Value == null)
                                {
                                    continue;
                                }

                                LoadedTemplate.ValidateSafeAssetFileName(kv.Key);
                                var entryName = AssetsPrefix + kv.Key;
                                WriteBinaryEntry(archive, entryName, kv.Value, ct);
                            }
                        }
                    }

                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                {
                    File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, fullPath);
                }
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }
        }

        private static T DeserializeJson<T>(string json, string logicalName)
        {
            var result = JsonSerializer.Deserialize<T>(json, JsonOptions);
            if (result == null)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"模板内容 {logicalName} 为空或格式无效。");
            }
            return result;
        }

        private static string ReadAllText(ZipArchiveEntry entry, CancellationToken ct)
        {
            var bytes = ReadAllBytes(entry, ct);
            return Encoding.UTF8.GetString(bytes);
        }

        private static void WriteJsonEntry<T>(ZipArchive archive, string entryName, T payload)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var stream = entry.Open())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                var json = JsonSerializer.Serialize(payload, JsonOptions);
                writer.Write(json);
            }
        }

        private static void WriteBinaryEntry(ZipArchive archive, string entryName, byte[] data, CancellationToken ct)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
            using (var stream = entry.Open())
            {
                var offset = 0;
                while (offset < data.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    var count = Math.Min(CopyBufferSize, data.Length - offset);
                    stream.Write(data, offset, count);
                    offset += count;
                }
            }
        }

        private static byte[] ReadAllBytes(ZipArchiveEntry entry, CancellationToken ct)
        {
            using (var stream = entry.Open())
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[CopyBufferSize];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Ignore best-effort cleanup failure.
            }
        }
    }
}
