using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Localization;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;

namespace LabelCraft.Desktop.Services
{
    public enum ValidationAlertActionKind
    {
        None = 0,
        ShowFontGuide,
        OpenPrinterPreferences,
        LocateInput,
        LocateElement,
        RecheckFilePermission
    }

    public enum ValidationAlertDialogAction
    {
        BackToEdit = 0,
        LocateTarget = 1,
        RevalidateAndPrint = 2
    }

    public sealed record FileWriteCheckResult(bool IsWritable, string StatusMessage);

    public sealed class ValidationAlertCard : INotifyPropertyChanged
    {
        private string? _inlineFeedbackText;

        public ValidationAlertCard(
            LabelCraftErrorCode errorCode,
            string categoryLabel,
            string title,
            string message,
            string locationText,
            ValidationAlertActionKind actionKind,
            string actionButtonText,
            string? expectedSpecText = null,
            string? actualSpecText = null,
            string? targetFieldId = null,
            string? targetFieldName = null,
            string? targetElementId = null,
            string accentColorHex = "#DC2626",
            string badgeBackgroundHex = "#FEE2E2",
            string badgeForegroundHex = "#B91C1C")
        {
            ErrorCode = errorCode;
            CategoryLabel = categoryLabel;
            Title = title;
            Message = message;
            LocationText = locationText;
            ActionKind = actionKind;
            ActionButtonText = actionButtonText;
            ExpectedSpecText = expectedSpecText;
            ActualSpecText = actualSpecText;
            TargetFieldId = targetFieldId;
            TargetFieldName = targetFieldName;
            TargetElementId = targetElementId;
            AccentColorHex = accentColorHex;
            BadgeBackgroundHex = badgeBackgroundHex;
            BadgeForegroundHex = badgeForegroundHex;
        }

        public LabelCraftErrorCode ErrorCode { get; }
        public string CategoryLabel { get; }
        public string Title { get; }
        public string Message { get; }
        public string LocationText { get; }
        public ValidationAlertActionKind ActionKind { get; }
        public string ActionButtonText { get; }
        public string? ExpectedSpecText { get; }
        public string? ActualSpecText { get; }
        public string? TargetFieldId { get; }
        public string? TargetFieldName { get; }
        public string? TargetElementId { get; }
        public string AccentColorHex { get; }
        public string BadgeBackgroundHex { get; }
        public string BadgeForegroundHex { get; }

        public bool HasAction => ActionKind != ValidationAlertActionKind.None && !string.IsNullOrWhiteSpace(ActionButtonText);
        public bool HasLocation => !string.IsNullOrWhiteSpace(LocationText);
        public bool HasSpecComparison => !string.IsNullOrWhiteSpace(ExpectedSpecText) || !string.IsNullOrWhiteSpace(ActualSpecText);
        public bool HasInlineFeedback => !string.IsNullOrWhiteSpace(_inlineFeedbackText);

        public string? InlineFeedbackText
        {
            get => _inlineFeedbackText;
            set
            {
                if (!string.Equals(_inlineFeedbackText, value, StringComparison.Ordinal))
                {
                    _inlineFeedbackText = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InlineFeedbackText)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasInlineFeedback)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record ValidationAlertSummary(
        string HeaderTitle,
        string HeaderSubtitle,
        IReadOnlyList<ValidationAlertCard> Cards);

    public static class ValidationAlertService
    {
        public static ValidationAlertSummary BuildSummary(
            IReadOnlyList<ValidationIssue> issues,
            LabelTemplate? template = null,
            PrinterMediaInfo? printerMedia = null,
            string? templateFilePath = null)
        {
            var safeIssues = issues ?? Array.Empty<ValidationIssue>();
            var cards = new List<ValidationAlertCard>(safeIssues.Count);
            foreach (var issue in safeIssues)
            {
                var card = BuildCard(issue, template, printerMedia, templateFilePath);
                cards.Add(LocalizeCardIfNeeded(card, issue));
            }

            var headerTitle = cards.Count > 0
                ? LocalizationService.Format("Str.Val.HeaderWithCount", cards.Count)
                : LocalizationService.Get("Str.Val.HeaderDefault");
            var headerSubtitle = LocalizationService.Get("Str.Val.Subtitle");

            return new ValidationAlertSummary(headerTitle, headerSubtitle, cards);
        }

        private static ValidationAlertCard LocalizeCardIfNeeded(ValidationAlertCard card, ValidationIssue issue)
        {
            var lang = CoreLocalization.CurrentLanguage;
            if (string.Equals(lang, CoreLocalization.ChineseSimplified, StringComparison.OrdinalIgnoreCase))
            {
                return card;
            }

            var localizedTitle = CoreLocalization.GetErrorCodeTitle(issue.ErrorCode, lang);
            var localizedMessage = CoreLocalization.LocalizeIssue(issue, lang);
            var localizedAction = GetLocalizedActionButtonText(card.ActionKind, lang);
            var localizedCategory = localizedTitle;

            return new ValidationAlertCard(
                card.ErrorCode,
                localizedCategory,
                localizedTitle,
                localizedMessage,
                card.LocationText,
                card.ActionKind,
                localizedAction,
                card.ExpectedSpecText,
                card.ActualSpecText,
                card.TargetFieldId,
                card.TargetFieldName,
                card.TargetElementId,
                card.AccentColorHex,
                card.BadgeBackgroundHex,
                card.BadgeForegroundHex);
        }

        private static string GetLocalizedActionButtonText(ValidationAlertActionKind actionKind, string lang)
        {
            if (lang == CoreLocalization.EnglishUs)
            {
                return actionKind switch
                {
                    ValidationAlertActionKind.ShowFontGuide => "Font Install Guide",
                    ValidationAlertActionKind.OpenPrinterPreferences => "Printer Preferences",
                    ValidationAlertActionKind.LocateInput => "Locate Input Field",
                    ValidationAlertActionKind.LocateElement => "Locate Element",
                    ValidationAlertActionKind.RecheckFilePermission => "Recheck Permissions",
                    _ => string.Empty
                };
            }

            if (lang == CoreLocalization.VietnameseVn)
            {
                return actionKind switch
                {
                    ValidationAlertActionKind.ShowFontGuide => "Hướng dẫn cài phông",
                    ValidationAlertActionKind.OpenPrinterPreferences => "Tùy chọn máy in",
                    ValidationAlertActionKind.LocateInput => "Định vị trường nhập",
                    ValidationAlertActionKind.LocateElement => "Định vị phần tử",
                    ValidationAlertActionKind.RecheckFilePermission => "Kiểm tra lại quyền",
                    _ => string.Empty
                };
            }

            return string.Empty;
        }

        public static FileWriteCheckResult CheckTemplateFileWritable(string? templateFilePath)
        {
            if (string.IsNullOrWhiteSpace(templateFilePath))
            {
                return new FileWriteCheckResult(false, "当前尚未打开磁盘模板文件，请先保存或打开 .albl 模板。");
            }

            var fileName = SafeFileName(templateFilePath);
            try
            {
                if (!File.Exists(templateFilePath))
                {
                    return new FileWriteCheckResult(false, $"文件「{fileName}」当前不可访问（可能已被移动或共享目录已断开）。");
                }

                var attrs = File.GetAttributes(templateFilePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    return new FileWriteCheckResult(false, $"文件「{fileName}」仍为只读属性，请取消只读或确认写入权限后重试。");
                }

                using (File.Open(templateFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    // Non-destructive read/write open probe only; never mutates bytes or hash.
                }

                return new FileWriteCheckResult(true, $"文件「{fileName}」当前权限正常且可写，可点击「重新校验并打印」。");
            }
            catch (UnauthorizedAccessException)
            {
                return new FileWriteCheckResult(false, $"文件「{fileName}」缺少写入权限，请检查只读属性或目录权限。");
            }
            catch (IOException)
            {
                return new FileWriteCheckResult(false, $"文件「{fileName}」当前被占用或共享连接已断开，请稍后重试。");
            }
            catch (Exception)
            {
                return new FileWriteCheckResult(false, $"无法确认文件「{fileName}」的写入权限，请检查本地或共享目录状态。");
            }
        }

        private static ValidationAlertCard BuildCard(
            ValidationIssue issue,
            LabelTemplate? template,
            PrinterMediaInfo? printerMedia,
            string? templateFilePath)
        {
            var safeMessage = DailyPrintWorkbenchService.SanitizeErrorMessage(issue.ErrorCode, issue.Message);
            var safeFieldName = SanitizeInlineToken(issue.FieldName);
            var safeElementId = SanitizeInlineToken(issue.ElementId);

            ResolveTargets(template, safeFieldName, safeElementId, out var targetField, out var targetElement, out var elementIndex);

            var targetFieldId = targetField?.Id;
            var resolvedFieldName = targetField?.DisplayName ?? safeFieldName;
            var locationParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(resolvedFieldName))
            {
                locationParts.Add($"字段：{resolvedFieldName}");
            }
            if (targetElement != null)
            {
                locationParts.Add($"元素：#{elementIndex + 1} {DescribeElementType(targetElement)} ({targetElement.Id})");
            }
            else if (!string.IsNullOrWhiteSpace(safeElementId))
            {
                locationParts.Add($"元素：{safeElementId}");
            }

            var locationText = string.Join(" · ", locationParts);

            switch (issue.ErrorCode)
            {
                case LabelCraftErrorCode.FontMissing:
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "字体缺失",
                        safeMessage,
                        "安装缺失的 Windows 字体后即可继续打印。",
                        locationText,
                        ValidationAlertActionKind.ShowFontGuide,
                        "查看字体安装指引",
                        targetElementId: safeElementId);

                case LabelCraftErrorCode.PrinterInvalid:
                {
                    var printerLabel = !string.IsNullOrWhiteSpace(printerMedia?.PrinterName)
                        ? $"打印机：{SanitizeInlineToken(printerMedia.PrinterName)}"
                        : "打印机：未选择或不可用";
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "打印机不可用",
                        "所选打印机不存在或当前不可用",
                        safeMessage,
                        printerLabel,
                        ValidationAlertActionKind.OpenPrinterPreferences,
                        "打开打印首选项");
                }

                case LabelCraftErrorCode.PaperSizeUnavailable:
                {
                    var expectedSpec = template != null
                        ? $"模板要求: {template.Page.TotalRowWidthMm:F1} × {template.Page.LabelHeightMm:F1} mm"
                        : null;
                    var printerLabel = !string.IsNullOrWhiteSpace(printerMedia?.PrinterName)
                        ? $"打印机：{SanitizeInlineToken(printerMedia.PrinterName)}"
                        : string.Empty;
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "纸张尺寸不可读",
                        "无法获取驱动纸张尺寸",
                        safeMessage,
                        printerLabel,
                        ValidationAlertActionKind.OpenPrinterPreferences,
                        "打开打印首选项",
                        expectedSpecText: expectedSpec,
                        actualSpecText: "驱动当前: 无法读取");
                }

                case LabelCraftErrorCode.PaperSizeMismatch:
                {
                    var expectedSpec = template != null
                        ? $"模板要求: {template.Page.TotalRowWidthMm:F1} × {template.Page.LabelHeightMm:F1} mm"
                        : null;
                    var actualSpec = printerMedia != null && printerMedia.PaperSizeAvailable
                        ? $"驱动当前: {printerMedia.PaperWidthMm:F1} × {printerMedia.PaperHeightMm:F1} mm"
                        : null;
                    var printerLabel = !string.IsNullOrWhiteSpace(printerMedia?.PrinterName)
                        ? $"打印机：{SanitizeInlineToken(printerMedia.PrinterName)}"
                        : string.Empty;
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "纸张尺寸不一致",
                        "驱动纸张尺寸与模板不匹配",
                        safeMessage,
                        printerLabel,
                        ValidationAlertActionKind.OpenPrinterPreferences,
                        "打开打印首选项",
                        expectedSpecText: expectedSpec,
                        actualSpecText: actualSpec);
                }

                case LabelCraftErrorCode.FieldRequiredEmpty:
                case LabelCraftErrorCode.FieldLengthMismatch:
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "字段规则校验",
                        !string.IsNullOrWhiteSpace(resolvedFieldName)
                            ? $"字段「{resolvedFieldName}」输入不符合规则"
                            : "字段输入不符合规则",
                        safeMessage,
                        locationText,
                        ValidationAlertActionKind.LocateInput,
                        "定位到输入项",
                        targetFieldId: targetFieldId,
                        targetFieldName: resolvedFieldName,
                        targetElementId: safeElementId);

                case LabelCraftErrorCode.QuantityInvalid:
                case LabelCraftErrorCode.SerialLimitExceeded:
                case LabelCraftErrorCode.SerialConfirmationRequired:
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "数量与流水号校验",
                        issue.ErrorCode switch
                        {
                            LabelCraftErrorCode.SerialLimitExceeded => "流水号超出设定数字位数上限",
                            LabelCraftErrorCode.SerialConfirmationRequired => "流水号规则已变更，需人工核实起始号",
                            _ => "打印数量或起始号输入无效"
                        },
                        safeMessage,
                        locationText,
                        ValidationAlertActionKind.LocateInput,
                        "定位到输入项",
                        targetFieldId: targetFieldId,
                        targetFieldName: resolvedFieldName,
                        targetElementId: safeElementId);

                case LabelCraftErrorCode.BarcodeDataInvalid:
                case LabelCraftErrorCode.BarcodeTooSmall:
                case LabelCraftErrorCode.TextOverflow:
                case LabelCraftErrorCode.ObjectReferenceInvalid:
                case LabelCraftErrorCode.DataTypeMismatch:
                {
                    var canLocateInput = !string.IsNullOrWhiteSpace(targetFieldId);
                    var title = issue.ErrorCode switch
                    {
                        LabelCraftErrorCode.TextOverflow => "文字自动换行溢出设定区域",
                        LabelCraftErrorCode.BarcodeTooSmall => "条码尺寸不足以清晰输出（暂定工程阈值）",
                        LabelCraftErrorCode.ObjectReferenceInvalid => "对象值引用无效或循环引用",
                        LabelCraftErrorCode.DataTypeMismatch => "子字符串值不符合数据类型",
                        _ => "条码数据不符合目标码制规范"
                    };
                    var category = issue.ErrorCode switch
                    {
                        LabelCraftErrorCode.BarcodeDataInvalid => "条码规范校验",
                        LabelCraftErrorCode.ObjectReferenceInvalid => "数据源配置",
                        LabelCraftErrorCode.DataTypeMismatch => "数据源配置",
                        _ => "内容溢出与清晰度"
                    };
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        category,
                        title,
                        safeMessage,
                        locationText,
                        canLocateInput ? ValidationAlertActionKind.LocateInput : ValidationAlertActionKind.LocateElement,
                        canLocateInput ? "定位到输入项" : "定位到元素",
                        targetFieldId: targetFieldId,
                        targetFieldName: resolvedFieldName,
                        targetElementId: targetElement?.Id ?? safeElementId,
                        accentColorHex: "#D97706",
                        badgeBackgroundHex: "#FEF3C7",
                        badgeForegroundHex: "#B45309");
                }

                case LabelCraftErrorCode.SerialStateWriteFailed:
                {
                    var fileName = SafeFileName(templateFilePath);
                    var fileLocation = !string.IsNullOrWhiteSpace(fileName) ? $"文件：{fileName}" : "模板文件";
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "文件写入保护",
                        "流水号进度无法写入模板文件",
                        safeMessage,
                        fileLocation,
                        ValidationAlertActionKind.RecheckFilePermission,
                        "重新检测文件权限",
                        accentColorHex: "#D97706",
                        badgeBackgroundHex: "#FEF3C7",
                        badgeForegroundHex: "#B45309");
                }

                default:
                    return new ValidationAlertCard(
                        issue.ErrorCode,
                        "前置校验拦截",
                        "当前模板或参数未通过打印前校验",
                        safeMessage,
                        locationText,
                        !string.IsNullOrWhiteSpace(targetElement?.Id ?? safeElementId)
                            ? ValidationAlertActionKind.LocateElement
                            : ValidationAlertActionKind.None,
                        !string.IsNullOrWhiteSpace(targetElement?.Id ?? safeElementId) ? "定位到元素" : string.Empty,
                        targetFieldId: targetFieldId,
                        targetFieldName: resolvedFieldName,
                        targetElementId: targetElement?.Id ?? safeElementId);
            }
        }

        private static void ResolveTargets(
            LabelTemplate? template,
            string? fieldName,
            string? elementId,
            out TemplateField? field,
            out LabelElement? element,
            out int elementIndex)
        {
            field = null;
            element = null;
            elementIndex = -1;

            if (template == null)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(elementId))
            {
                elementIndex = template.Elements.FindIndex(e => string.Equals(e.Id, elementId, StringComparison.Ordinal));
                if (elementIndex >= 0)
                {
                    element = template.Elements[elementIndex];
                }
            }

            if (!string.IsNullOrWhiteSpace(fieldName))
            {
                field = template.Fields.FirstOrDefault(f =>
                    string.Equals(f.DisplayName, fieldName, StringComparison.Ordinal) ||
                    string.Equals(f.Id, fieldName, StringComparison.Ordinal) ||
                    string.Equals(f.SdkFieldName, fieldName, StringComparison.OrdinalIgnoreCase));
            }

            // If element caused overflow/barcode error, also resolve the first manual input field bound to that element
            if (field == null && element != null)
            {
                var segments = element switch
                {
                    TextElement t => t.Segments,
                    BarcodeElement b => b.Segments,
                    _ => null
                };

                if (segments != null)
                {
                    foreach (var seg in segments)
                    {
                        if (seg == null || !seg.IsFieldReference || string.IsNullOrWhiteSpace(seg.Value)) continue;
                        var candidate = template.Fields.FirstOrDefault(f =>
                            string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                        if (candidate != null && candidate.SourceType == FieldSourceType.ManualInput)
                        {
                            field = candidate;
                            break;
                        }
                        if (field == null && candidate != null)
                        {
                            field = candidate;
                        }
                    }
                }
            }
        }

        private static string DescribeElementType(LabelElement element)
        {
            return element switch
            {
                TextElement => "文字",
                BarcodeElement b => $"条码 ({b.Symbology})",
                ImageElement => "图片",
                LineElement => "线条",
                RectElement => "形状",
                _ => "元素"
            };
        }

        private static string SafeFileName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                return Path.GetFileName(path);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string? SanitizeInlineToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (raw.Contains(":\\", StringComparison.Ordinal) ||
                raw.Contains("\\\\", StringComparison.Ordinal) ||
                raw.Contains("   at ", StringComparison.Ordinal) ||
                raw.Contains("Exception:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return raw.Trim();
        }
    }
}
