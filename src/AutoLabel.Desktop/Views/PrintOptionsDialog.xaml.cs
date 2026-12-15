using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutoLabel.Core.Models;
using AutoLabel.Desktop.Services;
using AutoLabel.Printing.Backends;

namespace AutoLabel.Desktop.Views
{
    public partial class PrintOptionsDialog : Window
    {
        private readonly LabelTemplate _template;
        private readonly IPrintBackend _backend;
        private readonly Action<string>? _openPrinterPreferences;
        private readonly Func<IEnumerable<string>>? _installedPrintersProvider;

        public string SelectedPrinter { get; private set; } = string.Empty;
        public int SelectedCopies { get; private set; } = 1;

        public PrintOptionsDialog(
            LabelTemplate template,
            IEnumerable<string> installedPrinters,
            string? currentPrinter,
            int initialCopies,
            bool isUnsavedDraft,
            IPrintBackend backend,
            Action<string>? openPrinterPreferences = null,
            Func<IEnumerable<string>>? installedPrintersProvider = null)
        {
            InitializeComponent();
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _openPrinterPreferences = openPrinterPreferences;
            _installedPrintersProvider = installedPrintersProvider;

            var page = _template.Page;
            var totalW = page.TotalRowWidthMm;
            TemplateInfoText.Text = $"{(string.IsNullOrWhiteSpace(_template.Name) ? "未命名模板" : _template.Name)} · 整排 {totalW:0.#}×{page.LabelHeightMm:0.#} mm（{page.Columns} 列）";
            DraftNoticeBanner.Visibility = isUnsavedDraft ? Visibility.Visible : Visibility.Collapsed;
            DialogCopiesBox.Text = Math.Max(1, initialCopies).ToString(CultureInfo.InvariantCulture);

            PopulatePrinters(installedPrinters, currentPrinter);
            RefreshSelectedPrinterStatus();
        }

        private void PopulatePrinters(IEnumerable<string>? printers, string? preferredPrinter)
        {
            var list = (printers ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            DialogPrinterCombo.Items.Clear();
            foreach (var p in list)
            {
                DialogPrinterCombo.Items.Add(p);
            }

            if (!string.IsNullOrWhiteSpace(preferredPrinter) &&
                list.Any(p => string.Equals(p, preferredPrinter, StringComparison.OrdinalIgnoreCase)))
            {
                DialogPrinterCombo.SelectedItem = list.First(p => string.Equals(p, preferredPrinter, StringComparison.OrdinalIgnoreCase));
            }
            else if (DialogPrinterCombo.Items.Count > 0)
            {
                DialogPrinterCombo.SelectedIndex = 0;
            }
        }

        private void OnDialogPrinterChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshSelectedPrinterStatus();
        }

        private void OnRefreshStatusClick(object sender, RoutedEventArgs e)
        {
            if (_installedPrintersProvider != null)
            {
                var current = DialogPrinterCombo.SelectedItem as string;
                PopulatePrinters(_installedPrintersProvider(), current);
            }
            RefreshSelectedPrinterStatus();
        }

        private void OnOpenPreferencesClick(object sender, RoutedEventArgs e)
        {
            var printer = DialogPrinterCombo.SelectedItem as string ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(printer))
            {
                _openPrinterPreferences?.Invoke(printer);
            }
        }

        private void RefreshSelectedPrinterStatus()
        {
            var printerName = DialogPrinterCombo.SelectedItem as string;
            OpenPreferencesBtn.IsEnabled = !string.IsNullOrWhiteSpace(printerName);
            if (string.IsNullOrWhiteSpace(printerName))
            {
                DialogPrinterStatusText.Text = DialogPrinterCombo.Items.Count == 0
                    ? "⚠ 未检测到可用本机打印机，请先安装打印机驱动。"
                    : "请选择目标打印机";
                DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                return;
            }

            var status = _backend.QueryPrinterStatus(printerName);
            var media = _backend.QueryPrinterMedia(printerName);
            if (!media.IsAvailable)
            {
                DialogPrinterStatusText.Text = $"⚠ 打印机不可用（{status.StatusText}），请重新选择本机打印机。";
                DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                return;
            }

            var paperCheck = PageSetupService.EvaluateDriverPaperMatch(_template.Page, media);
            var hasPaperWarning = paperCheck.State == DriverPaperCheckState.PaperSizeUnavailable ||
                                  paperCheck.State == DriverPaperCheckState.PaperSizeMismatch;
            DialogPrinterStatusText.Text = paperCheck.State switch
            {
                DriverPaperCheckState.PaperSizeUnavailable =>
                    $"状态：{status.StatusText} · ⚠ 无法获取驱动纸张尺寸（仅提示，不阻止打印）",
                DriverPaperCheckState.PaperSizeMismatch =>
                    $"状态：{status.StatusText} · ⚠ 驱动纸张 {media.PaperWidthMm:0.#}×{media.PaperHeightMm:0.#} mm 与模板整排 {paperCheck.ExpectedTotalRowWidthMm:0.#}×{paperCheck.ExpectedHeightMm:0.#} mm 不一致（仅提示，不阻止打印）",
                _ =>
                    $"状态：{status.StatusText} · 驱动纸张：{media.PaperWidthMm:0.#}×{media.PaperHeightMm:0.#} mm ({media.DpiX} dpi) · 已核对"
            };

            DialogPrinterStatusText.Foreground = (status.HasError || status.IsOutOfPaper || !status.IsOnline || hasPaperWarning)
                ? new SolidColorBrush(Color.FromRgb(180, 83, 9))
                : new SolidColorBrush(Color.FromRgb(21, 128, 61));
        }

        internal bool TryConfirmSelectionForTest() => TryConfirmSelection();

        private bool TryConfirmSelection()
        {
            ValidationErrorText.Visibility = Visibility.Collapsed;

            var printer = DialogPrinterCombo.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(printer))
            {
                ValidationErrorText.Text = "请先选择一台本机打印机。";
                ValidationErrorText.Visibility = Visibility.Visible;
                return false;
            }

            if (!int.TryParse((DialogCopiesBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies) ||
                copies <= 0)
            {
                ValidationErrorText.Text = "打印份数必须为大于 0 的整数。";
                ValidationErrorText.Visibility = Visibility.Visible;
                return false;
            }

            SelectedPrinter = printer;
            SelectedCopies = copies;
            return true;
        }

        private void OnConfirmPrintClick(object sender, RoutedEventArgs e)
        {
            if (!TryConfirmSelection()) return;
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
