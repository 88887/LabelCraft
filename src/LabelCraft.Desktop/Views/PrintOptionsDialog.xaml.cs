using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;

namespace LabelCraft.Desktop.Views
{
    public partial class PrintOptionsDialog : Window
    {
        private readonly LabelTemplate _template;
        private readonly IPrintBackend _backend;
        private readonly Action<string>? _openPrinterPreferences;
        private readonly Func<IEnumerable<string>>? _installedPrintersProvider;

        private bool _isPopulatingPrinters;
        private bool _isPrinterDropDownOpen;
        private bool _isClosed;
        private int _statusRefreshVersion;
        private int _listRefreshVersion;
        private CancellationTokenSource? _statusRefreshCts;
        private CancellationTokenSource? _listRefreshCts;
        private List<string>? _pendingPrinterList;

        public string SelectedPrinter { get; private set; } = string.Empty;
        public int SelectedCopies { get; private set; } = 1;
        public IReadOnlyList<string> LatestPrinters { get; private set; } = Array.Empty<string>();
        public bool HasRefreshedPrinters { get; private set; }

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
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            LocalizationService.AttachAutoTranslateTextBlock(TemplateInfoText);
            LocalizationService.AttachAutoTranslateTextBlock(DialogPrinterStatusText);
            LocalizationService.AttachAutoTranslateTextBlock(ValidationErrorText);
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _openPrinterPreferences = openPrinterPreferences;
            _installedPrintersProvider = installedPrintersProvider;

            var page = _template.Page;
            var totalW = page.TotalRowWidthMm;
            var displayName = LocalizationService.TranslateRuntimeText(string.IsNullOrWhiteSpace(_template.Name) ? "未命名模板" : _template.Name);
            TemplateInfoText.Text = LocalizationService.TranslateRuntimeText($"{displayName} · 整排 {totalW:0.#}×{page.LabelHeightMm:0.#} mm（{page.Columns} 列）");
            DraftNoticeBanner.Visibility = isUnsavedDraft ? Visibility.Visible : Visibility.Collapsed;
            DialogCopiesBox.Text = Math.Max(1, initialCopies).ToString(CultureInfo.InvariantCulture);

            PopulatePrinters(installedPrinters, currentPrinter);
            UpdateInitialStatusPlaceholder();

            DialogPrinterCombo.DropDownOpened += OnDialogPrinterDropDownOpened;
            DialogPrinterCombo.DropDownClosed += OnDialogPrinterDropDownClosed;
            Loaded += OnDialogLoaded;
            Closed += OnDialogClosed;
        }

        private static List<string> NormalizePrinters(IEnumerable<string>? printers)
        {
            return (printers ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void PopulatePrinters(IEnumerable<string>? printers, string? preferredPrinter)
        {
            var list = NormalizePrinters(printers);
            LatestPrinters = list;

            _isPopulatingPrinters = true;
            try
            {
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
                else
                {
                    DialogPrinterCombo.SelectedIndex = -1;
                }
            }
            finally
            {
                _isPopulatingPrinters = false;
            }
        }

        private void UpdateInitialStatusPlaceholder()
        {
            var printerName = DialogPrinterCombo.SelectedItem as string;
            OpenPreferencesBtn.IsEnabled = !string.IsNullOrWhiteSpace(printerName);

            if (!string.IsNullOrWhiteSpace(printerName))
            {
                DialogPrinterStatusText.Text = LocalizationService.TranslateRuntimeText("正在检测打印机状态...");
                DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
            }
            else if (_installedPrintersProvider != null)
            {
                DialogPrinterStatusText.Text = LocalizationService.TranslateRuntimeText("正在检测本机打印机...");
                DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
            }
            else
            {
                ShowNoPrinterSelectedStatus();
            }
        }

        private void ShowNoPrinterSelectedStatus()
        {
            DialogPrinterStatusText.Text = DialogPrinterCombo.Items.Count == 0
                ? "⚠ 未检测到可用本机打印机，请先安装打印机驱动。"
                : "请选择目标打印机";
            DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
        }

        private void OnDialogLoaded(object sender, RoutedEventArgs e)
        {
            _ = RefreshSelectedPrinterStatusAsync();
            if (_installedPrintersProvider != null)
            {
                _ = RefreshPrinterListAsync();
            }
        }

        private void OnDialogClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            _pendingPrinterList = null;
            Interlocked.Increment(ref _statusRefreshVersion);
            Interlocked.Increment(ref _listRefreshVersion);
            CancelAndDisposeCts(ref _statusRefreshCts);
            CancelAndDisposeCts(ref _listRefreshCts);
        }

        private static void CancelAndDisposeCts(ref CancellationTokenSource? field)
        {
            var cts = field;
            field = null;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ignore already-disposed token source.
                }
                finally
                {
                    cts.Dispose();
                }
            }
        }

        private void OnDialogPrinterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isPopulatingPrinters || _isClosed) return;
            // Only cancel and restart status query; never cancel an in-flight printer list refresh.
            _ = RefreshSelectedPrinterStatusAsync();
        }

        private void OnDialogPrinterDropDownOpened(object? sender, EventArgs e)
        {
            _isPrinterDropDownOpen = true;
        }

        private void OnDialogPrinterDropDownClosed(object? sender, EventArgs e)
        {
            _isPrinterDropDownOpen = false;
            if (_isClosed) return;
            ApplyPendingPrinterListIfReady();
        }

        private void OnRefreshStatusClick(object sender, RoutedEventArgs e)
        {
            if (_isClosed) return;
            _ = RefreshSelectedPrinterStatusAsync();
            if (_installedPrintersProvider != null)
            {
                _ = RefreshPrinterListAsync();
            }
        }

        private void OnOpenPreferencesClick(object sender, RoutedEventArgs e)
        {
            var printer = DialogPrinterCombo.SelectedItem as string ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(printer))
            {
                _openPrinterPreferences?.Invoke(printer);
            }
        }

        internal Task RefreshSelectedPrinterStatusForTestAsync(bool refreshPrinterList = false)
        {
            if (!refreshPrinterList || _installedPrintersProvider == null)
            {
                return RefreshSelectedPrinterStatusAsync();
            }

            return Task.WhenAll(RefreshPrinterListAsync(), RefreshSelectedPrinterStatusAsync());
        }

        internal Task RefreshPrinterListForTestAsync() => RefreshPrinterListAsync();

        internal void SetPrinterDropDownOpenForTest(bool isOpen)
        {
            _isPrinterDropDownOpen = isOpen;
            if (!isOpen && !_isClosed)
            {
                ApplyPendingPrinterListIfReady();
            }
        }

        private async Task RefreshPrinterListAsync()
        {
            if (_isClosed || _installedPrintersProvider == null) return;

            var version = Interlocked.Increment(ref _listRefreshVersion);
            CancelAndDisposeCts(ref _listRefreshCts);

            var cts = new CancellationTokenSource();
            _listRefreshCts = cts;
            var ct = cts.Token;

            if (string.IsNullOrWhiteSpace(DialogPrinterCombo.SelectedItem as string))
            {
                DialogPrinterStatusText.Text = LocalizationService.TranslateRuntimeText("正在检测本机打印机...");
                DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
            }

            try
            {
                var provider = _installedPrintersProvider;
                var freshPrinters = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    return NormalizePrinters(provider());
                }, ct);

                if (_isClosed || ct.IsCancellationRequested || version != _listRefreshVersion)
                {
                    return;
                }

                HasRefreshedPrinters = true;
                LatestPrinters = freshPrinters;

                if (DialogPrinterCombo.IsDropDownOpen || _isPrinterDropDownOpen)
                {
                    _pendingPrinterList = freshPrinters;
                    return;
                }

                _pendingPrinterList = null;
                ApplyPrinterListToCombo(freshPrinters);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer list refresh or dialog closure.
            }
            catch
            {
                if (_isClosed || ct.IsCancellationRequested || version != _listRefreshVersion)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(DialogPrinterCombo.SelectedItem as string))
                {
                    DialogPrinterStatusText.Text = "⚠ 无法获取本机打印机列表，请点击“刷新状态”重试。";
                    DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                }
            }
        }

        private void ApplyPendingPrinterListIfReady()
        {
            if (_isClosed || DialogPrinterCombo.IsDropDownOpen || _isPrinterDropDownOpen || _pendingPrinterList == null)
            {
                return;
            }

            var pending = _pendingPrinterList;
            _pendingPrinterList = null;
            ApplyPrinterListToCombo(pending);
        }

        private void ApplyPrinterListToCombo(List<string> freshPrinters)
        {
            var previousSelection = DialogPrinterCombo.SelectedItem as string;
            var existing = DialogPrinterCombo.Items.Cast<object>()
                .Select(item => item?.ToString() ?? string.Empty)
                .ToList();
            var listChanged = existing.Count != freshPrinters.Count ||
                              !existing.SequenceEqual(freshPrinters, StringComparer.OrdinalIgnoreCase);

            if (listChanged)
            {
                PopulatePrinters(freshPrinters, previousSelection);
            }

            var newSelection = DialogPrinterCombo.SelectedItem as string;
            OpenPreferencesBtn.IsEnabled = !string.IsNullOrWhiteSpace(newSelection);

            if (string.IsNullOrWhiteSpace(newSelection))
            {
                // Cancel any stale status query for a removed printer and show empty state.
                Interlocked.Increment(ref _statusRefreshVersion);
                CancelAndDisposeCts(ref _statusRefreshCts);
                ShowNoPrinterSelectedStatus();
            }
            else if (!string.Equals(previousSelection, newSelection, StringComparison.OrdinalIgnoreCase))
            {
                _ = RefreshSelectedPrinterStatusAsync();
            }
        }

        private async Task RefreshSelectedPrinterStatusAsync()
        {
            if (_isClosed) return;

            var version = Interlocked.Increment(ref _statusRefreshVersion);
            CancelAndDisposeCts(ref _statusRefreshCts);

            var cts = new CancellationTokenSource();
            _statusRefreshCts = cts;
            var ct = cts.Token;

            var printerName = DialogPrinterCombo.SelectedItem as string;
            OpenPreferencesBtn.IsEnabled = !string.IsNullOrWhiteSpace(printerName);

            if (string.IsNullOrWhiteSpace(printerName))
            {
                if (_installedPrintersProvider != null && !HasRefreshedPrinters)
                {
                    DialogPrinterStatusText.Text = LocalizationService.TranslateRuntimeText("正在检测本机打印机...");
                    DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                }
                else
                {
                    ShowNoPrinterSelectedStatus();
                }
                return;
            }

            DialogPrinterStatusText.Text = LocalizationService.TranslateRuntimeText("正在检测打印机状态...");
            DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));

            try
            {
                var targetPrinter = printerName;
                var (status, media) = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var queriedStatus = _backend.QueryPrinterStatus(targetPrinter);
                    ct.ThrowIfCancellationRequested();
                    var queriedMedia = _backend.QueryPrinterMedia(targetPrinter);
                    return (queriedStatus, queriedMedia);
                }, ct);

                if (_isClosed || ct.IsCancellationRequested || version != _statusRefreshVersion)
                {
                    return;
                }

                if (!string.Equals(DialogPrinterCombo.SelectedItem as string, targetPrinter, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                ApplyPrinterStatusResult(status, media);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer refresh or dialog closure.
            }
            catch
            {
                if (_isClosed || ct.IsCancellationRequested || version != _statusRefreshVersion)
                {
                    return;
                }

                DialogPrinterStatusText.Text = "⚠ 无法读取打印机状态，请点击“刷新状态”重试。";
                DialogPrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
            }
        }

        private void ApplyPrinterStatusResult(PrinterStatusInfo status, PrinterMediaInfo media)
        {
            var paperCheck = PageSetupService.EvaluateDriverPaperMatch(_template.Page, media);
            var (text, level) = PageSetupService.FormatCompactPrinterStatus(
                status,
                media,
                paperCheck,
                includeMatchedSuffix: true);

            DialogPrinterStatusText.Text = text;
            DialogPrinterStatusText.Foreground = level switch
            {
                DriverPaperVisualLevel.Error => new SolidColorBrush(Color.FromRgb(220, 38, 38)),
                DriverPaperVisualLevel.Warning => new SolidColorBrush(Color.FromRgb(180, 83, 9)),
                DriverPaperVisualLevel.Info => new SolidColorBrush(Color.FromRgb(29, 78, 216)),
                _ => new SolidColorBrush(Color.FromRgb(21, 128, 61))
            };
        }

        internal bool TryConfirmSelectionForTest() => TryConfirmSelection();

        private bool TryConfirmSelection()
        {
            ValidationErrorText.Visibility = Visibility.Collapsed;

            var printer = DialogPrinterCombo.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(printer))
            {
                ValidationErrorText.Text = LocalizationService.TranslateRuntimeText("请先选择一台本机打印机。");
                ValidationErrorText.Visibility = Visibility.Visible;
                return false;
            }

            if (!int.TryParse((DialogCopiesBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies) ||
                copies <= 0)
            {
                ValidationErrorText.Text = LocalizationService.TranslateRuntimeText("打印份数必须为大于 0 的整数。");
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
