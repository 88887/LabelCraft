using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Models;
using AutoLabel.Desktop.Services;
using AutoLabel.Rendering;
using SkiaSharp;

namespace AutoLabel.Desktop.Views
{
    public partial class SerialPreviewWindow : Window
    {
        private readonly LabelTemplate _template;
        private readonly IReadOnlyDictionary<string, byte[]> _assets;
        private readonly ILabelRenderer _renderer;
        private readonly SerialPreviewController _controller;

        private IReadOnlyList<string> _currentFieldLines = Array.Empty<string>();
        private IReadOnlyList<string> _currentBarcodeLines = Array.Empty<string>();

        internal int CurrentIndex => _controller.CurrentIndex;
        internal IReadOnlyList<string> CurrentFieldDisplayLines => _currentFieldLines;
        internal IReadOnlyList<string> CurrentBarcodeDisplayLines => _currentBarcodeLines;

        public SerialPreviewWindow(
            LabelTemplate template,
            IReadOnlyList<ExpandedLabelData>? labels,
            IReadOnlyDictionary<string, byte[]>? assets,
            ILabelRenderer renderer)
        {
            InitializeComponent();
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _assets = assets ?? new Dictionary<string, byte[]>(StringComparer.Ordinal);
            _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
            _controller = new SerialPreviewController(_template, labels);

            SpecBadgeText.Text = $"标签规格：{_template.Page.LabelWidthMm:0.0} × {_template.Page.LabelHeightMm:0.0} mm";
            SummaryText.Text = _controller.HasLabels
                ? $"本次共 {_controller.TotalCount} 张标签（预览不推进模板流水号进度）"
                : "本次共 0 张标签（当前预览范围为空，未修改模板进度）";

            var rangeText = _controller.SerialRangeDisplay;
            SerialRangeText.Text = rangeText;
            SerialRangeBadge.Visibility = string.IsNullOrEmpty(rangeText) ? Visibility.Collapsed : Visibility.Visible;

            RenderCurrent();
        }

        internal bool NavigateFirst()
        {
            if (!_controller.NavigateFirst())
            {
                UpdateNavigationButtons();
                return false;
            }

            NavigationHintText.Text = string.Empty;
            RenderCurrent();
            return true;
        }

        internal bool NavigatePrevious()
        {
            if (!_controller.NavigatePrevious())
            {
                UpdateNavigationButtons();
                return false;
            }

            NavigationHintText.Text = string.Empty;
            RenderCurrent();
            return true;
        }

        internal bool NavigateNext()
        {
            if (!_controller.NavigateNext())
            {
                UpdateNavigationButtons();
                return false;
            }

            NavigationHintText.Text = string.Empty;
            RenderCurrent();
            return true;
        }

        internal bool NavigateLast()
        {
            if (!_controller.NavigateLast())
            {
                UpdateNavigationButtons();
                return false;
            }

            NavigationHintText.Text = string.Empty;
            RenderCurrent();
            return true;
        }

        internal bool TryJumpToInput(string? input)
        {
            if (!_controller.TryNavigateByInput(input, out var errorMessage))
            {
                NavigationHintText.Text = errorMessage ?? "输入不是当前预览范围内的有效页码。";
                SyncJumpBoxToCurrent();
                UpdateNavigationButtons();
                return false;
            }

            NavigationHintText.Text = string.Empty;
            RenderCurrent();
            return true;
        }

        private void OnFirstClick(object sender, RoutedEventArgs e) => NavigateFirst();
        private void OnPrevClick(object sender, RoutedEventArgs e) => NavigatePrevious();
        private void OnNextClick(object sender, RoutedEventArgs e) => NavigateNext();
        private void OnLastClick(object sender, RoutedEventArgs e) => NavigateLast();
        private void OnJumpClick(object sender, RoutedEventArgs e) => TryJumpToInput(JumpPageBox.Text);

        private void OnJumpBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TryJumpToInput(JumpPageBox.Text);
            }
        }

        private void SyncJumpBoxToCurrent()
        {
            JumpPageBox.Text = _controller.HasLabels
                ? _controller.CurrentOneBasedPage.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }

        private void UpdateNavigationButtons()
        {
            FirstBtn.IsEnabled = _controller.CanNavigateFirst;
            PrevBtn.IsEnabled = _controller.CanNavigatePrevious;
            NextBtn.IsEnabled = _controller.CanNavigateNext;
            LastBtn.IsEnabled = _controller.CanNavigateLast;
            JumpPageBox.IsEnabled = _controller.HasLabels;
            JumpBtn.IsEnabled = _controller.HasLabels;
        }

        private void RenderCurrent()
        {
            UpdateNavigationButtons();
            SyncJumpBoxToCurrent();

            var current = _controller.CurrentLabel;
            if (current == null)
            {
                PageIndicator.Text = "/ 0 张";
                CurrentSerialText.Text = string.Empty;
                IndexBadgeText.Text = "#0";
                _currentFieldLines = Array.Empty<string>();
                _currentBarcodeLines = Array.Empty<string>();
                FieldValuesList.ItemsSource = _currentFieldLines;
                BarcodeValuesList.ItemsSource = _currentBarcodeLines;
                PreviewImage.Source = null;
                EmptyStateText.Visibility = Visibility.Visible;
                return;
            }

            EmptyStateText.Visibility = Visibility.Collapsed;
            PageIndicator.Text = $"/ {_controller.TotalCount} 张";
            var serialDisplay = _controller.CurrentSerialDisplay;
            CurrentSerialText.Text = string.IsNullOrEmpty(serialDisplay) ? string.Empty : $"· {serialDisplay}";
            IndexBadgeText.Text = $"#{_controller.CurrentOneBasedPage}";

            _currentFieldLines = _controller.GetCurrentFieldLines();
            _currentBarcodeLines = _controller.GetCurrentBarcodeLines();
            FieldValuesList.ItemsSource = _currentFieldLines;
            BarcodeValuesList.ItemsSource = _currentBarcodeLines;

            try
            {
                using var skBitmap = _renderer.RenderLabel(_template, current, _assets, new RenderOptions
                {
                    Dpi = 203,
                    Mode = RenderMode.Preview,
                    ThrowOnMissingFont = false,
                    ThrowOnTextOverflow = false,
                    ThrowOnLowBarcodeClarity = false
                });
                using var image = SKImage.FromBitmap(skBitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                using var ms = new MemoryStream(data.ToArray());
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                PreviewImage.Source = bmp;
            }
            catch (Exception)
            {
                PreviewImage.Source = null;
                NavigationHintText.Text = "预览渲染失败，请检查模板内容与字段数据。";
            }
        }
    }
}
