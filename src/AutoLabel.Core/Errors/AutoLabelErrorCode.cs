using System;

namespace AutoLabel.Core.Errors
{
    public enum AutoLabelErrorCode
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
        InvalidArgument
    }

    public sealed class AutoLabelException : Exception
    {
        public AutoLabelErrorCode ErrorCode { get; }
        public string? FieldName { get; }
        public string? ElementId { get; }

        public AutoLabelException(
            AutoLabelErrorCode errorCode,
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
