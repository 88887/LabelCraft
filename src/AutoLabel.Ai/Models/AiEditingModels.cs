using System;
using System.Collections.Generic;
using AutoLabel.Core.Editing;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using AutoLabel.Core.Validation;

namespace AutoLabel.Ai.Models
{
    public enum AiAttachmentKind
    {
        /// <summary>视觉参考图：用于版面仿制/对照修改，以多模态 image_url 发送给模型。</summary>
        ReferenceImage = 0,

        /// <summary>内嵌图片 / Logo：本地注册为 ImageAsset，仅告知模型 assetFileName 与宽高比，严禁输出 base64。</summary>
        EmbeddedImageAsset = 1,

        /// <summary>数据样本文件：.csv / .txt / .json / .albl，按行数与字节上限截断后作为数据源或风格参考。</summary>
        DataSampleFile = 2,

        /// <summary>BarTender 存量模板：.btw 或 BTXML .xml，强制先走本地只读确定性解析再交给 AI 精修。</summary>
        BarTenderTemplate = 3
    }

    public sealed class AiAttachmentItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FileName { get; set; } = string.Empty;
        public string Extension { get; set; } = string.Empty;
        public AiAttachmentKind Kind { get; set; }
        public string MimeType { get; set; } = string.Empty;

        /// <summary>视觉参考图或预览图 PNG/JPEG 字节（仅内存使用，不落盘日志）。</summary>
        public byte[]? ImageBytes { get; set; }

        /// <summary>内嵌图片注册后的安全资源文件名（用于 ImageElement.AssetFileName）。</summary>
        public string? RegisteredAssetFileName { get; set; }

        public int ImageWidthPx { get; set; }
        public int ImageHeightPx { get; set; }
        public double ImageAspectRatio => ImageHeightPx > 0 ? Math.Round((double)ImageWidthPx / ImageHeightPx, 4) : 1.0;

        /// <summary>数据文件或 .albl 的受限文本样本摘要。</summary>
        public string? SampleSummaryText { get; set; }

        public bool IsSampleTruncated { get; set; }

        /// <summary>BarTender 只读解析结果（仅当 Kind == BarTenderTemplate）。</summary>
        public BarTenderAnalysisResult? BarTenderAnalysis { get; set; }

        /// <summary>BarTender 只读解析生成的初始 .albl 草稿（仅内存使用）。</summary>
        public LabelTemplate? BarTenderInitialDraft { get; set; }

        /// <summary>BarTender 草稿渲染的 PNG 预览图（可选）。</summary>
        public byte[]? BarTenderDraftPreviewPng { get; set; }

        public string DisplayBadgeText => Kind switch
        {
            AiAttachmentKind.ReferenceImage => $"{FileName} · 参考仿制",
            AiAttachmentKind.EmbeddedImageAsset => $"{FileName} · 插入Logo ({RegisteredAssetFileName})",
            AiAttachmentKind.DataSampleFile => $"{FileName} · 样本参考",
            AiAttachmentKind.BarTenderTemplate => $"{FileName} · 只读解析 ({BarTenderAnalysis?.ParseMode ?? "unknown"})",
            _ => FileName
        };
    }

    public sealed class SelectedElementSummary
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string ElementType { get; set; } = string.Empty;
    }

    public sealed class AiConversationTurn
    {
        public string Role { get; set; } = "user";
        public string Content { get; set; } = string.Empty;
    }

    public sealed class AiEditContext
    {
        public LabelTemplate? CurrentTemplate { get; set; }
        public IReadOnlyDictionary<string, byte[]>? CurrentAssets { get; set; }
        public IReadOnlyList<SelectedElementSummary> SelectedElements { get; set; } = Array.Empty<SelectedElementSummary>();
        public IReadOnlyList<string> InstalledFonts { get; set; } = Array.Empty<string>();
        public bool IncludeCanvasSnapshot { get; set; }
        public byte[]? CanvasSnapshotPng { get; set; }
        public IReadOnlyList<AiAttachmentItem> Attachments { get; set; } = Array.Empty<AiAttachmentItem>();
        public IReadOnlyList<AiConversationTurn> RecentHistory { get; set; } = Array.Empty<AiConversationTurn>();
    }

    public enum AiProposedActionKind
    {
        MessageOnly = 0,
        Patch = 1,
        ReplaceTemplate = 2
    }

    public sealed class AiEditProposal
    {
        public bool Succeeded { get; set; }
        public AutoLabelErrorCode ErrorCode { get; set; } = AutoLabelErrorCode.None;
        public string ErrorMessage { get; set; } = string.Empty;
        public string AssistantMessage { get; set; } = string.Empty;
        public AiProposedActionKind ActionKind { get; set; } = AiProposedActionKind.MessageOnly;
        public LabelTemplate? CandidateTemplate { get; set; }
        public Dictionary<string, byte[]> CandidateAssets { get; set; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public TemplateDiffSummary? DiffSummary { get; set; }
        public ValidationResult Validation { get; set; } = new ValidationResult();
        public bool CanApply => Succeeded && CandidateTemplate != null && Validation.IsValid && ActionKind != AiProposedActionKind.MessageOnly;
        public int AutoCorrectionRoundsUsed { get; set; }
        public List<string> MigrationRisks { get; set; } = new List<string>();
        public string? BarTenderParseMode { get; set; }
        public string? BarTenderSourceSha256 { get; set; }
        public string RawChangeJson { get; set; } = string.Empty;
    }

    public sealed class AiConnectionTestResult
    {
        public bool Succeeded { get; set; }
        public AutoLabelErrorCode ErrorCode { get; set; } = AutoLabelErrorCode.None;
        public string Message { get; set; } = string.Empty;
        public long LatencyMs { get; set; }
    }
}
