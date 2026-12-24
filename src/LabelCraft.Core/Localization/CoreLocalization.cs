using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Validation;

namespace LabelCraft.Core.Localization
{
    /// <summary>
    /// Core layer localization registry and error/validation message translator (REQ-I18N-01 / REQ-I18N-04).
    /// Supports zh-CN (default), en-US, and vi-VN with zero external dependencies and full net472/net10 compatibility.
    /// </summary>
    public static class CoreLocalization
    {
        public const string ChineseSimplified = "zh-CN";
        public const string EnglishUs = "en-US";
        public const string VietnameseVn = "vi-VN";
        public const string DefaultLanguage = ChineseSimplified;

        public static readonly IReadOnlyList<string> SupportedLanguages = new[]
        {
            ChineseSimplified,
            EnglishUs,
            VietnameseVn
        };

        private static volatile string _currentLanguage = DefaultLanguage;

        public static string CurrentLanguage
        {
            get => _currentLanguage;
            set => _currentLanguage = ResolveOrDefault(value);
        }

        public static bool IsSupportedLanguage(string? raw)
        {
            return NormalizeLanguageCode(raw) != null;
        }

        public static string? NormalizeLanguageCode(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var cleaned = raw!.Trim().Replace('_', '-');
            if (string.Equals(cleaned, "zh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "zh-cn", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "zh-hans", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "zh-sg", StringComparison.OrdinalIgnoreCase))
            {
                return ChineseSimplified;
            }

            if (string.Equals(cleaned, "en", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "en-us", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "en-gb", StringComparison.OrdinalIgnoreCase))
            {
                return EnglishUs;
            }

            if (string.Equals(cleaned, "vi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "vi-vn", StringComparison.OrdinalIgnoreCase))
            {
                return VietnameseVn;
            }

            return null;
        }

        public static string ResolveOrDefault(string? raw)
        {
            return NormalizeLanguageCode(raw) ?? DefaultLanguage;
        }

        public static CultureInfo GetCultureInfo(string? languageCode = null)
        {
            var resolved = ResolveOrDefault(languageCode ?? _currentLanguage);
            try
            {
                return CultureInfo.GetCultureInfo(resolved);
            }
            catch
            {
                return CultureInfo.InvariantCulture;
            }
        }

        public static string GetNativeLanguageName(string? languageCode)
        {
            return ResolveOrDefault(languageCode) switch
            {
                EnglishUs => "English",
                VietnameseVn => "Tiếng Việt",
                _ => "简体中文"
            };
        }

        public static string GetErrorCodeTitle(LabelCraftErrorCode code, string? languageCode = null)
        {
            var lang = ResolveOrDefault(languageCode ?? _currentLanguage);
            if (lang == EnglishUs)
            {
                return code switch
                {
                    LabelCraftErrorCode.TemplateNotFound => "Template Not Found",
                    LabelCraftErrorCode.TemplateCorrupted => "Template or Configuration Corrupted",
                    LabelCraftErrorCode.TemplateVersionUnsupported => "Unsupported Template Version",
                    LabelCraftErrorCode.FontMissing => "Missing Required Font",
                    LabelCraftErrorCode.PrinterInvalid => "Printer Unavailable",
                    LabelCraftErrorCode.PaperSizeUnavailable => "Driver Paper Size Unavailable",
                    LabelCraftErrorCode.PaperSizeMismatch => "Paper Size Mismatch",
                    LabelCraftErrorCode.FieldRequiredEmpty => "Required Field Empty",
                    LabelCraftErrorCode.FieldLengthMismatch => "Field Length Mismatch",
                    LabelCraftErrorCode.SdkFieldUnknown => "Unknown Field Name",
                    LabelCraftErrorCode.SdkFieldDuplicateCase => "Duplicate Field Name (Case Conflict)",
                    LabelCraftErrorCode.QuantityInvalid => "Invalid Print Quantity",
                    LabelCraftErrorCode.SerialLimitExceeded => "Serial Number Limit Exceeded",
                    LabelCraftErrorCode.SerialConfirmationRequired => "Serial Confirmation Required",
                    LabelCraftErrorCode.SerialStateWriteFailed => "Serial State Save Failed",
                    LabelCraftErrorCode.BarcodeDataInvalid => "Invalid Barcode Data",
                    LabelCraftErrorCode.BarcodeTooSmall => "Barcode Size Too Small",
                    LabelCraftErrorCode.TextOverflow => "Text Overflow",
                    LabelCraftErrorCode.SpoolerSubmitFailed => "Print Submission Failed",
                    LabelCraftErrorCode.ObjectReferenceInvalid => "Invalid Object Reference",
                    LabelCraftErrorCode.DataTypeMismatch => "Data Type or Character Filter Mismatch",
                    LabelCraftErrorCode.InvalidArgument => "Invalid Argument",
                    LabelCraftErrorCode.GlobalDataSourceNotFound => "Missing Global Data Source",
                    _ => "Operation Error"
                };
            }

            if (lang == VietnameseVn)
            {
                return code switch
                {
                    LabelCraftErrorCode.TemplateNotFound => "Không tìm thấy mẫu nhãn",
                    LabelCraftErrorCode.TemplateCorrupted => "Mẫu nhãn hoặc cấu hình bị hỏng",
                    LabelCraftErrorCode.TemplateVersionUnsupported => "Phiên bản mẫu không được hỗ trợ",
                    LabelCraftErrorCode.FontMissing => "Thiếu phông chữ bắt buộc",
                    LabelCraftErrorCode.PrinterInvalid => "Máy in không khả dụng",
                    LabelCraftErrorCode.PaperSizeUnavailable => "Không thể đọc khổ giấy trình điều khiển",
                    LabelCraftErrorCode.PaperSizeMismatch => "Khổ giấy không khớp",
                    LabelCraftErrorCode.FieldRequiredEmpty => "Thiếu dữ liệu trường bắt buộc",
                    LabelCraftErrorCode.FieldLengthMismatch => "Độ dài trường không khớp",
                    LabelCraftErrorCode.SdkFieldUnknown => "Tên trường không xác định",
                    LabelCraftErrorCode.SdkFieldDuplicateCase => "Trùng tên trường (khác chữ hoa/thường)",
                    LabelCraftErrorCode.QuantityInvalid => "Số lượng in không hợp lệ",
                    LabelCraftErrorCode.SerialLimitExceeded => "Vượt giới hạn số nhảy tự động",
                    LabelCraftErrorCode.SerialConfirmationRequired => "Cần xác nhận số nhảy",
                    LabelCraftErrorCode.SerialStateWriteFailed => "Lưu trạng thái số nhảy thất bại",
                    LabelCraftErrorCode.BarcodeDataInvalid => "Dữ liệu mã vạch không hợp lệ",
                    LabelCraftErrorCode.BarcodeTooSmall => "Kích thước mã vạch quá nhỏ",
                    LabelCraftErrorCode.TextOverflow => "Văn bản bị tràn khung",
                    LabelCraftErrorCode.SpoolerSubmitFailed => "Gửi lệnh in thất bại",
                    LabelCraftErrorCode.ObjectReferenceInvalid => "Tham chiếu đối tượng không hợp lệ",
                    LabelCraftErrorCode.DataTypeMismatch => "Kiểu dữ liệu hoặc bộ lọc ký tự không khớp",
                    LabelCraftErrorCode.InvalidArgument => "Tham số không hợp lệ",
                    LabelCraftErrorCode.GlobalDataSourceNotFound => "Thiếu nguồn dữ liệu dùng chung",
                    _ => "Lỗi thao tác"
                };
            }

            return code switch
            {
                LabelCraftErrorCode.TemplateNotFound => "未找到模板文件",
                LabelCraftErrorCode.TemplateCorrupted => "模板或配置文件已损坏",
                LabelCraftErrorCode.TemplateVersionUnsupported => "不支持的模板版本",
                LabelCraftErrorCode.FontMissing => "缺少模板所需字体",
                LabelCraftErrorCode.PrinterInvalid => "打印机不可用",
                LabelCraftErrorCode.PaperSizeUnavailable => "无法读取驱动纸张尺寸",
                LabelCraftErrorCode.PaperSizeMismatch => "纸张尺寸不匹配",
                LabelCraftErrorCode.FieldRequiredEmpty => "必填字段为空",
                LabelCraftErrorCode.FieldLengthMismatch => "字段长度不匹配",
                LabelCraftErrorCode.SdkFieldUnknown => "未知字段名称",
                LabelCraftErrorCode.SdkFieldDuplicateCase => "字段名称大小写冲突",
                LabelCraftErrorCode.QuantityInvalid => "打印份数无效",
                LabelCraftErrorCode.SerialLimitExceeded => "流水号超出上限",
                LabelCraftErrorCode.SerialConfirmationRequired => "需要确认流水号变更",
                LabelCraftErrorCode.SerialStateWriteFailed => "流水号状态保存失败",
                LabelCraftErrorCode.BarcodeDataInvalid => "条码数据无效",
                LabelCraftErrorCode.BarcodeTooSmall => "条码尺寸过小",
                LabelCraftErrorCode.TextOverflow => "文本溢出",
                LabelCraftErrorCode.SpoolerSubmitFailed => "提交打印队列失败",
                LabelCraftErrorCode.ObjectReferenceInvalid => "对象引用无效",
                LabelCraftErrorCode.DataTypeMismatch => "数据类型或字符过滤不匹配",
                LabelCraftErrorCode.InvalidArgument => "参数无效",
                LabelCraftErrorCode.GlobalDataSourceNotFound => "缺少全局数据源",
                _ => "操作错误"
            };
        }

        public static string GetErrorCodeMessage(
            LabelCraftErrorCode code,
            string? originalMessage = null,
            string? fieldName = null,
            string? elementId = null,
            string? languageCode = null)
        {
            var lang = ResolveOrDefault(languageCode ?? _currentLanguage);
            if (lang == ChineseSimplified && !string.IsNullOrWhiteSpace(originalMessage))
            {
                return originalMessage!;
            }

            var contextSuffix = BuildContextSuffix(lang, fieldName, elementId);
            var baseMsg = GetBaseErrorMessage(code, lang);

            if (code == LabelCraftErrorCode.FontMissing && !string.IsNullOrWhiteSpace(originalMessage))
            {
                var fonts = ExtractMissingFonts(originalMessage!);
                if (!string.IsNullOrWhiteSpace(fonts))
                {
                    return lang switch
                    {
                        EnglishUs => $"Missing required template fonts on this computer: {fonts}. Please install them and try again.",
                        VietnameseVn => $"Máy tính này thiếu phông chữ của mẫu nhãn: {fonts}. Vui lòng cài đặt phông chữ và thử lại.",
                        _ => originalMessage!
                    };
                }
            }

            return string.IsNullOrEmpty(contextSuffix) ? baseMsg : $"{baseMsg} {contextSuffix}";
        }

        public static string LocalizeIssue(ValidationIssue issue, string? languageCode = null)
        {
            if (issue == null) return string.Empty;
            return GetErrorCodeMessage(issue.ErrorCode, issue.Message, issue.FieldName, issue.ElementId, languageCode);
        }

        public static string LocalizeException(Exception exception, string? languageCode = null)
        {
            if (exception == null) return string.Empty;
            if (exception is LabelCraftException ale)
            {
                return GetErrorCodeMessage(ale.ErrorCode, ale.Message, ale.FieldName, ale.ElementId, languageCode);
            }

            return GetErrorCodeMessage(LabelCraftErrorCode.InternalError, null, null, null, languageCode);
        }

        private static string GetBaseErrorMessage(LabelCraftErrorCode code, string lang)
        {
            if (lang == EnglishUs)
            {
                return code switch
                {
                    LabelCraftErrorCode.TemplateNotFound => "The specified .albl template file could not be found.",
                    LabelCraftErrorCode.TemplateCorrupted => "The template or local configuration file is corrupted or unreadable.",
                    LabelCraftErrorCode.TemplateVersionUnsupported => "This template requires a newer version of LabelCraft. Please upgrade the software first.",
                    LabelCraftErrorCode.FontMissing => "One or more fonts required by this template are not installed on this computer.",
                    LabelCraftErrorCode.PrinterInvalid => "The selected printer is unavailable or offline. Please check the printer connection.",
                    LabelCraftErrorCode.PaperSizeUnavailable => "Unable to read the paper size from the printer driver. Please verify printer preferences.",
                    LabelCraftErrorCode.PaperSizeMismatch => "The template paper size does not match the printer driver paper size.",
                    LabelCraftErrorCode.FieldRequiredEmpty => "A required input field is empty. Please fill in a valid value before printing.",
                    LabelCraftErrorCode.FieldLengthMismatch => "The field value length does not meet the configured constraint.",
                    LabelCraftErrorCode.SdkFieldUnknown => "An unknown field name was supplied for this template.",
                    LabelCraftErrorCode.SdkFieldDuplicateCase => "Duplicate field names differing only by case were detected.",
                    LabelCraftErrorCode.QuantityInvalid => "Print quantity must be a valid positive integer within the allowed range.",
                    LabelCraftErrorCode.SerialLimitExceeded => "The serial number sequence exceeds its configured maximum limit.",
                    LabelCraftErrorCode.SerialConfirmationRequired => "Please confirm the serial number range before submitting the print job.",
                    LabelCraftErrorCode.SerialStateWriteFailed => "Failed to atomically persist the serial number state. Printing has been aborted to prevent duplicate serials.",
                    LabelCraftErrorCode.BarcodeDataInvalid => "The barcode content is invalid or incompatible with the selected symbology.",
                    LabelCraftErrorCode.BarcodeTooSmall => "The barcode module width or quiet zone is too small to scan reliably.",
                    LabelCraftErrorCode.TextOverflow => "Text content overflows its bounding box. Adjust the text, font size, or box dimensions.",
                    LabelCraftErrorCode.SpoolerSubmitFailed => "Failed to submit the print job to the Windows print spooler or printer port.",
                    LabelCraftErrorCode.ObjectReferenceInvalid => "An object-value reference points to a missing, invalid, or cyclic element.",
                    LabelCraftErrorCode.DataTypeMismatch => "The value violates the configured data type or character filter rules.",
                    LabelCraftErrorCode.InvalidArgument => "One or more input parameters are invalid. Please check your settings and try again.",
                    LabelCraftErrorCode.GlobalDataSourceNotFound => "A referenced global data source was not found in the active global store.",
                    _ => "An unexpected internal error occurred. Please check the diagnostic logs for details."
                };
            }

            if (lang == VietnameseVn)
            {
                return code switch
                {
                    LabelCraftErrorCode.TemplateNotFound => "Không tìm thấy tệp mẫu nhãn .albl được chỉ định.",
                    LabelCraftErrorCode.TemplateCorrupted => "Tệp mẫu nhãn hoặc tệp cấu hình cục bộ bị hỏng hoặc không thể đọc.",
                    LabelCraftErrorCode.TemplateVersionUnsupported => "Mẫu nhãn này yêu cầu phiên bản LabelCraft mới hơn. Vui lòng nâng cấp phần mềm trước.",
                    LabelCraftErrorCode.FontMissing => "Một hoặc nhiều phông chữ mà mẫu nhãn yêu cầu chưa được cài đặt trên máy tính này.",
                    LabelCraftErrorCode.PrinterInvalid => "Máy in đã chọn không khả dụng hoặc ngoại tuyến. Vui lòng kiểm tra kết nối máy in.",
                    LabelCraftErrorCode.PaperSizeUnavailable => "Không thể đọc kích thước giấy từ trình điều khiển máy in. Vui lòng kiểm tra tùy chọn máy in.",
                    LabelCraftErrorCode.PaperSizeMismatch => "Kích thước giấy của mẫu nhãn không khớp với khổ giấy trong trình điều khiển máy in.",
                    LabelCraftErrorCode.FieldRequiredEmpty => "Trường bắt buộc đang để trống. Vui lòng nhập giá trị hợp lệ trước khi in.",
                    LabelCraftErrorCode.FieldLengthMismatch => "Độ dài giá trị trường không đáp ứng quy tắc đã cấu hình.",
                    LabelCraftErrorCode.SdkFieldUnknown => "Đã cung cấp tên trường không tồn tại trong mẫu nhãn này.",
                    LabelCraftErrorCode.SdkFieldDuplicateCase => "Phát hiện tên trường trùng lặp chỉ khác chữ hoa/chữ thường.",
                    LabelCraftErrorCode.QuantityInvalid => "Số lượng in phải là số nguyên dương hợp lệ trong phạm vi cho phép.",
                    LabelCraftErrorCode.SerialLimitExceeded => "Chuỗi số nhảy tự động vượt quá giới hạn tối đa đã cấu hình.",
                    LabelCraftErrorCode.SerialConfirmationRequired => "Vui lòng xác nhận phạm vi số nhảy trước khi gửi lệnh in.",
                    LabelCraftErrorCode.SerialStateWriteFailed => "Không thể lưu trạng thái số nhảy an toàn. Quá trình in đã bị hủy để tránh trùng số.",
                    LabelCraftErrorCode.BarcodeDataInvalid => "Nội dung mã vạch không hợp lệ hoặc không tương thích với loại mã đã chọn.",
                    LabelCraftErrorCode.BarcodeTooSmall => "Độ rộng mô-đun hoặc vùng trống mã vạch quá nhỏ để quét ổn định.",
                    LabelCraftErrorCode.TextOverflow => "Nội dung văn bản bị tràn khỏi khung chứa. Hãy điều chỉnh nội dung, cỡ chữ hoặc kích thước khung.",
                    LabelCraftErrorCode.SpoolerSubmitFailed => "Không thể gửi lệnh in đến hàng đợi in Windows hoặc cổng máy in.",
                    LabelCraftErrorCode.ObjectReferenceInvalid => "Tham chiếu giá trị đối tượng trỏ đến phần tử bị thiếu, không hợp lệ hoặc vòng lặp.",
                    LabelCraftErrorCode.DataTypeMismatch => "Giá trị vi phạm kiểu dữ liệu hoặc quy tắc lọc ký tự đã cấu hình.",
                    LabelCraftErrorCode.InvalidArgument => "Một hoặc nhiều tham số đầu vào không hợp lệ. Vui lòng kiểm tra lại cài đặt.",
                    LabelCraftErrorCode.GlobalDataSourceNotFound => "Không tìm thấy nguồn dữ liệu dùng chung được tham chiếu trong kho hiện tại.",
                    _ => "Đã xảy ra lỗi nội bộ không mong muốn. Vui lòng kiểm tra nhật ký chẩn đoán để biết thêm chi tiết."
                };
            }

            return code switch
            {
                LabelCraftErrorCode.TemplateNotFound => "未找到指定的 .albl 模板文件。",
                LabelCraftErrorCode.TemplateCorrupted => "模板或本地配置文件已损坏或无法读取。",
                LabelCraftErrorCode.TemplateVersionUnsupported => "当前软件版本低于模板所需版本，请先升级软件后再打开。",
                LabelCraftErrorCode.FontMissing => "本机缺少模板所用字体，请安装字体后重试。",
                LabelCraftErrorCode.PrinterInvalid => "所选打印机不可用或已脱机，请检查打印机连接。",
                LabelCraftErrorCode.PaperSizeUnavailable => "无法从打印机驱动读取纸张尺寸，请检查打印首选项。",
                LabelCraftErrorCode.PaperSizeMismatch => "模板纸张尺寸与打印机驱动纸张尺寸不匹配。",
                LabelCraftErrorCode.FieldRequiredEmpty => "必填输入字段为空，请填写有效值后再打印。",
                LabelCraftErrorCode.FieldLengthMismatch => "字段内容长度不符合约束规则。",
                LabelCraftErrorCode.SdkFieldUnknown => "传入了模板中不存在的字段名称。",
                LabelCraftErrorCode.SdkFieldDuplicateCase => "检测到仅大小写不同的重复字段名称。",
                LabelCraftErrorCode.QuantityInvalid => "打印份数必须为允许范围内的正整数。",
                LabelCraftErrorCode.SerialLimitExceeded => "流水号序列超出配置上限。",
                LabelCraftErrorCode.SerialConfirmationRequired => "提交打印前请先确认流水号变更范围。",
                LabelCraftErrorCode.SerialStateWriteFailed => "流水号状态原子落盘失败，已中止打印以防重号。",
                LabelCraftErrorCode.BarcodeDataInvalid => "条码内容无效或不符合所选码制规则。",
                LabelCraftErrorCode.BarcodeTooSmall => "条码模块尺寸或静区过小，无法保证扫码识别。",
                LabelCraftErrorCode.TextOverflow => "文本内容超出边界框，请调整内容、字号或文本框尺寸。",
                LabelCraftErrorCode.SpoolerSubmitFailed => "提交打印作业至 Windows 打印队列或端口失败。",
                LabelCraftErrorCode.ObjectReferenceInvalid => "对象值引用指向缺失、无效或循环引用的元素。",
                LabelCraftErrorCode.DataTypeMismatch => "输入值不符合配置的数据类型或字符过滤规则。",
                LabelCraftErrorCode.InvalidArgument => "参数无效，请检查输入设置后重试。",
                LabelCraftErrorCode.GlobalDataSourceNotFound => "当前全局数据源库中未找到被引用的全局数据源。",
                _ => "发生未预期的内部错误，请查看诊断日志了解详情。"
            };
        }

        private static string BuildContextSuffix(string lang, string? fieldName, string? elementId)
        {
            var hasField = !string.IsNullOrWhiteSpace(fieldName);
            var hasElem = !string.IsNullOrWhiteSpace(elementId);
            if (!hasField && !hasElem) return string.Empty;

            if (lang == EnglishUs)
            {
                if (hasField && hasElem) return $"(Field: {fieldName}, Element: {elementId})";
                return hasField ? $"(Field: {fieldName})" : $"(Element: {elementId})";
            }

            if (lang == VietnameseVn)
            {
                if (hasField && hasElem) return $"(Trường: {fieldName}, Phần tử: {elementId})";
                return hasField ? $"(Trường: {fieldName})" : $"(Phần tử: {elementId})";
            }

            if (hasField && hasElem) return $"（字段：{fieldName}，元素：{elementId}）";
            return hasField ? $"（字段：{fieldName}）" : $"（元素：{elementId}）";
        }

        private static string? ExtractMissingFonts(string originalMessage)
        {
            var match = Regex.Match(originalMessage, @"字体[：:]\s*([^，,。]+)");
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }
    }
}
