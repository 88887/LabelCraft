using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AutoLabel.Core.Models;
using AutoLabel.Core.Validation;
using AutoLabel.Desktop.Services;

namespace AutoLabel.Desktop.Views
{
    public partial class PageSetupDialog : Window
    {
        private readonly Func<PrinterMediaInfo>? _queryDriverMedia;
        private readonly Action? _openPrinterPreferencesAction;
        private readonly bool _suppressModalDialogs;
        private bool _isInitializing;

        public PageSetup ResultPage { get; private set; }
        public PrintOffset ResultOffset { get; private set; }
        internal DriverPaperCheckResult? LastDriverCheck { get; private set; }
        internal string ValidationErrorMessage { get; private set; } = string.Empty;

        public PageSetupDialog(PageSetup page, PrintOffset offset)
            : this(page, offset, null, null, null, suppressModalDialogs: false)
        {
        }

        public PageSetupDialog(
            PageSetup page,
            PrintOffset offset,
            string? templateName,
            Func<PrinterMediaInfo>? queryDriverMedia = null,
            Action? openPrinterPreferencesAction = null,
            bool suppressModalDialogs = false)
        {
            InitializeComponent();

            _queryDriverMedia = queryDriverMedia;
            _openPrinterPreferencesAction = openPrinterPreferencesAction;
            _suppressModalDialogs = suppressModalDialogs;

            ResultPage = new PageSetup
            {
                LabelWidthMm = page.LabelWidthMm,
                LabelHeightMm = page.LabelHeightMm,
                Columns = page.Columns,
                ColumnGapMm = page.ColumnGapMm,
                RowGapMm = page.RowGapMm
            };
            ResultOffset = new PrintOffset
            {
                OffsetXMm = offset.OffsetXMm,
                OffsetYMm = offset.OffsetYMm
            };

            TemplateSubtitleText.Text = string.IsNullOrWhiteSpace(templateName)
                ? string.Empty
                : $"— {templateName}";

            _isInitializing = true;
            try
            {
                WidthBox.Text = FormatPreciseMm(page.LabelWidthMm);
                HeightBox.Text = FormatPreciseMm(page.LabelHeightMm);
                ColumnsBox.Text = page.Columns.ToString(CultureInfo.InvariantCulture);
                ColGapBox.Text = FormatPreciseMm(page.ColumnGapMm);
                RowGapBox.Text = FormatPreciseMm(page.RowGapMm);
                OffsetXBox.Text = FormatSignedMm(offset.OffsetXMm);
                OffsetYBox.Text = FormatSignedMm(offset.OffsetYMm);
            }
            finally
            {
                _isInitializing = false;
            }

            RefreshLivePreviewAndDriverCheck();
        }

        private static string FormatPreciseMm(double value)
        {
            var normalized = Math.Abs(value) < 5e-7 ? 0.0 : value;
            return normalized.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string FormatSignedMm(double value)
        {
            if (Math.Abs(value) < 5e-7)
            {
                return "0";
            }

            return value > 0
                ? "+" + value.ToString("0.######", CultureInfo.InvariantCulture)
                : value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private void OnPresetClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                var parts = tag.Split(',');
                if (parts.Length == 2)
                {
                    WidthBox.Text = parts[0];
                    HeightBox.Text = parts[1];
                }
            }
        }

        private void OnColumnsStepClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string deltaStr ||
                !int.TryParse(deltaStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delta))
            {
                return;
            }

            var current = int.TryParse(ColumnsBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 1;
            var next = Math.Max(1, current + delta);
            ColumnsBox.Text = next.ToString(CultureInfo.InvariantCulture);
        }

        private void OnOffsetStepClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string tag)
            {
                return;
            }

            var parts = tag.Split(',');
            if (parts.Length != 2 ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var delta))
            {
                return;
            }

            var targetBox = string.Equals(parts[0], "X", StringComparison.OrdinalIgnoreCase)
                ? OffsetXBox
                : OffsetYBox;
            var current = double.TryParse(targetBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
                ? parsed
                : 0.0;
            var next = Math.Round(current + delta, 2, MidpointRounding.AwayFromZero);
            targetBox.Text = FormatSignedMm(next);
        }

        private void OnAnyInputChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnSchematicSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isInitializing) return;
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnRefreshDriverClick(object sender, RoutedEventArgs e)
        {
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnOpenDriverPrefsClick(object sender, RoutedEventArgs e)
        {
            InvokeOpenDriverPreferences();
        }

        internal void InvokeOpenDriverPreferencesForTest() => InvokeOpenDriverPreferences();

        private void InvokeOpenDriverPreferences()
        {
            _openPrinterPreferencesAction?.Invoke();
            RefreshLivePreviewAndDriverCheck();
        }

        private void RefreshLivePreviewAndDriverCheck()
        {
            var validation = PageSetupService.ValidateAndParse(
                WidthBox.Text,
                HeightBox.Text,
                ColumnsBox.Text,
                ColGapBox.Text,
                RowGapBox.Text,
                OffsetXBox.Text,
                OffsetYBox.Text);

            if (!validation.IsValid || validation.Page == null || validation.Offset == null)
            {
                TotalRowWidthText.Text = "⚠ 参数无效：请检查单张宽高（>0）、列数（≥1）、间距（≥0）与偏移数值";
                SchematicRowHeaderText.Text = "参数无效";
                SchematicOffsetSummaryText.Text = string.Empty;
                SchematicCanvas.Children.Clear();
                UpdatePresetHighlight(null);
                ClearDriverPaperCheckForInvalidInput(validation.ErrorMessage);
                return;
            }

            ClearInlineError();
            var page = validation.Page;
            var offset = validation.Offset;

            TotalRowWidthText.Text = $"整排纸张尺寸 = {page.TotalRowWidthMm:0.##} mm × {page.LabelHeightMm:0.##} mm（{page.Columns} 列 · 列间距 {page.ColumnGapMm:0.##} mm）";
            UpdatePresetHighlight(page);
            UpdateDriverPaperCheck(page);
            RenderSchematic(page, offset);
        }

        private void UpdatePresetHighlight(PageSetup? page)
        {
            HighlightPresetButton(Preset40x30Btn, page != null && IsNear(page.LabelWidthMm, 40) && IsNear(page.LabelHeightMm, 30));
            HighlightPresetButton(Preset60x40Btn, page != null && IsNear(page.LabelWidthMm, 60) && IsNear(page.LabelHeightMm, 40));
            HighlightPresetButton(Preset80x50Btn, page != null && IsNear(page.LabelWidthMm, 80) && IsNear(page.LabelHeightMm, 50));
            HighlightPresetButton(Preset100x60Btn, page != null && IsNear(page.LabelWidthMm, 100) && IsNear(page.LabelHeightMm, 60));
        }

        private static bool IsNear(double a, double b) => Math.Abs(a - b) < 0.01;

        private static void HighlightPresetButton(Button btn, bool active)
        {
            if (btn == null) return;
            btn.BorderBrush = active
                ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                : new SolidColorBrush(Color.FromRgb(203, 213, 225));
            btn.Background = active
                ? new SolidColorBrush(Color.FromRgb(239, 246, 255))
                : Brushes.White;
            btn.Foreground = active
                ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                : new SolidColorBrush(Color.FromRgb(15, 23, 42));
        }

        private void ClearDriverPaperCheckForInvalidInput(string? reason)
        {
            LastDriverCheck = null;
            DriverPrinterHeaderText.Text = "等待有效页面参数";
            DriverPaperStatusText.Text = string.IsNullOrWhiteSpace(reason)
                ? "页面参数无效，修正后将重新核对驱动纸张尺寸"
                : $"页面参数无效（{reason}），修正后将重新核对驱动纸张尺寸";
            DriverPaperGuidanceText.Text = "请先修正无效的单张尺寸、列数、间距或偏移数值。";
            DriverPaperStatusBorder.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235));
            DriverPaperStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
            DriverPaperStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
        }

        private void UpdateDriverPaperCheck(PageSetup page)
        {
            var media = _queryDriverMedia != null ? _queryDriverMedia() : null;
            var check = PageSetupService.EvaluateDriverPaperMatch(page, media);
            LastDriverCheck = check;

            DriverPrinterHeaderText.Text = check.PrinterHeaderText;
            DriverPaperStatusText.Text = check.StatusText;
            DriverPaperGuidanceText.Text = check.GuidanceText;

            switch (check.State)
            {
                case DriverPaperCheckState.Matched:
                    DriverPaperStatusBorder.Background = new SolidColorBrush(Color.FromRgb(240, 253, 244));
                    DriverPaperStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(134, 239, 172));
                    DriverPaperStatusText.Foreground = new SolidColorBrush(Color.FromRgb(21, 128, 61));
                    break;
                case DriverPaperCheckState.PaperSizeMismatch:
                case DriverPaperCheckState.PaperSizeUnavailable:
                case DriverPaperCheckState.PrinterUnavailable:
                    DriverPaperStatusBorder.Background = new SolidColorBrush(Color.FromRgb(254, 242, 242));
                    DriverPaperStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                    DriverPaperStatusText.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                    break;
                default:
                    DriverPaperStatusBorder.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235));
                    DriverPaperStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                    DriverPaperStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                    break;
            }
        }

        private void RenderSchematic(PageSetup page, PrintOffset offset)
        {
            var colCapNote = page.Columns > 6 ? $"（仅示意前 6 列，共 {page.Columns} 列）" : string.Empty;
            SchematicRowHeaderText.Text = $"整排宽 {page.TotalRowWidthMm:0.##} mm × 高 {page.LabelHeightMm:0.##} mm{colCapNote}";
            SchematicOffsetSummaryText.Text = PageSetupService.FormatOffsetDirectionSummary(offset).Replace("\n", " · ");

            SchematicCanvas.Children.Clear();
            var canvasW = SchematicCanvas.ActualWidth > 40 ? SchematicCanvas.ActualWidth : 280;
            var canvasH = SchematicCanvas.ActualHeight > 40 ? SchematicCanvas.ActualHeight : 220;

            var pad = 20.0;
            var availW = Math.Max(40, canvasW - pad * 2);
            var availH = Math.Max(40, canvasH - pad * 2);

            var scale = Math.Min(availW / page.TotalRowWidthMm, availH / page.LabelHeightMm);
            var totalDrawW = page.TotalRowWidthMm * scale;
            var totalDrawH = page.LabelHeightMm * scale;
            var originX = (canvasW - totalDrawW) / 2.0;
            var originY = (canvasH - totalDrawH) / 2.0;

            // Backing strip
            var strip = new Rectangle
            {
                Width = totalDrawW + 12,
                Height = totalDrawH + 12,
                RadiusX = 4,
                RadiusY = 4,
                Fill = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                Stroke = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                StrokeThickness = 1
            };
            Canvas.SetLeft(strip, originX - 6);
            Canvas.SetTop(strip, originY - 6);
            SchematicCanvas.Children.Add(strip);

            var visibleCols = Math.Min(page.Columns, 6);
            var dxVisual = Math.Max(-8, Math.Min(8, offset.OffsetXMm * scale));
            var dyVisual = Math.Max(-8, Math.Min(8, offset.OffsetYMm * scale));

            for (var c = 0; c < visibleCols; c++)
            {
                var colX = originX + (c * (page.LabelWidthMm + page.ColumnGapMm) * scale);
                var labelW = Math.Max(4, page.LabelWidthMm * scale);
                var labelH = Math.Max(4, page.LabelHeightMm * scale);

                var labelRect = new Rectangle
                {
                    Width = labelW,
                    Height = labelH,
                    Fill = Brushes.White,
                    Stroke = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    StrokeThickness = 1
                };
                Canvas.SetLeft(labelRect, colX);
                Canvas.SetTop(labelRect, originY);
                SchematicCanvas.Children.Add(labelRect);

                // Dashed shifted printable content preview
                var innerInset = Math.Min(5, Math.Min(labelW, labelH) * 0.15);
                var innerRect = new Rectangle
                {
                    Width = Math.Max(2, labelW - innerInset * 2),
                    Height = Math.Max(2, labelH - innerInset * 2),
                    Stroke = new SolidColorBrush(Color.FromRgb(0, 102, 204)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 2 },
                    Fill = Brushes.Transparent
                };
                Canvas.SetLeft(innerRect, colX + innerInset + dxVisual);
                Canvas.SetTop(innerRect, originY + innerInset + dyVisual);
                SchematicCanvas.Children.Add(innerRect);
            }
        }

        private void ShowInlineError(string message)
        {
            ValidationErrorMessage = message;
            ValidationErrorText.Text = message;
            ValidationErrorBorder.Visibility = Visibility.Visible;
        }

        private void ClearInlineError()
        {
            ValidationErrorMessage = string.Empty;
            ValidationErrorText.Text = string.Empty;
            ValidationErrorBorder.Visibility = Visibility.Collapsed;
        }

        internal bool TryCommitChangesForTest() => TryCommitChanges(closeDialog: false);

        private bool TryCommitChanges(bool closeDialog)
        {
            var validation = PageSetupService.ValidateAndParse(
                WidthBox.Text,
                HeightBox.Text,
                ColumnsBox.Text,
                ColGapBox.Text,
                RowGapBox.Text,
                OffsetXBox.Text,
                OffsetYBox.Text);

            if (!validation.IsValid || validation.Page == null || validation.Offset == null)
            {
                var message = validation.ErrorMessage ?? "请填写有效的正数尺寸、列数（≥1）、非负间距和毫米偏移量。";
                ShowInlineError(message);
                if (!_suppressModalDialogs && closeDialog)
                {
                    MessageBox.Show(this, message, "参数无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                return false;
            }

            ClearInlineError();
            ResultPage = validation.Page;
            ResultOffset = validation.Offset;
            if (closeDialog)
            {
                DialogResult = true;
            }

            return true;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            TryCommitChanges(closeDialog: true);
        }
    }
}
