using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;

namespace LabelCraft.Desktop.Views
{
    public partial class ValidationAlertWindow : Window
    {
        private readonly Action? _onOpenPrinterPreferences;
        private readonly Func<FileWriteCheckResult>? _onRecheckFilePermission;

        public ValidationAlertSummary Summary { get; }
        public ValidationAlertDialogAction RequestedAction { get; private set; } = ValidationAlertDialogAction.BackToEdit;
        public ValidationAlertCard? SelectedTargetCard { get; private set; }

        public ValidationAlertWindow(IReadOnlyList<ValidationIssue> issues)
            : this(ValidationAlertService.BuildSummary(issues), null, null)
        {
        }

        public ValidationAlertWindow(
            ValidationAlertSummary summary,
            Action? onOpenPrinterPreferences = null,
            Func<FileWriteCheckResult>? onRecheckFilePermission = null)
        {
            InitializeComponent();
            LocalizationService.AttachWindow(this);
            Summary = summary ?? throw new ArgumentNullException(nameof(summary));
            _onOpenPrinterPreferences = onOpenPrinterPreferences;
            _onRecheckFilePermission = onRecheckFilePermission;

            HeaderTitleText.Text = Summary.HeaderTitle;
            HeaderSubtitleText.Text = Summary.HeaderSubtitle;
            IssuesList.ItemsSource = Summary.Cards;
        }

        internal void InvokeCardActionForTest(ValidationAlertCard card)
            => ExecuteCardAction(card);

        private void OnCardActionClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is ValidationAlertCard card)
            {
                ExecuteCardAction(card);
            }
        }

        private void ExecuteCardAction(ValidationAlertCard card)
        {
            if (card == null) return;

            switch (card.ActionKind)
            {
                case ValidationAlertActionKind.ShowFontGuide:
                    card.InlineFeedbackText = LocalizationService.TranslateRuntimeText(
                        "字体安装指引：请获取对应 TTF/OTF 字体文件，右键选择「为所有用户安装」（或拖入 Windows 控制面板 → 字体），安装完成后点击下方「重新校验并打印」。");
                    break;

                case ValidationAlertActionKind.OpenPrinterPreferences:
                    if (_onOpenPrinterPreferences != null)
                    {
                        _onOpenPrinterPreferences();
                        card.InlineFeedbackText = LocalizationService.TranslateRuntimeText("已尝试打开所选打印机首选项；调整纸张尺寸并保存后，请点击「重新校验并打印」。");
                    }
                    else
                    {
                        card.InlineFeedbackText = LocalizationService.TranslateRuntimeText("请先在主界面选择本机可用打印机，并在 Windows 打印首选项中核对纸张尺寸。");
                    }
                    break;

                case ValidationAlertActionKind.RecheckFilePermission:
                    if (_onRecheckFilePermission != null)
                    {
                        var check = _onRecheckFilePermission();
                        card.InlineFeedbackText = LocalizationService.TranslateRuntimeText(check.StatusMessage);
                    }
                    else
                    {
                        card.InlineFeedbackText = LocalizationService.TranslateRuntimeText("请取消模板文件的只读属性或恢复共享目录连接后，点击「重新校验并打印」。");
                    }
                    break;

                case ValidationAlertActionKind.LocateInput:
                case ValidationAlertActionKind.LocateElement:
                    SelectedTargetCard = card;
                    RequestedAction = ValidationAlertDialogAction.LocateTarget;
                    TryCloseDialog(true);
                    break;
            }
        }

        private void OnBackToEditClick(object sender, RoutedEventArgs e)
        {
            RequestedAction = ValidationAlertDialogAction.BackToEdit;
            TryCloseDialog(false);
        }

        private void OnRevalidateAndPrintClick(object sender, RoutedEventArgs e)
        {
            RequestedAction = ValidationAlertDialogAction.RevalidateAndPrint;
            TryCloseDialog(true);
        }

        private void TryCloseDialog(bool dialogResult)
        {
            try
            {
                DialogResult = dialogResult;
            }
            catch (InvalidOperationException)
            {
                // Window was not opened via ShowDialog() (e.g., direct STA unit test)
            }
        }
    }
}
