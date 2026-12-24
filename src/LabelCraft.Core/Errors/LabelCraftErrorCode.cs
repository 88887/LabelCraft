using System;

namespace LabelCraft.Core.Errors
{
    public enum LabelCraftErrorCode
    {
        None = 0,
        TemplateNotFound,
        TemplateCorrupted,
        TemplateVersionUnsupported,
        FontMissing,
        PrinterInvalid,
        PaperSizeUnavailable,
        PaperSizeMismatch,
        FieldRequiredEmpty,
        FieldLengthMismatch,
        SdkFieldUnknown,
        SdkFieldDuplicateCase,
        QuantityInvalid,
        SerialLimitExceeded,
        SerialConfirmationRequired,
        SerialStateWriteFailed,
        BarcodeDataInvalid,
        BarcodeTooSmall,
        TextOverflow,
        SpoolerSubmitFailed,
        InternalError,

        /// <summary>REQ-DES-07: object-value substring references a missing/invalid/self/cyclic element (OBJECT_REFERENCE_INVALID).</summary>
        ObjectReferenceInvalid,

        /// <summary>REQ-DES-09: substring value violates its character filter or numeric type (DATA_TYPE_MISMATCH).</summary>
        DataTypeMismatch,

        /// <summary>REQ-SDK-05: invalid SDK request argument such as null request, empty path, or non-positive DPI/max dimension (INVALID_ARGUMENT).</summary>
        InvalidArgument,

        /// <summary>REQ-DES-11 (T2.13): template references a global data source ID that does not exist in the active global store (GLOBAL_DATA_SOURCE_NOT_FOUND).</summary>
        GlobalDataSourceNotFound
    }

    public sealed class LabelCraftException : Exception
    {
        public LabelCraftErrorCode ErrorCode { get; }
        public string? FieldName { get; }
        public string? ElementId { get; }

        public LabelCraftException(
            LabelCraftErrorCode errorCode,
            string message,
            string? fieldName = null,
            string? elementId = null,
            Exception? innerException = null)
            : base(message, innerException)
        {
            ErrorCode = errorCode;
            FieldName = fieldName;
            ElementId = elementId;
        }
    }
}
