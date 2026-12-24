using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Rendering;
using SkiaSharp;

namespace LabelCraft.Desktop.Views
{
    public partial class SerialPreviewWindow : Window
    {
        private const int PreviewDpi = 203;
        private const int MaxOutlineSlotsToDraw = 256;

        private readonly LabelTemplate _template;
        private readonly IReadOnlyDictionary<string, byte[]> _assets;
        private readonly ILabelRenderer _renderer;
        private readonly PrinterMediaInfo? _printerMedia;
        private readonly SerialPreviewController _controller;

        private IReadOnlyList<string> _currentFieldLines = Array.Empty<string>();
        private IReadOnlyList<string> _currentBarcodeLines = Array.Empty<string>();

        internal int CurrentIndex => _controller.CurrentIndex;
        internal IReadOnlyList<string> CurrentFieldDisplayLines => _currentFieldLines;
        internal IReadOnlyList<string> CurrentBarcodeDisplayLines => _currentBarcodeLines;
        internal PrintableAreaRiskEvaluation LastPrintableAreaRisk { get; private set; } = PrintableAreaRiskEvaluation.None;
        internal bool IsPrintableAreaRiskBannerVisible => PrintableAreaRiskBanner.Visibility == Visibility.Visible;

        public SerialPreviewWindow(
            LabelTemplate template,
            IReadOnlyList<ExpandedLabelData>? labels,
            IReadOnlyDictionary<string, byte[]>? assets,
            ILabelRenderer renderer)
            : this(template, labels, assets, renderer, printerMedia: null)
        {
        }

        public SerialPreviewWindow(
            LabelTemplate template,
            IReadOnlyList<ExpandedLabelData>? labels,
            IReadOnlyDictionary<string, byte[]>? assets,
            ILabelRenderer renderer,
            PrinterMediaInfo? printerMedia = null)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            LocalizationService.AttachAutoTranslateTextBlock(SpecBadgeText);
            LocalizationService.AttachAutoTranslateTextBlock(SummaryText);
            LocalizationService.AttachAutoTranslateTextBlock(NavigationHintText);
            LocalizationService.AttachAutoTranslateTextBlock(PageIndicator);
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _assets = assets ?? new Dictionary<string, byte[]>(StringComparer.Ordinal);
            _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
            _printerMedia = printerMedia;
            _controller = new SerialPreviewController(_template, labels);

            SpecBadgeText.Text = LocalizationService.TranslateRuntimeText(BuildSpecBadgeText(_template.Page));
            EvaluateAndDisplayPrintableAreaRisk();

            SummaryText.Text = LocalizationService.TranslateRuntimeText(_controller.HasLabels
                ? $"本次共 {_controller.TotalCount} 张标签（预览不推进模板流水号进度）"
                : "本次共 0 张标签（当前预览范围为空，未修改模板进度）");

            var rangeText = _controller.SerialRangeDisplay;
            SerialRangeText.Text = rangeText;
            SerialRangeBadge.Visibility = string.IsNullOrEmpty(rangeText) ? Visibility.Collapsed : Visibility.Visible;

            RenderCurrent();
        }

        private static string BuildSpecBadgeText(PageSetup page)
        {
            var dims = PageLayoutGeometry.GetEffectiveDimensionsMm(page);
            var margins = PageLayoutGeometry.GetEffectiveMarginsMm(page);
            var parts = new List<string>
            {
                string.Format(CultureInfo.InvariantCulture, "纸张 {0:0.0} × {1:0.0} mm", dims.PaperWidthMm, dims.PaperHeightMm),
                string.Format(CultureInfo.InvariantCulture, "模板 {0:0.0} × {1:0.0} mm", page.LabelWidthMm, page.LabelHeightMm)
            };

            if (page.Orientation == PageOrientation.Landscape)
            {
                parts.Add("横向 90°");
            }

            if (page.Rows > 1 || page.Columns > 1)
            {
                parts.Add($"{Math.Max(1, page.Rows)}×{Math.Max(1, page.Columns)}");
            }

            if (page.HasNonZeroMargins)
            {
                parts.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "边距 L{0:0.##}/R{1:0.##}/T{2:0.##}/B{3:0.##} mm",
                    margins.LeftMm,
                    margins.RightMm,
                    margins.TopMm,
                    margins.BottomMm));
            }

            return string.Join(" · ", parts);
        }

        private void EvaluateAndDisplayPrintableAreaRisk()
        {
            LastPrintableAreaRisk = PageLayoutGeometry.EvaluatePrintableAreaRisk(
                _template.Page,
                _template.CalibrationOffset,
                _template.Elements,
                _printerMedia);

            if (LastPrintableAreaRisk.HasContentRisk)
            {
                PrintableAreaRiskText.Text = LastPrintableAreaRisk.WarningText;
                PrintableAreaRiskBanner.Visibility = Visibility.Visible;
            }
            else
            {
                PrintableAreaRiskText.Text = string.Empty;
                PrintableAreaRiskBanner.Visibility = Visibility.Collapsed;
            }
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
                PageIndicator.Text = LocalizationService.TranslateRuntimeText("/ 0 张");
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
            PageIndicator.Text = LocalizationService.TranslateRuntimeText($"/ {_controller.TotalCount} 张");
            var serialDisplay = _controller.CurrentSerialDisplay;
            CurrentSerialText.Text = string.IsNullOrEmpty(serialDisplay) ? string.Empty : $"· {serialDisplay}";
            IndexBadgeText.Text = $"#{_controller.CurrentOneBasedPage}";

            _currentFieldLines = _controller.GetCurrentFieldLines();
            _currentBarcodeLines = _controller.GetCurrentBarcodeLines();
            FieldValuesList.ItemsSource = _currentFieldLines;
            BarcodeValuesList.ItemsSource = _currentBarcodeLines;

            try
            {
                using var skBitmap = ComposePagePreviewBitmap(current);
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

        private SKBitmap ComposePagePreviewBitmap(ExpandedLabelData current)
        {
            var page = _template.Page;
            var (paperW, paperH) = PageLayoutGeometry.ComputePagePixelSize(page, PreviewDpi, includePageMargins: true);
            var slotsPerPage = Math.Max(1, page.SlotsPerPage);
            var activeSlotIndex = ((_controller.CurrentIndex % slotsPerPage) + slotsPerPage) % slotsPerPage;

            var rowSlots = new ExpandedLabelData?[slotsPerPage];
            rowSlots[activeSlotIndex] = current;
            var previewRow = new PrintRow
            {
                RowIndex = _controller.CurrentIndex / slotsPerPage,
                Slots = rowSlots
            };

            var renderOptions = new RenderOptions
            {
                Dpi = PreviewDpi,
                Mode = RenderMode.Preview,
                ApplyPageMargins = true,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            };

            var composite = new SKBitmap(paperW, paperH, SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using (var canvas = new SKCanvas(composite))
                {
                    // 1. 浅冷灰底纸背景（表示整页有效纸张）
                    canvas.Clear(new SKColor(239, 242, 246));

                    // 2. 在底纸上绘制全部槽位的纯白模切标签底色
                    var slotLimit = Math.Min(slotsPerPage, MaxOutlineSlotsToDraw);
                    using (var labelFillPaint = new SKPaint
                    {
                        Color = SKColors.White,
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true
                    })
                    {
                        for (var s = 0; s < slotLimit; s++)
                        {
                            DrawSlotShape(canvas, page, s, labelFillPaint);
                        }
                        if (activeSlotIndex >= slotLimit)
                        {
                            DrawSlotShape(canvas, page, activeSlotIndex, labelFillPaint);
                        }
                    }

                    // 3. 按统一页面几何渲染当前张并正片叠底叠加，确保与打印像素（含边距/校准偏移/横向90°）100% 一致
                    using (var renderedPage = _renderer.RenderRow(_template, previewRow, _assets, renderOptions))
                    using (var multiplyPaint = new SKPaint { BlendMode = SKBlendMode.Multiply })
                    {
                        canvas.DrawBitmap(renderedPage, 0, 0, multiplyPaint);
                    }

                    // 4. 绘制槽位标签边界虚线框（其余槽位浅虚线，当前槽位蓝色虚线）
                    using (var inactiveDashEffect = SKPathEffect.CreateDash(new[] { 6f, 4f }, 0))
                    using (var activeDashEffect = SKPathEffect.CreateDash(new[] { 8f, 4f }, 0))
                    using (var inactiveBorderPaint = new SKPaint
                    {
                        Color = new SKColor(148, 163, 184),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 1.5f,
                        IsAntialias = true,
                        PathEffect = inactiveDashEffect
                    })
                    using (var activeBorderPaint = new SKPaint
                    {
                        Color = new SKColor(0, 102, 204),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 2.0f,
                        IsAntialias = true,
                        PathEffect = activeDashEffect
                    })
                    {
                        for (var s = 0; s < slotLimit; s++)
                        {
                            if (s == activeSlotIndex) continue;
                            DrawSlotShape(canvas, page, s, inactiveBorderPaint);
                        }
                        DrawSlotShape(canvas, page, activeSlotIndex, activeBorderPaint);
                    }

                    // 5. 当且仅当存在设备不可打印区侵入风险时，叠加半透明琥珀红斜纹高亮带与细红虚线边界
                    if (LastPrintableAreaRisk.HasContentRisk)
                    {
                        DrawPrintableAreaRiskOverlay(canvas, paperW, paperH, LastPrintableAreaRisk);
                    }

                    // 6. 整页纸张外框线
                    using (var paperBorderPaint = new SKPaint
                    {
                        Color = new SKColor(148, 163, 184),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 1.5f
                    })
                    {
                        canvas.DrawRect(new SKRect(0.75f, 0.75f, paperW - 0.75f, paperH - 0.75f), paperBorderPaint);
                    }
                }

                return composite;
            }
            catch
            {
                composite.Dispose();
                throw;
            }
        }

        private static void DrawSlotShape(SKCanvas canvas, PageSetup page, int slotIndex, SKPaint paint)
        {
            var rectMm = PageLayoutGeometry.ComputeSlotPaperRectMm(
                page,
                slotIndex,
                calibrationOffset: null,
                includePageMargins: true);

            var left = (float)PageLayoutGeometry.MmToDots(rectMm.XMm, PreviewDpi);
            var top = (float)PageLayoutGeometry.MmToDots(rectMm.YMm, PreviewDpi);
            var width = Math.Max(1f, PageLayoutGeometry.MmToDots(rectMm.WidthMm, PreviewDpi));
            var height = Math.Max(1f, PageLayoutGeometry.MmToDots(rectMm.HeightMm, PreviewDpi));
            var rect = new SKRect(left, top, left + width, top + height);

            switch (page.LabelShape)
            {
                case LabelPageShape.Ellipse:
                    canvas.DrawOval(rect, paint);
                    break;
                case LabelPageShape.RoundedRectangle:
                    var radiusPx = Math.Min(Math.Min(width, height) / 2f, PageLayoutGeometry.MmToDots(page.CornerRadiusMm, PreviewDpi));
                    canvas.DrawRoundRect(rect, radiusPx, radiusPx, paint);
                    break;
                default:
                    canvas.DrawRect(rect, paint);
                    break;
            }
        }

        private static void DrawPrintableAreaRiskOverlay(
            SKCanvas canvas,
            int paperW,
            int paperH,
            PrintableAreaRiskEvaluation risk)
        {
            using var fillPaint = new SKPaint
            {
                Color = new SKColor(220, 38, 38, 44),
                Style = SKPaintStyle.Fill
            };
            using var hatchPaint = new SKPaint
            {
                Color = new SKColor(217, 119, 6, 120),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.5f,
                IsAntialias = true
            };
            using var edgeDashEffect = SKPathEffect.CreateDash(new[] { 6f, 4f }, 0);
            using var edgePaint = new SKPaint
            {
                Color = new SKColor(220, 38, 38, 220),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.5f,
                PathEffect = edgeDashEffect
            };

            if (risk.IsLeftRisk && risk.UnprintableLeftMm > 0)
            {
                var bandW = Math.Min((float)paperW, Math.Max(4f, PageLayoutGeometry.MmToDots(risk.UnprintableLeftMm, PreviewDpi)));
                var bandRect = new SKRect(0, 0, bandW, paperH);
                canvas.DrawRect(bandRect, fillPaint);
                DrawDiagonalHatch(canvas, bandRect, hatchPaint, spacing: 10f);
                canvas.DrawLine(bandW, 0, bandW, paperH, edgePaint);
            }

            if (risk.IsTopRisk && risk.UnprintableTopMm > 0)
            {
                var bandH = Math.Min((float)paperH, Math.Max(4f, PageLayoutGeometry.MmToDots(risk.UnprintableTopMm, PreviewDpi)));
                var bandRect = new SKRect(0, 0, paperW, bandH);
                canvas.DrawRect(bandRect, fillPaint);
                DrawDiagonalHatch(canvas, bandRect, hatchPaint, spacing: 10f);
                canvas.DrawLine(0, bandH, paperW, bandH, edgePaint);
            }
        }

        private static void DrawDiagonalHatch(SKCanvas canvas, SKRect rect, SKPaint paint, float spacing)
        {
            canvas.Save();
            canvas.ClipRect(rect);
            var maxSpan = rect.Width + rect.Height;
            for (var offset = -rect.Height; offset <= maxSpan; offset += spacing)
            {
                canvas.DrawLine(
                    rect.Left + offset,
                    rect.Top,
                    rect.Left + offset + rect.Height,
                    rect.Bottom,
                    paint);
            }
            canvas.Restore();
        }
    }
}
