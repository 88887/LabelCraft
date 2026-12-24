using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Validation;

namespace AutoLabel.Core.Localization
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

        public static string GetErrorCodeTitle(AutoLabelErrorCode code, string? languageCode = null)
        {
            var lang = ResolveOrDefault(languageCode ?? _currentLanguage);
            if (lang == EnglishUs)
            {
                return code switch
                {
                    AutoLabelErrorCode.TemplateNotFound => "Template Not Found",
                    AutoLabelErrorCode.TemplateCorrupted => "Template or Configuration Corrupted",
                    AutoLabelErrorCode.TemplateVersionUnsupported => "Unsupported Template Version",
                    AutoLabelErrorCode.FontMissing => "Missing Required Font",
                    AutoLabelErrorCode.PrinterInvalid => "Printer Unavailable",
                    AutoLabelErrorCode.PaperSizeUnavailable => "Driver Paper Size Unavailable",
                    AutoLabelErrorCode.PaperSizeMismatch => "Paper Size Mismatch",
                    AutoLabelErrorCode.FieldRequiredEmpty => "Required Field Empty",
                    AutoLabelErrorCode.FieldLengthMismatch => "Field Length Mismatch",
                    AutoLabelErrorCode.SdkFieldUnknown => "Unknown Field Name",
                    AutoLabelErrorCode.SdkFieldDuplicateCase => "Duplicate Field Name (Case Conflict)",
                    AutoLabelErrorCode.QuantityInvalid => "Invalid Print Quantity",
                    AutoLabelErrorCode.SerialLimitExceeded => "Serial Number Limit Exceeded",
                    AutoLabelErrorCode.SerialConfirmationRequired => "Serial Confirmation Required",
                    AutoLabelErrorCode.SerialStateWriteFailed => "Serial State Save Failed",
                    AutoLabelErrorCode.BarcodeDataInvalid => "Invalid Barcode Data",
                    AutoLabelErrorCode.BarcodeTooSmall => "Barcode Size Too Small",
                    AutoLabelErrorCode.TextOverflow => "Text Overflow",
                    AutoLabelErrorCode.SpoolerSubmitFailed => "Print Submission Failed",
                    AutoLabelErrorCode.ObjectReferenceInvalid => "Invalid Object Reference",
                    AutoLabelErrorCode.DataTypeMismatch => "Data Type or Character Filter Mismatch",
                    AutoLabelErrorCode.InvalidArgument => "Invalid Argument",
                    AutoLabelErrorCode.GlobalDataSourceNotFound => "Missing Global Data Source",
                    _ => "Operation Error"
                };
            }

            if (lang == VietnameseVn)
            {
                return code switch
                {
                    AutoLabelErrorCode.TemplateNotFound => "Không tìm thấy mẫu nhãn",
                    AutoLabelErrorCode.TemplateCorrupted => "Mẫu nhãn hoặc cấu hình bị hỏng",
                    AutoLabelErrorCode.TemplateVersionUnsupported => "Phiên bản mẫu không được hỗ trợ",
                    AutoLabelErrorCode.FontMissing => "Thiếu phông chữ bắt buộc",
                    AutoLabelErrorCode.PrinterInvalid => "Máy in không khả dụng",
                    AutoLabelErrorCode.PaperSizeUnavailable => "Không thể đọc khổ giấy trình điều khiển",
                    AutoLabelErrorCode.PaperSizeMismatch => "Khổ giấy không khớp",
                    AutoLabelErrorCode.FieldRequiredEmpty => "Thiếu dữ liệu trường bắt buộc",
                    AutoLabelErrorCode.FieldLengthMismatch => "Độ dài trường không khớp",
                    AutoLabelErrorCode.SdkFieldUnknown => "Tên trường không xác định",
                    AutoLabelErrorCode.SdkFieldDuplicateCase => "Trùng tên trường (khác chữ hoa/thường)",
                    AutoLabelErrorCode.QuantityInvalid => "Số lượng in không hợp lệ",
                    AutoLabelErrorCode.SerialLimitExceeded => "Vượt giới hạn số nhảy tự động",
                    AutoLabelErrorCode.SerialConfirmationRequired => "Cần xác nhận số nhảy",
                    AutoLabelErrorCode.SerialStateWriteFailed => "Lưu trạng thái số nhảy thất bại",
                    AutoLabelErrorCode.BarcodeDataInvalid => "Dữ liệu mã vạch không hợp lệ",
                    AutoLabelErrorCode.BarcodeTooSmall => "Kích thước mã vạch quá nhỏ",
                    AutoLabelErrorCode.TextOverflow => "Văn bản bị tràn khung",
                    AutoLabelErrorCode.SpoolerSubmitFailed => "Gửi lệnh in thất bại",
                    AutoLabelErrorCode.ObjectReferenceInvalid => "Tham chiếu đối tượng không hợp lệ",
                    AutoLabelErrorCode.DataTypeMismatch => "Kiểu dữ liệu hoặc bộ lọc ký tự không khớp",
                    AutoLabelErrorCode.InvalidArgument => "Tham số không hợp lệ",
                    AutoLabelErrorCode.GlobalDataSourceNotFound => "Thiếu nguồn dữ liệu dùng chung",
                    _ => "Lỗi thao tác"
                };
            }

            return code switch
            {
                AutoLabelErrorCode.TemplateNotFound => "未找到模板文件",
                AutoLabelErrorCode.TemplateCorrupted => "模板或配置文件已损坏",
                AutoLabelErrorCode.TemplateVersionUnsupported => "不支持的模板版本",
                AutoLabelErrorCode.FontMissing => "缺少模板所需字体",
                AutoLabelErrorCode.PrinterInvalid => "打印机不可用",
                AutoLabelErrorCode.PaperSizeUnavailable => "无法读取驱动纸张尺寸",
                AutoLabelErrorCode.PaperSizeMismatch => "纸张尺寸不匹配",
                AutoLabelErrorCode.FieldRequiredEmpty => "必填字段为空",
                AutoLabelErrorCode.FieldLengthMismatch => "字段长度不匹配",
                AutoLabelErrorCode.SdkFieldUnknown => "未知字段名称",
                AutoLabelErrorCode.SdkFieldDuplicateCase => "字段名称大小写冲突",
                AutoLabelErrorCode.QuantityInvalid => "打印份数无效",
                AutoLabelErrorCode.SerialLimitExceeded => "流水号超出上限",
                AutoLabelErrorCode.SerialConfirmationRequired => "需要确认流水号变更",
                AutoLabelErrorCode.SerialStateWriteFailed => "流水号状态保存失败",
                AutoLabelErrorCode.BarcodeDataInvalid => "条码数据无效",
                AutoLabelErrorCode.BarcodeTooSmall => "条码尺寸过小",
                AutoLabelErrorCode.TextOverflow => "文本溢出",
                AutoLabelErrorCode.SpoolerSubmitFailed => "提交打印队列失败",
                AutoLabelErrorCode.ObjectReferenceInvalid => "对象引用无效",
                AutoLabelErrorCode.DataTypeMismatch => "数据类型或字符过滤不匹配",
                AutoLabelErrorCode.InvalidArgument => "参数无效",
                AutoLabelErrorCode.GlobalDataSourceNotFound => "缺少全局数据源",
                _ => "操作错误"
            };
        }

        public static string GetErrorCodeMessage(
            AutoLabelErrorCode code,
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

            if (code == AutoLabelErrorCode.FontMissing && !string.IsNullOrWhiteSpace(originalMessage))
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
            if (exception is AutoLabelException ale)
            {
                return GetErrorCodeMessage(ale.ErrorCode, ale.Message, ale.FieldName, ale.ElementId, languageCode);
            }

            return GetErrorCodeMessage(AutoLabelErrorCode.InternalError, null, null, null, languageCode);
        }

        private static string GetBaseErrorMessage(AutoLabelErrorCode code, string lang)
        {
            if (lang == EnglishUs)
            {
                return code switch
                {
                    AutoLabelErrorCode.TemplateNotFound => "The specified .albl template file could not be found.",
                    AutoLabelErrorCode.TemplateCorrupted => "The template or local configuration file is corrupted or unreadable.",
                    AutoLabelErrorCode.TemplateVersionUnsupported => "This template requires a newer version of AutoLabel. Please upgrade the software first.",
                    AutoLabelErrorCode.FontMissing => "One or more fonts required by this template are not installed on this computer.",
                    AutoLabelErrorCode.PrinterInvalid => "The selected printer is unavailable or offline. Please check the printer connection.",
                    AutoLabelErrorCode.PaperSizeUnavailable => "Unable to read the paper size from the printer driver. Please verify printer preferences.",
                    AutoLabelErrorCode.PaperSizeMismatch => "The template paper size does not match the printer driver paper size.",
                    AutoLabelErrorCode.FieldRequiredEmpty => "A required input field is empty. Please fill in a valid value before printing.",
                    AutoLabelErrorCode.FieldLengthMismatch => "The field value length does not meet the configured constraint.",
                    AutoLabelErrorCode.SdkFieldUnknown => "An unknown field name was supplied for this template.",
                    AutoLabelErrorCode.SdkFieldDuplicateCase => "Duplicate field names differing only by case were detected.",
                    AutoLabelErrorCode.QuantityInvalid => "Print quantity must be a valid positive integer within the allowed range.",
                    AutoLabelErrorCode.SerialLimitExceeded => "The serial number sequence exceeds its configured maximum limit.",
                    AutoLabelErrorCode.SerialConfirmationRequired => "Please confirm the serial number range before submitting the print job.",
                    AutoLabelErrorCode.SerialStateWriteFailed => "Failed to atomically persist the serial number state. Printing has been aborted to prevent duplicate serials.",
                    AutoLabelErrorCode.BarcodeDataInvalid => "The barcode content is invalid or incompatible with the selected symbology.",
                    AutoLabelErrorCode.BarcodeTooSmall => "The barcode module width or quiet zone is too small to scan reliably.",
                    AutoLabelErrorCode.TextOverflow => "Text content overflows its bounding box. Adjust the text, font size, or box dimensions.",
                    AutoLabelErrorCode.SpoolerSubmitFailed => "Failed to submit the print job to the Windows print spooler or printer port.",
                    AutoLabelErrorCode.ObjectReferenceInvalid => "An object-value reference points to a missing, invalid, or cyclic element.",
                    AutoLabelErrorCode.DataTypeMismatch => "The value violates the configured data type or character filter rules.",
                    AutoLabelErrorCode.InvalidArgument => "One or more input parameters are invalid. Please check your settings and try again.",
                    AutoLabelErrorCode.GlobalDataSourceNotFound => "A referenced global data source was not found in the active global store.",
                    _ => "An unexpected internal error occurred. Please check the diagnostic logs for details."
                };
            }

            if (lang == VietnameseVn)
            {
                return code switch
                {
                    AutoLabelErrorCode.TemplateNotFound => "Không tìm thấy tệp mẫu nhãn .albl được chỉ định.",
                    AutoLabelErrorCode.TemplateCorrupted => "Tệp mẫu nhãn hoặc tệp cấu hình cục bộ bị hỏng hoặc không thể đọc.",
                    AutoLabelErrorCode.TemplateVersionUnsupported => "Mẫu nhãn này yêu cầu phiên bản AutoLabel mới hơn. Vui lòng nâng cấp phần mềm trước.",
                    AutoLabelErrorCode.FontMissing => "Một hoặc nhiều phông chữ mà mẫu nhãn yêu cầu chưa được cài đặt trên máy tính này.",
                    AutoLabelErrorCode.PrinterInvalid => "Máy in đã chọn không khả dụng hoặc ngoại tuyến. Vui lòng kiểm tra kết nối máy in.",
                    AutoLabelErrorCode.PaperSizeUnavailable => "Không thể đọc kích thước giấy từ trình điều khiển máy in. Vui lòng kiểm tra tùy chọn máy in.",
                    AutoLabelErrorCode.PaperSizeMismatch => "Kích thước giấy của mẫu nhãn không khớp với khổ giấy trong trình điều khiển máy in.",
                    AutoLabelErrorCode.FieldRequiredEmpty => "Trường bắt buộc đang để trống. Vui lòng nhập giá trị hợp lệ trước khi in.",
                    AutoLabelErrorCode.FieldLengthMismatch => "Độ dài giá trị trường không đáp ứng quy tắc đã cấu hình.",
                    AutoLabelErrorCode.SdkFieldUnknown => "Đã cung cấp tên trường không tồn tại trong mẫu nhãn này.",
                    AutoLabelErrorCode.SdkFieldDuplicateCase => "Phát hiện tên trường trùng lặp chỉ khác chữ hoa/chữ thường.",
                    AutoLabelErrorCode.QuantityInvalid => "Số lượng in phải là số nguyên dương hợp lệ trong phạm vi cho phép.",
                    AutoLabelErrorCode.SerialLimitExceeded => "Chuỗi số nhảy tự động vượt quá giới hạn tối đa đã cấu hình.",
                    AutoLabelErrorCode.SerialConfirmationRequired => "Vui lòng xác nhận phạm vi số nhảy trước khi gửi lệnh in.",
                    AutoLabelErrorCode.SerialStateWriteFailed => "Không thể lưu trạng thái số nhảy an toàn. Quá trình in đã bị hủy để tránh trùng số.",
                    AutoLabelErrorCode.BarcodeDataInvalid => "Nội dung mã vạch không hợp lệ hoặc không tương thích với loại mã đã chọn.",
                    AutoLabelErrorCode.BarcodeTooSmall => "Độ rộng mô-đun hoặc vùng trống mã vạch quá nhỏ để quét ổn định.",
                    AutoLabelErrorCode.TextOverflow => "Nội dung văn bản bị tràn khỏi khung chứa. Hãy điều chỉnh nội dung, cỡ chữ hoặc kích thước khung.",
                    AutoLabelErrorCode.SpoolerSubmitFailed => "Không thể gửi lệnh in đến hàng đợi in Windows hoặc cổng máy in.",
                    AutoLabelErrorCode.ObjectReferenceInvalid => "Tham chiếu giá trị đối tượng trỏ đến phần tử bị thiếu, không hợp lệ hoặc vòng lặp.",
                    AutoLabelErrorCode.DataTypeMismatch => "Giá trị vi phạm kiểu dữ liệu hoặc quy tắc lọc ký tự đã cấu hình.",
                    AutoLabelErrorCode.InvalidArgument => "Một hoặc nhiều tham số đầu vào không hợp lệ. Vui lòng kiểm tra lại cài đặt.",
                    AutoLabelErrorCode.GlobalDataSourceNotFound => "Không tìm thấy nguồn dữ liệu dùng chung được tham chiếu trong kho hiện tại.",
                    _ => "Đã xảy ra lỗi nội bộ không mong muốn. Vui lòng kiểm tra nhật ký chẩn đoán để biết thêm chi tiết."
                };
            }

            return code switch
            {
                AutoLabelErrorCode.TemplateNotFound => "未找到指定的 .albl 模板文件。",
                AutoLabelErrorCode.TemplateCorrupted => "模板或本地配置文件已损坏或无法读取。",
                AutoLabelErrorCode.TemplateVersionUnsupported => "当前软件版本低于模板所需版本，请先升级软件后再打开。",
                AutoLabelErrorCode.FontMissing => "本机缺少模板所用字体，请安装字体后重试。",
                AutoLabelErrorCode.PrinterInvalid => "所选打印机不可用或已脱机，请检查打印机连接。",
                AutoLabelErrorCode.PaperSizeUnavailable => "无法从打印机驱动读取纸张尺寸，请检查打印首选项。",
                AutoLabelErrorCode.PaperSizeMismatch => "模板纸张尺寸与打印机驱动纸张尺寸不匹配。",
                AutoLabelErrorCode.FieldRequiredEmpty => "必填输入字段为空，请填写有效值后再打印。",
                AutoLabelErrorCode.FieldLengthMismatch => "字段内容长度不符合约束规则。",
                AutoLabelErrorCode.SdkFieldUnknown => "传入了模板中不存在的字段名称。",
                AutoLabelErrorCode.SdkFieldDuplicateCase => "检测到仅大小写不同的重复字段名称。",
                AutoLabelErrorCode.QuantityInvalid => "打印份数必须为允许范围内的正整数。",
                AutoLabelErrorCode.SerialLimitExceeded => "流水号序列超出配置上限。",
                AutoLabelErrorCode.SerialConfirmationRequired => "提交打印前请先确认流水号变更范围。",
                AutoLabelErrorCode.SerialStateWriteFailed => "流水号状态原子落盘失败，已中止打印以防重号。",
                AutoLabelErrorCode.BarcodeDataInvalid => "条码内容无效或不符合所选码制规则。",
                AutoLabelErrorCode.BarcodeTooSmall => "条码模块尺寸或静区过小，无法保证扫码识别。",
                AutoLabelErrorCode.TextOverflow => "文本内容超出边界框，请调整内容、字号或文本框尺寸。",
                AutoLabelErrorCode.SpoolerSubmitFailed => "提交打印作业至 Windows 打印队列或端口失败。",
                AutoLabelErrorCode.ObjectReferenceInvalid => "对象值引用指向缺失、无效或循环引用的元素。",
                AutoLabelErrorCode.DataTypeMismatch => "输入值不符合配置的数据类型或字符过滤规则。",
                AutoLabelErrorCode.InvalidArgument => "参数无效，请检查输入设置后重试。",
                AutoLabelErrorCode.GlobalDataSourceNotFound => "当前全局数据源库中未找到被引用的全局数据源。",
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
