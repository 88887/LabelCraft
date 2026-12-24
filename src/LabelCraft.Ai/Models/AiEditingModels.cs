using System;
using System.Collections.Generic;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;

namespace LabelCraft.Ai.Models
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
        BarTenderTemplate = 3,

        /// <summary>办公文档：.pdf / .docx / .xlsx，本地纯内存受限提取文本与表格内容供 AI 解读或生成标签。</summary>
        DocumentFile = 4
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

        /// <summary>本地 ZXing 预扫描识别出的条码/二维码事实清单（适用于参考图及 PDF/Word 内嵌图）。</summary>
        public List<DetectedBarcodeHint> DetectedBarcodes { get; set; } = new List<DetectedBarcodeHint>();

        /// <summary>自动去阴影/去外围背景裁切后的净图 PNG 字节（用于精准量尺、双图视觉自检与画布参考底图）。</summary>
        public byte[]? CroppedReferencePngBytes { get; set; }

        /// <summary>是否触发了自动裁切外围背景/阴影。</summary>
        public bool WasAutoCropped { get; set; }

        /// <summary>裁切后净图宽度（像素）。</summary>
        public int CroppedWidthPx { get; set; }

        /// <summary>裁切后净图高度（像素）。</summary>
        public int CroppedHeightPx { get; set; }

        /// <summary>本地 SkiaSharp 像素量尺提取出的主要非条码文字/内容块位置清单（百分比坐标）。</summary>
        public List<ReferenceLayoutBlockHint> DetectedLayoutBlocks { get; set; } = new List<ReferenceLayoutBlockHint>();

        public string DisplayBadgeText => Kind switch
        {
            AiAttachmentKind.ReferenceImage => $"{FileName} · 参考仿制",
            AiAttachmentKind.EmbeddedImageAsset => $"{FileName} · 插入Logo ({RegisteredAssetFileName})",
            AiAttachmentKind.DataSampleFile => $"{FileName} · 样本参考",
            AiAttachmentKind.BarTenderTemplate => $"{FileName} · 只读解析 ({BarTenderAnalysis?.ParseMode ?? "unknown"})",
            AiAttachmentKind.DocumentFile => $"{FileName} · 文档解读",
            _ => FileName
        };
    }

    public sealed class DetectedBarcodeHint
    {
        public string Symbology { get; set; } = string.Empty;
        public string DecodedText { get; set; } = string.Empty;
        public double XPercent { get; set; }
        public double YPercent { get; set; }
        public double WidthPercent { get; set; }
        public double HeightPercent { get; set; }
        /// <summary>标记边界框是否已经过真实墨水外边缘恢复与可信度校验；为 false 时仅可信其码制与内容，不得直接覆盖元素尺寸。</summary>
        public bool HasReliableBounds { get; set; } = true;
    }

    public sealed class ReferenceLayoutBlockHint
    {
        public string Kind { get; set; } = "TextBlock";
        public double XPercent { get; set; }
        public double YPercent { get; set; }
        public double WidthPercent { get; set; }
        public double HeightPercent { get; set; }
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
        ReplaceTemplate = 2,
        MultiTemplates = 3
    }

    public sealed class AiCandidateTemplateItem
    {
        public string TemplateName { get; set; } = string.Empty;
        public LabelTemplate? CandidateTemplate { get; set; }
        public Dictionary<string, byte[]> CandidateAssets { get; set; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public ValidationResult Validation { get; set; } = new ValidationResult();
        public string Summary { get; set; } = string.Empty;
        public bool CanCreate => CandidateTemplate != null && Validation.IsValid;
    }

    public sealed class AiEditProposal
    {
        public bool Succeeded { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string ErrorMessage { get; set; } = string.Empty;
        public string AssistantMessage { get; set; } = string.Empty;
        public AiProposedActionKind ActionKind { get; set; } = AiProposedActionKind.MessageOnly;
        public LabelTemplate? CandidateTemplate { get; set; }
        public Dictionary<string, byte[]> CandidateAssets { get; set; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public List<AiCandidateTemplateItem> CandidateTemplates { get; set; } = new List<AiCandidateTemplateItem>();
        public TemplateDiffSummary? DiffSummary { get; set; }
        public ValidationResult Validation { get; set; } = new ValidationResult();
        public bool CanApply =>
            ActionKind == AiProposedActionKind.MultiTemplates
                ? CandidateTemplates.Exists(t => t.CanCreate)
                : (Succeeded && CandidateTemplate != null && Validation.IsValid && ActionKind != AiProposedActionKind.MessageOnly);
        public int AutoCorrectionRoundsUsed { get; set; }
        public bool VisualRefinementApplied { get; set; }
        public int PixelAlignedElementCount { get; set; }
        public long ElapsedMs { get; set; }
        public List<string> ProcessingTrace { get; set; } = new List<string>();
        public byte[]? PrimaryReferenceUnderlayPng { get; set; }
        public List<string> MigrationRisks { get; set; } = new List<string>();
        public string? BarTenderParseMode { get; set; }
        public string? BarTenderSourceSha256 { get; set; }
        public string RawChangeJson { get; set; } = string.Empty;
    }

    public sealed class AiConnectionTestResult
    {
        public bool Succeeded { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string Message { get; set; } = string.Empty;
        public long LatencyMs { get; set; }
    }
}
