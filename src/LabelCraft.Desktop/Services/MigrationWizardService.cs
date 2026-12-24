using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Storage;

namespace LabelCraft.Desktop.Services
{
    public sealed class MigrationAnalysisReport
    {
        public string SourcePath { get; set; } = string.Empty;
        public string SourceFileName { get; set; } = string.Empty;
        public string SourceSha256 { get; set; } = string.Empty;
        public string ParseMode { get; set; } = BarTenderParseModes.FallbackUnparsed;
        public bool IsBtxmlFormat { get; set; }
        public bool DimensionsExtracted => DraftResult?.DimensionsExtracted ?? false;
        public BtwMigrationDraftResult DraftResult { get; set; } = new BtwMigrationDraftResult();
    }

    public sealed class MigrationDraftConfirmation
    {
        public string TemplateName { get; set; } = string.Empty;
        public double LabelWidthMm { get; set; } = 80.0;
        public double LabelHeightMm { get; set; } = 50.0;
        public bool IncludeSerialField { get; set; } = true;
        public string SerialFieldName { get; set; } = "SN";
        public string SerialPrefix { get; set; } = "SN";
        public string SerialSuffix { get; set; } = string.Empty;
        public int SerialDigitLength { get; set; } = 4;
        public long ConfirmedFirstSerialStart { get; set; } = 1;
        public bool RisksAndSerialConfirmedByOperator { get; set; }
    }

    public sealed record MigrationDraftBuildResult(
        bool IsValid,
        LoadedTemplate? Draft,
        string? ErrorMessage);

    /// <summary>
    /// Thin Desktop wrapper over <see cref="BarTenderTemplateMigrationService"/> (T4.3-RC1 / T3.8 / UI-07 / REQ-MIG-01).
    /// Preserves operator confirmation gate for UI-07 while sharing the UI-free read-only analysis and draft builder in LabelCraft.Core.
    /// </summary>
    public static class MigrationWizardService
    {
        public static MigrationAnalysisReport AnalyzeSourceReadOnly(string sourceFilePath)
        {
            var coreReport = BarTenderTemplateMigrationService.AnalyzeReadOnly(sourceFilePath);
            return new MigrationAnalysisReport
            {
                SourcePath = coreReport.SourcePath,
                SourceFileName = coreReport.SourceFileName,
                SourceSha256 = coreReport.SourceSha256,
                ParseMode = coreReport.ParseMode,
                IsBtxmlFormat = coreReport.IsStructuredParsed,
                DraftResult = coreReport.DraftResult
            };
        }

        public static MigrationDraftBuildResult BuildConfirmedDraft(
            MigrationAnalysisReport? report,
            MigrationDraftConfirmation? confirmation)
        {
            if (report == null)
            {
                return new MigrationDraftBuildResult(false, null, "请先选择并分析 BarTender 样本副本（.xml 或 .btw）。");
            }

            var opt = confirmation ?? new MigrationDraftConfirmation();

            var coreReport = new BarTenderAnalysisResult
            {
                SourcePath = report.SourcePath,
                SourceFileName = report.SourceFileName,
                SourceSha256 = report.SourceSha256,
                ParseMode = report.ParseMode,
                DraftResult = report.DraftResult
            };

            var built = BarTenderTemplateMigrationService.BuildDraft(
                coreReport,
                new BarTenderDraftBuildOptions
                {
                    TemplateName = opt.TemplateName,
                    LabelWidthMm = opt.LabelWidthMm,
                    LabelHeightMm = opt.LabelHeightMm,
                    IncludeSerialField = opt.IncludeSerialField,
                    SerialFieldName = opt.SerialFieldName,
                    SerialPrefix = opt.SerialPrefix,
                    SerialSuffix = opt.SerialSuffix,
                    SerialDigitLength = opt.SerialDigitLength,
                    InitialSerialStart = opt.ConfirmedFirstSerialStart
                });

            return new MigrationDraftBuildResult(built.IsValid, built.Draft, built.ErrorMessage);
        }

        /// <summary>
        /// Computes a safe .albl output path in the same directory as the source file.
        /// Never returns the source path itself and avoids overwriting an existing file by appending a numeric suffix if needed.
        /// </summary>
        public static string BuildBesideSourceOutputPath(string sourcePath, string? preferredTemplateName = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "源文件路径为空，无法确定同路径保存位置。");
            }

            var fullSource = Path.GetFullPath(sourcePath);
            var dir = Path.GetDirectoryName(fullSource);
            if (string.IsNullOrWhiteSpace(dir))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "无法解析源文件所在目录。");
            }

            var baseName = string.IsNullOrWhiteSpace(preferredTemplateName)
                ? Path.GetFileNameWithoutExtension(fullSource)
                : preferredTemplateName!.Trim();
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                baseName = baseName.Replace(invalid, '_');
            }
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "MigratedDraft";
            }

            var candidate = Path.Combine(dir, baseName + ".albl");
            if (!File.Exists(candidate) &&
                !string.Equals(Path.GetFullPath(candidate), fullSource, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }

            for (int i = 1; i <= 9999; i++)
            {
                var numbered = Path.Combine(dir, $"{baseName}_{i}.albl");
                if (!File.Exists(numbered) &&
                    !string.Equals(Path.GetFullPath(numbered), fullSource, StringComparison.OrdinalIgnoreCase))
                {
                    return numbered;
                }
            }

            return Path.Combine(dir, $"{baseName}_{Guid.NewGuid():N}.albl");
        }

        public static async Task<bool> SaveDraftAsync(
            ILabelTemplateRepository repository,
            ITemplateLockProvider lockProvider,
            string outputAlblPath,
            LoadedTemplate draft,
            string sourcePath,
            CancellationToken ct = default)
        {
            if (repository == null) throw new ArgumentNullException(nameof(repository));
            if (lockProvider == null) throw new ArgumentNullException(nameof(lockProvider));
            if (draft == null) throw new ArgumentNullException(nameof(draft));
            if (string.IsNullOrWhiteSpace(outputAlblPath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "输出 .albl 草稿路径不能为空。");
            }

            if (!string.IsNullOrWhiteSpace(sourcePath) &&
                string.Equals(Path.GetFullPath(outputAlblPath), Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "禁止覆盖原始迁移样本文件，请选择新的 .albl 输出路径。");
            }

            var previewPng = TemplateThumbnailGenerator.TryGeneratePreviewPng(draft);
            using var targetLock = await lockProvider.AcquireAsync(outputAlblPath, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            await repository.SaveTemplateAsync(outputAlblPath, draft, previewPng: previewPng, ct: ct).ConfigureAwait(false);
            return true;
        }

        public static string ComputeFileSha256ReadOnly(string filePath)
        {
            return BarTenderTemplateMigrationService.ComputeFileSha256ReadOnly(filePath);
        }

        public static bool TryParsePositiveDouble(string? text, out double value)
        {
            value = 0;
            return !string.IsNullOrWhiteSpace(text) &&
                   double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   BarTenderTemplateMigrationService.IsFinitePositive(value);
        }
    }
}
