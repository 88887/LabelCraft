using System;
using System.Collections.Generic;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Sdk
{
    public sealed class TemplateFieldInfo
    {
        public string FieldId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? SdkFieldName { get; set; }
        public FieldSourceType SourceType { get; set; }
        public bool IsRequired { get; set; }
        public int? FixedLength { get; set; }
        public string? DefaultValue { get; set; }
        public bool IsGlobal { get; set; }
    }

    public sealed class SdkPrintRequest
    {
        public string TemplatePath { get; set; } = string.Empty;
        public string PrinterName { get; set; } = string.Empty;
        public int Quantity { get; set; } = 1;
        public Dictionary<string, string>? FieldValues { get; set; }
        public int ResultBatchSize { get; set; } = 500;
        public string? GlobalDataSourceStorePath { get; set; }
    }

    public sealed class PrintedLabelValues
    {
        public int SequenceIndex { get; set; }
        public DateTime TimestampSnapshot { get; set; }
        public Dictionary<string, string> FieldValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public sealed class FieldValidationError
    {
        public LabelCraftErrorCode ErrorCode { get; set; }
        public string? FieldName { get; set; }
        public string? ElementId { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class SdkPrintResult
    {
        public bool Submitted { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string? ErrorMessage { get; set; }
        public List<FieldValidationError> ValidationErrors { get; } = new List<FieldValidationError>();
        public int TotalLabelsSubmitted { get; set; }
    }

    public sealed class SdkPreviewRequest
    {
        public string TemplatePath { get; set; } = string.Empty;
        public Dictionary<string, string>? FieldValues { get; set; }
        public int Dpi { get; set; } = 203;
        public int? MaxWidthPx { get; set; }
        public int? MaxHeightPx { get; set; }
        public bool Use1bpp { get; set; }
        public bool StrictValidation { get; set; } = true;
        public string? GlobalDataSourceStorePath { get; set; }
    }

    public sealed class SdkPreviewResult
    {
        public bool Succeeded { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string? ErrorMessage { get; set; }
        public List<FieldValidationError> ValidationErrors { get; } = new List<FieldValidationError>();
        public byte[]? PngBytes { get; set; }
        public int WidthPx { get; set; }
        public int HeightPx { get; set; }
        public Dictionary<string, string> ResolvedFieldValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
