using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using SkiaSharp;

namespace LabelCraft.Desktop.Views
{
    /// <summary>
    /// BarTender-style element properties window. Text/Barcode data source is an ordered substring tree
    /// (REQ-DES-06) with per-substring source / data type / transform pages (REQ-DES-07~09, ADR-0003).
    /// </summary>
    public partial class ElementPropertiesDialog : Window
    {
        public sealed record NavItem(string Key, string Label, int SegmentIndex, Thickness Indent, FontWeight Weight, Brush Foreground);
        private sealed record KindOpt(string Key, string ZhLabel)
        {
            public string Label => LocalizationService.TranslateRuntimeText(ZhLabel);
        }
        private sealed record FieldOpt(string FieldId, string Label);
        private sealed record ObjOpt(string ElementId, string Label);

        public const string KindFixed = "fixed";
        public const string KindManual = "manual";
        public const string KindDate = "date";
        public const string KindTime = "time";
        public const string KindSerial = "serial";
        public const string KindObject = "object";
        private const string NewFieldOptionId = "__new__";

        private static string UnnamedDisplay => LocalizationService.TranslateRuntimeText("<无>");

        private static readonly IReadOnlyList<KindOpt> KindOptions = new[]
        {
            new KindOpt(KindFixed, "一般数据"),
            new KindOpt(KindManual, "变量"),
            new KindOpt(KindObject, "引用对象")
        };

        /// <summary>Process-wide substring clipboard so substrings can be pasted across objects.</summary>
        private static readonly List<DataSegment> SegmentClipboard = new List<DataSegment>();

        private readonly LabelTemplate _template;
        private readonly int _elementIndex;
        private readonly IFontChecker _fontChecker;
        private readonly Action _onBeforeMutate;
        private readonly Action _onMutated;
        private readonly Func<bool>? _onReplaceImage;
        private readonly IDictionary<string, string>? _manualValues;
        private readonly TemplateRuntimeState? _runtimeState;
        private readonly GlobalDataSourceDocument? _globalDataSources;
        private readonly Action? _onRuntimeStateChanged;
        private readonly Func<string, (bool Success, string? ErrorMessage)>? _onResetSerialProgress;
        private readonly List<DataSegment> _workingSegments = new List<DataSegment>();
        private int _selectedSegmentIndex = -1;
        private bool _isLoading;
        private bool _isSyncing;

        public ElementPropertiesDialog(
            LabelTemplate template,
            int elementIndex,
            IFontChecker fontChecker,
            Action onBeforeMutate,
            Action onMutated,
            Func<bool>? onReplaceImage = null,
            IDictionary<string, string>? sampleManualValues = null,
            TemplateRuntimeState? runtimeState = null,
            Action? onRuntimeStateChanged = null,
            Func<string, (bool Success, string? ErrorMessage)>? onResetSerialProgress = null,
            GlobalDataSourceDocument? globalDataSources = null)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            LocalizationService.AttachAutoTranslateTextBlock(DlgBarcodePrintMethodSummaryText);
            LocalizationService.AttachAutoTranslateTextBlock(DialogStatusText);
            LocalizationService.AttachAutoTranslateTextBlock(DialogErrorText);
            LocalizationService.AttachAutoTranslateTextBlock(DataSourceSummaryText);
            LocalizationService.AttachAutoTranslateTextBlock(DlgSegmentsPreviewText);
            LocalizationService.AttachAutoTranslateTextBlock(SegPageTitleText);
            LocalizationService.AttachAutoTranslateTextBlock(SegEmbeddedLabelText);
            LocalizationService.AttachAutoTranslateTextBlock(SegAutoGenSourceHintText);
            LocalizationService.AttachAutoTranslateTextBlock(SegFixedLengthCompatHintText);
            LocalizationService.AttachAutoTranslateTextBlock(SegSerialSummaryText);
            LocalizationService.AttachAutoTranslateTextBlock(SegPreviewText);
            LocalizationService.AttachAutoTranslateTextBlock(SegFullPreviewText);
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _elementIndex = elementIndex;
            _fontChecker = fontChecker ?? throw new ArgumentNullException(nameof(fontChecker));
            _onBeforeMutate = onBeforeMutate ?? throw new ArgumentNullException(nameof(onBeforeMutate));
            _onMutated = onMutated ?? throw new ArgumentNullException(nameof(onMutated));
            _onReplaceImage = onReplaceImage;
            _manualValues = sampleManualValues;
            _runtimeState = runtimeState;
            _globalDataSources = globalDataSources;
            _onRuntimeStateChanged = onRuntimeStateChanged;
            _onResetSerialProgress = onResetSerialProgress;

            DlgTextAlignCombo.ItemsSource = ElementPropertyService.TextAlignmentOptions;
            DlgTextVerticalAlignCombo.ItemsSource = ElementPropertyService.TextVerticalAlignmentOptions;
            DlgTextAutoFitCombo.ItemsSource = ElementPropertyService.TextAutoFitModeOptions;
            DlgTextBorderDashCombo.ItemsSource = ElementPropertyService.ShapeDashStyleOptions;
            DlgSymbologyCombo.ItemsSource = ElementPropertyService.SymbologyOptions;
            DlgHriPosCombo.ItemsSource = ElementPropertyService.HriPositionOptions;
            DlgHriAlignCombo.ItemsSource = ElementPropertyService.BarcodeHriAlignmentOptions;
            DlgBarcodeRatioCombo.ItemsSource = ElementPropertyService.WideToNarrowRatioOptions;
            DlgQrVersionCombo.ItemsSource = ElementPropertyService.QrVersionOptions;
            DlgQrMaskCombo.ItemsSource = ElementPropertyService.QrMaskOptions;
            DlgQrStartModeCombo.ItemsSource = ElementPropertyService.QrStartModeOptions;
            DlgQrEcCombo.ItemsSource = ElementPropertyService.QrErrorCorrectionOptions;
            DlgQrEncodingCombo.ItemsSource = ElementPropertyService.BarcodeTextEncodingOptions;
            DlgDmSizeCombo.ItemsSource = ElementPropertyService.DataMatrixSizeOptions;
            DlgDmPrefixCombo.ItemsSource = ElementPropertyService.DataMatrixPrefixOptions;
            DlgDmEncodingCombo.ItemsSource = ElementPropertyService.BarcodeTextEncodingOptions;
            DlgPdf417EcCombo.ItemsSource = ElementPropertyService.Pdf417ErrorCorrectionOptions;
            DlgPdf417ColsCombo.ItemsSource = ElementPropertyService.Pdf417ColumnOptions;
            DlgPdf417RowsCombo.ItemsSource = ElementPropertyService.Pdf417RowOptions;
            DlgPdf417RowHeightCombo.ItemsSource = ElementPropertyService.Pdf417RowHeightOptions;
            DlgPdf417EncodingCombo.ItemsSource = ElementPropertyService.BarcodeTextEncodingOptions;
            DlgCode128CodeSetCombo.ItemsSource = ElementPropertyService.Code128CodeSetOptions;
            DlgCode39CharSetCombo.ItemsSource = ElementPropertyService.Code39CharSetOptions;
            DlgItf14BearerBarCombo.ItemsSource = ElementPropertyService.Itf14BearerBarOptions;
            DlgAztecLayersCombo.ItemsSource = ElementPropertyService.AztecLayersOptions;
            DlgAztecEncodingCombo.ItemsSource = ElementPropertyService.BarcodeTextEncodingOptions;
            DlgCodabarStartCombo.ItemsSource = ElementPropertyService.CodabarGuardCharOptions;
            DlgCodabarStopCombo.ItemsSource = ElementPropertyService.CodabarGuardCharOptions;
            DlgLineOrientationCombo.ItemsSource = ElementPropertyService.LineOrientationOptions;
            DlgShapeKindCombo.ItemsSource = ElementPropertyService.ShapeKindOptions;
            DlgShapeDashStyleCombo.ItemsSource = ElementPropertyService.ShapeDashStyleOptions;
            DlgBarcodeBorderDashCombo.ItemsSource = ElementPropertyService.ShapeDashStyleOptions;
            DlgShapeArcClosureCombo.ItemsSource = ElementPropertyService.ShapeArcClosureOptions;
            SegKindCombo.ItemsSource = KindOptions;

            PopulateFromElement();
            BuildNavigation(selectKey: null, selectSegmentIndex: -1);
        }

        private LabelElement? Element =>
            (_elementIndex >= 0 && _elementIndex < _template.Elements.Count)
                ? _template.Elements[_elementIndex]
                : null;

        private bool HasDataSource => SegmentValueResolver.GetSegments(Element) != null;

        private DataSegment? SelectedSegment =>
            _selectedSegmentIndex >= 0 && _selectedSegmentIndex < _workingSegments.Count
                ? _workingSegments[_selectedSegmentIndex]
                : null;

        // ------------------------------------------------------------------
        // Navigation tree (categories + substrings)
        // ------------------------------------------------------------------

        private void BuildNavigation(string? selectKey, int selectSegmentIndex)
        {
            var el = Element;
            if (el == null) return;

            var typeLabel = el switch
            {
                TextElement => "文本属性",
                BarcodeElement => "条形码属性",
                ImageElement => "图片属性",
                LineElement => "分隔线属性",
                RectElement => "形状属性",
                _ => "元素属性"
            };
            Title = LocalizationService.TranslateRuntimeText(typeLabel);
            ObjectHeaderText.Text = LocalizationService.TranslateRuntimeText(FieldConfigurationService.DescribeElement(el, _template));

            var normal = new Thickness(0);
            var child = new Thickness(16, 0, 0, 0);
            var primary = (Brush)new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            var secondary = (Brush)new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));

            var items = new List<NavItem>();
            switch (el)
            {
                case TextElement:
                    items.Add(new NavItem("text", LocalizationService.TranslateRuntimeText("字体"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("text_format", LocalizationService.TranslateRuntimeText("文本格式"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("text_border", LocalizationService.TranslateRuntimeText("边框"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("position", LocalizationService.TranslateRuntimeText("位置与旋转"), -1, normal, FontWeights.Normal, primary));
                    break;
                case BarcodeElement:
                    items.Add(new NavItem("barcode", LocalizationService.TranslateRuntimeText("符号体系和大小"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("barcode_hri", LocalizationService.TranslateRuntimeText("可读性"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("barcode_border", LocalizationService.TranslateRuntimeText("边框"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("position", LocalizationService.TranslateRuntimeText("位置与旋转"), -1, normal, FontWeights.Normal, primary));
                    break;
                case ImageElement:
                    items.Add(new NavItem("image", LocalizationService.TranslateRuntimeText("图片属性"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("position", LocalizationService.TranslateRuntimeText("位置与旋转"), -1, normal, FontWeights.Normal, primary));
                    break;
                case LineElement:
                    items.Add(new NavItem("line", LocalizationService.TranslateRuntimeText("分隔线属性"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("position", LocalizationService.TranslateRuntimeText("位置与旋转"), -1, normal, FontWeights.Normal, primary));
                    break;
                case RectElement:
                    items.Add(new NavItem("rect", LocalizationService.TranslateRuntimeText("形状属性"), -1, normal, FontWeights.Normal, primary));
                    items.Add(new NavItem("position", LocalizationService.TranslateRuntimeText("位置与旋转"), -1, normal, FontWeights.Normal, primary));
                    break;
                default:
                    items.Add(new NavItem("position", LocalizationService.TranslateRuntimeText("位置与旋转"), -1, normal, FontWeights.Normal, primary));
                    break;
            }

            if (HasDataSource)
            {
                items.Add(new NavItem("datasource", LocalizationService.TranslateRuntimeText($"数据源（{_workingSegments.Count}）"), -1, normal, FontWeights.SemiBold, primary));
                for (var i = 0; i < _workingSegments.Count; i++)
                {
                    items.Add(new NavItem("segment", "▸ " + DescribeSegmentShort(_workingSegments[i]), i, child, FontWeights.Normal, secondary));
                }
            }

            SegmentToolbar.Visibility = HasDataSource ? Visibility.Visible : Visibility.Collapsed;

            _isSyncing = true;
            try
            {
                CategoryListBox.ItemsSource = items;
                NavItem? target = null;
                if (selectKey == "segment")
                {
                    target = items.FirstOrDefault(i => i.Key == "segment" && i.SegmentIndex == selectSegmentIndex)
                             ?? items.FirstOrDefault(i => i.Key == "datasource");
                }
                else if (selectKey != null)
                {
                    target = items.FirstOrDefault(i => i.Key == selectKey);
                }
                CategoryListBox.SelectedItem = target ?? items.FirstOrDefault();
            }
            finally
            {
                _isSyncing = false;
            }

            ShowSelectedPage();
        }

        private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing) return;
            ShowSelectedPage();
        }

        private void ShowSelectedPage()
        {
            PagePositionPanel.Visibility = Visibility.Collapsed;
            PageTextStylePanel.Visibility = Visibility.Collapsed;
            PageTextFormatPanel.Visibility = Visibility.Collapsed;
            PageTextBorderPanel.Visibility = Visibility.Collapsed;
            PageBarcodePanel.Visibility = Visibility.Collapsed;
            PageBarcodeHriPanel.Visibility = Visibility.Collapsed;
            PageBarcodeBorderPanel.Visibility = Visibility.Collapsed;
            PageImagePanel.Visibility = Visibility.Collapsed;
            PageLinePanel.Visibility = Visibility.Collapsed;
            PageRectPanel.Visibility = Visibility.Collapsed;
            PageDataSourcePanel.Visibility = Visibility.Collapsed;
            PageSegmentPanel.Visibility = Visibility.Collapsed;

            if (CategoryListBox.SelectedItem is not NavItem nav)
            {
                UpdateToolbarState();
                return;
            }

            switch (nav.Key)
            {
                case "position": PagePositionPanel.Visibility = Visibility.Visible; break;
                case "text":
                    PageTextStylePanel.Visibility = Visibility.Visible;
                    RefreshTextPreview();
                    break;
                case "text_format": PageTextFormatPanel.Visibility = Visibility.Visible; break;
                case "text_border": PageTextBorderPanel.Visibility = Visibility.Visible; break;
                case "barcode": PageBarcodePanel.Visibility = Visibility.Visible; break;
                case "barcode_hri": PageBarcodeHriPanel.Visibility = Visibility.Visible; break;
                case "barcode_border": PageBarcodeBorderPanel.Visibility = Visibility.Visible; break;
                case "image": PageImagePanel.Visibility = Visibility.Visible; break;
                case "line": PageLinePanel.Visibility = Visibility.Visible; break;
                case "rect": PageRectPanel.Visibility = Visibility.Visible; break;
                case "datasource":
                    PageDataSourcePanel.Visibility = Visibility.Visible;
                    RefreshOverview();
                    break;
                case "segment":
                    _selectedSegmentIndex = nav.SegmentIndex;
                    PageSegmentPanel.Visibility = Visibility.Visible;
                    SyncSegmentEditor();
                    break;
            }

            UpdateToolbarState();
        }

        private void SelectSegmentNav(int segmentIndex)
        {
            if (segmentIndex >= 0 && segmentIndex < _workingSegments.Count)
            {
                BuildNavigation("segment", segmentIndex);
            }
            else
            {
                _selectedSegmentIndex = -1;
                BuildNavigation("datasource", -1);
            }
        }

        private void UpdateToolbarState()
        {
            var onSegment = CategoryListBox.SelectedItem is NavItem { Key: "segment" } && SelectedSegment != null;
            SegNewBtn.IsEnabled = HasDataSource;
            SegDeleteBtn.IsEnabled = onSegment;
            SegCopyBtn.IsEnabled = onSegment;
            SegPasteBtn.IsEnabled = HasDataSource && SegmentClipboard.Count > 0;
            SegMoveUpBtn.IsEnabled = onSegment && _selectedSegmentIndex > 0;
            SegMoveDownBtn.IsEnabled = onSegment && _selectedSegmentIndex < _workingSegments.Count - 1;
        }

        // ------------------------------------------------------------------
        // Element property pages (position / style / barcode / image / line / rect)
        // ------------------------------------------------------------------

        private void PopulateFromElement()
        {
            var el = Element;
            if (el == null) return;

            _isLoading = true;
            try
            {
                DlgElementNameBox.Text = FieldConfigurationService.DescribeElement(el, _template);
                DlgXBox.Text = el.XMm.ToString("0.##", CultureInfo.InvariantCulture);
                DlgYBox.Text = el.YMm.ToString("0.##", CultureInfo.InvariantCulture);
                DlgWBox.Text = el.WidthMm.ToString("0.##", CultureInfo.InvariantCulture);
                DlgHBox.Text = el.HeightMm.ToString("0.##", CultureInfo.InvariantCulture);
                DlgRotationCombo.SelectedIndex = el.Rotation switch
                {
                    RotationDegrees.Deg90 => 1,
                    RotationDegrees.Deg180 => 2,
                    RotationDegrees.Deg270 => 3,
                    _ => 0
                };
                DlgCustomAngleBox.Text = CanvasGeometryHelper.GetEffectiveRotationAngleDeg(el).ToString("0.##", CultureInfo.InvariantCulture);
                DlgAnchorPointCombo.SelectedIndex = (int)el.AnchorPoint;

                ReloadWorkingSegmentsFromElement();

                switch (el)
                {
                    case TextElement textEl:
                    {
                        var fontOpts = ElementPropertyService.BuildFontFamilyOptions(textEl.FontFamily, _fontChecker);
                        DlgFontFamilyCombo.ItemsSource = fontOpts;
                        DlgFontFamilyCombo.SelectedItem = fontOpts.FirstOrDefault(
                            f => string.Equals(f.FamilyName, textEl.FontFamily, StringComparison.OrdinalIgnoreCase))
                            ?? fontOpts.FirstOrDefault();
                        DlgFontSizeBox.Text = textEl.FontSizePt.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgTextFontScaleXBox.Text = textEl.FontScaleXPercent.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgTextLetterSpacingBox.Text = textEl.LetterSpacingMm.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgBoldCheck.IsChecked = textEl.IsBold;
                        DlgItalicCheck.IsChecked = textEl.IsItalic;
                        DlgTextUnderlineCheck.IsChecked = textEl.IsUnderline;
                        DlgTextStrikethroughCheck.IsChecked = textEl.IsStrikethrough;
                        DlgTextInvertCheck.IsChecked = textEl.InvertColors;
                        DlgLineSpacingBox.Text = textEl.LineSpacing.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgTextAlignCombo.SelectedItem = ElementPropertyService.TextAlignmentOptions.FirstOrDefault(a => a.Value == textEl.Alignment)
                            ?? ElementPropertyService.TextAlignmentOptions[0];
                        DlgTextVerticalAlignCombo.SelectedItem = ElementPropertyService.TextVerticalAlignmentOptions.FirstOrDefault(a => a.Value == textEl.VerticalAlignment)
                            ?? ElementPropertyService.TextVerticalAlignmentOptions[0];
                        DlgWordWrapCheck.IsChecked = textEl.WordWrap;
                        DlgTextAutoFitCombo.SelectedItem = ElementPropertyService.TextAutoFitModeOptions.FirstOrDefault(a => a.Value == textEl.AutoFitMode)
                            ?? ElementPropertyService.TextAutoFitModeOptions[0];
                        DlgTextAutoFitMinFontBox.Text = textEl.AutoFitMinFontSizePt.HasValue
                            ? textEl.AutoFitMinFontSizePt.Value.ToString("0.##", CultureInfo.InvariantCulture)
                            : string.Empty;
                        DlgTextAutoFitMinScaleXBox.Text = textEl.AutoFitMinScaleXPercent.HasValue
                            ? textEl.AutoFitMinScaleXPercent.Value.ToString("0.##", CultureInfo.InvariantCulture)
                            : string.Empty;
                        UpdateTextAutoFitControlsEnabled(textEl.AutoFitMode);
                        DlgTextBorderEnabledCheck.IsChecked = textEl.BorderEnabled;
                        DlgTextBorderWidthBox.Text = textEl.BorderWidthMm.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgTextBorderDashCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.FirstOrDefault(d => d.Value == textEl.BorderDashStyle)
                            ?? ElementPropertyService.ShapeDashStyleOptions[0];
                        DlgTextBorderCornerRadiusBox.Text = textEl.BorderCornerRadiusMm.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgTextBorderPaddingBox.Text = textEl.BorderPaddingMm.ToString("0.##", CultureInfo.InvariantCulture);
                        UpdateTextBorderControlsEnabled(textEl.BorderEnabled);
                        RefreshTextPreview();
                        break;
                    }
                    case BarcodeElement bcEl:
                    {
                        PopulateBarcodeControls(bcEl);
                        break;
                    }
                    case ImageElement imgEl:
                    {
                        DlgImageAssetText.Text = string.IsNullOrWhiteSpace(imgEl.AssetFileName)
                            ? "（未绑定图片资源）"
                            : imgEl.AssetFileName;
                        DlgKeepAspectCheck.IsChecked = imgEl.KeepAspectRatio;
                        break;
                    }
                    case LineElement lineEl:
                    {
                        var effOrient = lineEl.EffectiveOrientation;
                        DlgLineOrientationCombo.SelectedItem = ElementPropertyService.LineOrientationOptions.FirstOrDefault(o => o.Value == effOrient)
                            ?? ElementPropertyService.LineOrientationOptions[0];
                        DlgLineThicknessBox.Text = lineEl.StrokeThicknessMm.ToString("0.##", CultureInfo.InvariantCulture);
                        break;
                    }
                    case RectElement rectEl:
                    {
                        PopulateShapeControls(rectEl);
                        break;
                    }
                }
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void UpdateTextAutoFitControlsEnabled(TextAutoFitMode mode)
        {
            DlgTextAutoFitMinFontBox.IsEnabled = mode == TextAutoFitMode.ShrinkFontSize || mode == TextAutoFitMode.ShrinkFontSizeThenScaleX;
            DlgTextAutoFitMinScaleXBox.IsEnabled = mode == TextAutoFitMode.ShrinkScaleX || mode == TextAutoFitMode.ShrinkFontSizeThenScaleX;
        }

        private void UpdateTextBorderControlsEnabled(bool enabled)
        {
            DlgTextBorderWidthBox.IsEnabled = enabled;
            DlgTextBorderDashCombo.IsEnabled = enabled;
            DlgTextBorderCornerRadiusBox.IsEnabled = enabled;
            // Padding stays enabled so inverted black-background text can adjust inner margin even without outer border
            DlgTextBorderPaddingBox.IsEnabled = true;
        }

        private void OnTextAutoFitComboCommit(object sender, EventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            var mode = (DlgTextAutoFitCombo.SelectedItem as TextAutoFitModeOptionItem)?.Value ?? TextAutoFitMode.None;
            UpdateTextAutoFitControlsEnabled(mode);
            ApplyChangesLive();
        }

        private void OnTextAutoFitComboSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            var mode = (DlgTextAutoFitCombo.SelectedItem as TextAutoFitModeOptionItem)?.Value ?? TextAutoFitMode.None;
            UpdateTextAutoFitControlsEnabled(mode);
            if (!DlgTextAutoFitCombo.IsDropDownOpen)
            {
                ApplyChangesLive();
            }
        }

        private void OnTextBorderEnabledClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            var enabled = DlgTextBorderEnabledCheck.IsChecked == true;
            if (enabled)
            {
                if (!double.TryParse(DlgTextBorderWidthBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) || w <= 0)
                {
                    DlgTextBorderWidthBox.Text = "0.3";
                }
            }
            else
            {
                // Reset border stroke/dash/radius to defaults when user explicitly disables border
                // so a borderless text element does not accidentally bump schema to v10; keep padding for inverted text.
                _isSyncing = true;
                try
                {
                    DlgTextBorderWidthBox.Text = "0";
                    DlgTextBorderDashCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions[0];
                    DlgTextBorderCornerRadiusBox.Text = "0";
                }
                finally
                {
                    _isSyncing = false;
                }
            }
            UpdateTextBorderControlsEnabled(enabled);
            ApplyChangesLive();
        }

        private void RefreshTextPreview()
        {
            if (Element is not TextElement textEl) return;
            try
            {
                var sample = ResolveElementPreview();
                if (string.IsNullOrWhiteSpace(sample))
                {
                    sample = "LabelCraft 示例";
                }

                var previewEl = new TextElement
                {
                    Id = textEl.Id,
                    XMm = 0,
                    YMm = 0,
                    WidthMm = Math.Max(10.0, textEl.WidthMm),
                    HeightMm = Math.Max(6.0, textEl.HeightMm),
                    Rotation = RotationDegrees.Deg0,
                    Segments = new List<DataSegment> { DataSegment.Fixed(sample) },
                    FontFamily = textEl.FontFamily,
                    FontSizePt = textEl.FontSizePt,
                    IsBold = textEl.IsBold,
                    IsItalic = textEl.IsItalic,
                    Alignment = textEl.Alignment,
                    LineSpacing = textEl.LineSpacing,
                    WordWrap = textEl.WordWrap,
                    IsUnderline = textEl.IsUnderline,
                    IsStrikethrough = textEl.IsStrikethrough,
                    FontScaleXPercent = textEl.FontScaleXPercent,
                    LetterSpacingMm = textEl.LetterSpacingMm,
                    InvertColors = textEl.InvertColors,
                    VerticalAlignment = textEl.VerticalAlignment,
                    AutoFitMode = textEl.AutoFitMode,
                    AutoFitMinFontSizePt = textEl.AutoFitMinFontSizePt,
                    AutoFitMinScaleXPercent = textEl.AutoFitMinScaleXPercent,
                    BorderEnabled = textEl.BorderEnabled,
                    BorderWidthMm = textEl.BorderWidthMm,
                    BorderDashStyle = textEl.BorderDashStyle,
                    BorderCornerRadiusMm = textEl.BorderCornerRadiusMm,
                    BorderPaddingMm = textEl.BorderPaddingMm
                };

                var miniTpl = new LabelTemplate
                {
                    Page = new PageSetup { LabelWidthMm = previewEl.WidthMm, LabelHeightMm = previewEl.HeightMm },
                    Elements = new List<LabelElement> { previewEl }
                };
                var renderer = new SkiaLabelRenderer();
                using var bmp = renderer.RenderLabel(
                    miniTpl,
                    new ExpandedLabelData(),
                    new Dictionary<string, byte[]>(),
                    new LabelCraft.Rendering.RenderOptions { Mode = RenderMode.Print1bpp, Dpi = 203, ThrowOnTextOverflow = false });
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                using var ms = new MemoryStream(data.ToArray());
                var wb = new BitmapImage();
                wb.BeginInit();
                wb.CacheOption = BitmapCacheOption.OnLoad;
                wb.StreamSource = ms;
                wb.EndInit();
                wb.Freeze();
                DlgTextPreviewImage.Source = wb;
            }
            catch
            {
                DlgTextPreviewImage.Source = null;
            }
        }

        private void ReloadWorkingSegmentsFromElement()
        {
            _workingSegments.Clear();
            var current = SegmentValueResolver.GetSegments(Element);
            if (current != null)
            {
                _workingSegments.AddRange(FieldConfigurationService.CloneSegments(current));
            }
        }

        private void UpdateHriControlsEnabled(bool showHri)
        {
            DlgHriPosCombo.IsEnabled = showHri;
            DlgHriAlignCombo.IsEnabled = showHri;
            DlgHriOffsetYBox.IsEnabled = showHri;
            DlgHriOffsetXBox.IsEnabled = showHri;
            DlgHriFontSizeBox.IsEnabled = showHri;
            DlgHriFontFamilyCombo.IsEnabled = showHri;
            DlgHriBoldCheck.IsEnabled = showHri;
            DlgHriItalicCheck.IsEnabled = showHri;
            DlgHriHideCheckDigitCheck.IsEnabled = showHri;
            DlgHriShowStartStopCheck.IsEnabled = showHri;
            DlgHriGs1ParenCheck.IsEnabled = showHri;
        }

        private void PopulateBarcodeControls(BarcodeElement bcEl)
        {
            DlgSymbologyCombo.SelectedItem = ElementPropertyService.SymbologyOptions.FirstOrDefault(s => s.Value == bcEl.Symbology)
                ?? ElementPropertyService.SymbologyOptions[0];

            var isAutoFit = !bcEl.XDimensionMm.HasValue || bcEl.XDimensionMm.Value <= 0;
            DlgBarcodeAutoFitCheck.IsChecked = isAutoFit;

            var previewData = ResolveElementPreview();
            var metrics = BarcodeLayoutCalculator.CalculateLayout(bcEl, previewData);
            DlgBarcodeXDimBox.Text = (bcEl.XDimensionMm ?? metrics.EffectiveXDimensionMm).ToString("0.00##", CultureInfo.InvariantCulture);
            DlgBarcodeHeightBox.Text = BarcodeElement.Is2DSymbology(bcEl.Symbology)
                ? string.Empty
                : BarcodeLayoutCalculator.GetLocalBarHeightMm(bcEl).ToString("0.##", CultureInfo.InvariantCulture);
            DlgBarcodeDensityBox.Text = !BarcodeElement.Is2DSymbology(bcEl.Symbology) && metrics.DensityCpi.HasValue
                ? LocalizationService.TranslateRuntimeText($"{metrics.DensityCpi.Value:0.0} 字符/英寸")
                : string.Empty;

            DlgBarcodeRatioCombo.SelectedItem = BarcodeLayoutCalculator.SupportsWideToNarrowRatio(bcEl.Symbology)
                ? (ElementPropertyService.WideToNarrowRatioOptions.FirstOrDefault(
                    r => r.Value.HasValue && bcEl.WideToNarrowRatio.HasValue && Math.Abs(r.Value.Value - bcEl.WideToNarrowRatio.Value) < 0.05)
                    ?? ElementPropertyService.WideToNarrowRatioOptions[0])
                : ElementPropertyService.WideToNarrowRatioOptions[0];

            // QR Code
            DlgQrVersionCombo.SelectedItem = ElementPropertyService.QrVersionOptions.FirstOrDefault(v => v.Value == bcEl.QrVersion)
                ?? ElementPropertyService.QrVersionOptions[0];
            DlgQrMaskCombo.SelectedItem = ElementPropertyService.QrMaskOptions.FirstOrDefault(m => m.Value == bcEl.QrMaskPattern)
                ?? ElementPropertyService.QrMaskOptions[0];
            DlgQrStartModeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.FirstOrDefault(m => m.Value == bcEl.QrStartMode)
                ?? ElementPropertyService.QrStartModeOptions[0];
            DlgQrEcCombo.SelectedItem = ElementPropertyService.QrErrorCorrectionOptions.FirstOrDefault(e => e.Value == bcEl.QrErrorCorrection)
                ?? ElementPropertyService.QrErrorCorrectionOptions[1]; // M
            SyncQrEncodingComboDisplay(bcEl.QrStartMode, bcEl.TextEncoding);

            // Data Matrix / GS1 DataMatrix
            var dmSizeOpt = bcEl.DataMatrixShape == DataMatrixShapeMode.FixedSize
                ? ElementPropertyService.DataMatrixSizeOptions.FirstOrDefault(
                    o => o.Shape == DataMatrixShapeMode.FixedSize &&
                         ((o.FixedWidth == bcEl.DataMatrixFixedWidth && o.FixedHeight == bcEl.DataMatrixFixedHeight) ||
                          (o.FixedWidth == bcEl.DataMatrixFixedHeight && o.FixedHeight == bcEl.DataMatrixFixedWidth)))
                : ElementPropertyService.DataMatrixSizeOptions.FirstOrDefault(o => o.Shape == bcEl.DataMatrixShape);
            DlgDmSizeCombo.SelectedItem = dmSizeOpt ?? ElementPropertyService.DataMatrixSizeOptions[0];

            var effectiveDmPrefix = bcEl.Symbology == BarcodeSymbology.Gs1DataMatrix
                ? DataMatrixPrefixMode.Gs1Fnc1
                : bcEl.DataMatrixPrefix;
            DlgDmPrefixCombo.SelectedItem = ElementPropertyService.DataMatrixPrefixOptions.FirstOrDefault(p => p.Value == effectiveDmPrefix)
                ?? ElementPropertyService.DataMatrixPrefixOptions[0];
            DlgDmEncodingCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.FirstOrDefault(e => e.Value == bcEl.TextEncoding)
                ?? ElementPropertyService.BarcodeTextEncodingOptions[0];

            // PDF417
            DlgPdf417EcCombo.SelectedItem = ElementPropertyService.Pdf417ErrorCorrectionOptions.FirstOrDefault(e => e.Value == bcEl.Pdf417ErrorCorrectionLevel)
                ?? ElementPropertyService.Pdf417ErrorCorrectionOptions[0];
            DlgPdf417ColsCombo.SelectedItem = ElementPropertyService.Pdf417ColumnOptions.FirstOrDefault(c => c.Value == bcEl.Pdf417Columns)
                ?? ElementPropertyService.Pdf417ColumnOptions[0];
            DlgPdf417RowsCombo.SelectedItem = ElementPropertyService.Pdf417RowOptions.FirstOrDefault(r => r.Value == bcEl.Pdf417Rows)
                ?? ElementPropertyService.Pdf417RowOptions[0];
            DlgPdf417RowHeightCombo.SelectedItem = ElementPropertyService.Pdf417RowHeightOptions.FirstOrDefault(h => h.Value == bcEl.Pdf417RowHeightMultiplier)
                ?? ElementPropertyService.Pdf417RowHeightOptions[2]; // 3X
            DlgPdf417CompactCheck.IsChecked = bcEl.Pdf417Compact;
            DlgPdf417EncodingCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.FirstOrDefault(e => e.Value == bcEl.TextEncoding)
                ?? ElementPropertyService.BarcodeTextEncodingOptions[0];

            // 1D options
            DlgCode128CodeSetCombo.SelectedItem = ElementPropertyService.Code128CodeSetOptions.FirstOrDefault(c => c.Value == bcEl.Code128CodeSet)
                ?? ElementPropertyService.Code128CodeSetOptions[0];
            DlgCode39CharSetCombo.SelectedItem = ElementPropertyService.Code39CharSetOptions.FirstOrDefault(c => c.Value == bcEl.Code39FullAscii)
                ?? ElementPropertyService.Code39CharSetOptions[0];
            DlgCode39CheckDigitCheck.IsChecked = bcEl.Code39IncludeCheckDigit;
            DlgItf14BearerBarCombo.SelectedItem = ElementPropertyService.Itf14BearerBarOptions.FirstOrDefault(b => b.Value == bcEl.Itf14BearerBar)
                ?? ElementPropertyService.Itf14BearerBarOptions[0];
            DlgEanUpcExtendGuardCheck.IsChecked = bcEl.EanUpcExtendGuardBars;

            // T2.27 extended options
            DlgAztecEcPercentBox.Text = bcEl.AztecErrorCorrectionPercent.ToString(CultureInfo.InvariantCulture);
            DlgAztecLayersCombo.SelectedItem = ElementPropertyService.AztecLayersOptions.FirstOrDefault(l => l.Value == bcEl.AztecLayers)
                ?? ElementPropertyService.AztecLayersOptions[0];
            DlgAztecEncodingCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.FirstOrDefault(e => e.Value == bcEl.TextEncoding)
                ?? ElementPropertyService.BarcodeTextEncodingOptions[0];
            DlgItfIncludeCheckDigitCheck.IsChecked = bcEl.ItfIncludeCheckDigit;
            DlgCodabarStartCombo.SelectedItem = bcEl.CodabarStartChar.ToString();
            DlgCodabarStopCombo.SelectedItem = bcEl.CodabarStopChar.ToString();

            // HRI page
            DlgHriVisibilityCombo.SelectedIndex = bcEl.ShowHumanReadableText ? 0 : 1;
            DlgHriPosCombo.SelectedItem = ElementPropertyService.HriPositionOptions.FirstOrDefault(p => p.Value == bcEl.HriPosition)
                ?? ElementPropertyService.HriPositionOptions[0];
            DlgHriAlignCombo.SelectedItem = ElementPropertyService.BarcodeHriAlignmentOptions.FirstOrDefault(a => a.Value == bcEl.HriAlignment)
                ?? ElementPropertyService.BarcodeHriAlignmentOptions[0];
            DlgHriOffsetXBox.Text = bcEl.HriOffsetXMm.ToString("0.##", CultureInfo.InvariantCulture);
            DlgHriOffsetYBox.Text = bcEl.HriOffsetYMm.ToString("0.##", CultureInfo.InvariantCulture);
            DlgHriFontSizeBox.Text = bcEl.HriFontSizePt.ToString("0.##", CultureInfo.InvariantCulture);
            var hriOpts = ElementPropertyService.BuildFontFamilyOptions(bcEl.HriFontFamily, _fontChecker);
            DlgHriFontFamilyCombo.ItemsSource = hriOpts;
            DlgHriFontFamilyCombo.SelectedItem = hriOpts.FirstOrDefault(
                f => string.Equals(f.FamilyName, bcEl.HriFontFamily, StringComparison.OrdinalIgnoreCase))
                ?? hriOpts.FirstOrDefault();
            DlgHriBoldCheck.IsChecked = bcEl.HriIsBold;
            DlgHriItalicCheck.IsChecked = bcEl.HriIsItalic;
            DlgHriHideCheckDigitCheck.IsChecked = bcEl.HriHideCheckDigit;
            DlgHriShowStartStopCheck.IsChecked = bcEl.HriShowStartStop;
            DlgHriGs1ParenCheck.IsChecked = bcEl.HriGs1Parentheses;

            // T2.8-P2: Invert, BWR, Border & PrintMethod
            DlgBarcodeInvertCheck.IsChecked = bcEl.InvertColors;
            DlgBarcodeBwrBox.Text = bcEl.BarWidthReductionDots.ToString(CultureInfo.InvariantCulture);
            DlgBarcodeBorderEnabledCheck.IsChecked = bcEl.BorderEnabled;
            DlgBarcodeBorderWidthBox.Text = bcEl.BorderWidthMm.ToString("0.##", CultureInfo.InvariantCulture);
            DlgBarcodeBorderDashCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.FirstOrDefault(d => d.Value == bcEl.BorderDashStyle)
                ?? ElementPropertyService.ShapeDashStyleOptions[0];
            DlgBarcodeBorderCornerRadiusBox.Text = bcEl.BorderCornerRadiusMm.ToString("0.##", CultureInfo.InvariantCulture);
            DlgBarcodeBorderPaddingBox.Text = bcEl.BorderPaddingMm.ToString("0.##", CultureInfo.InvariantCulture);
            UpdateBarcodePrintMethodSummary(bcEl);

            UpdateBarcodeDynamicPanels(bcEl);
            UpdateHriControlsEnabled(bcEl.ShowHumanReadableText);
        }

        private void UpdateBarcodePrintMethodSummary(BarcodeElement bcEl)
        {
            if (bcEl.PrintMethod == BarcodePrintMethod.Native)
            {
                if (ZplCommandGenerator.CanUseNativeBarcodeCommand(bcEl, out _))
                {
                    DlgBarcodePrintMethodSummaryText.Text = "打印机原生条码指令（原生通道优先；Windows 驱动/预览/SDK 仍走 1bpp 光栅）";
                }
                else
                {
                    DlgBarcodePrintMethodSummaryText.Text = "打印机原生条码指令（当前配置在原生通道不兼容，将自动整对象回退 1bpp）";
                }
            }
            else
            {
                DlgBarcodePrintMethodSummaryText.Text = "图形光栅 1bpp（推荐，驱动全兼容）";
            }
        }

        private void SyncQrEncodingComboDisplay(QrStartMode mode, BarcodeTextEncoding storedEncoding)
        {
            BarcodeTextEncoding displayEnc = mode switch
            {
                QrStartMode.Binary => storedEncoding,
                QrStartMode.Kanji => BarcodeTextEncoding.ShiftJis,
                QrStartMode.Numeric or QrStartMode.Alphanumeric => BarcodeTextEncoding.Iso8859_1,
                _ => BarcodeTextEncoding.Utf8
            };
            DlgQrEncodingCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.FirstOrDefault(e => e.Value == displayEnc)
                ?? ElementPropertyService.BarcodeTextEncodingOptions[0];
            DlgQrEncodingCombo.IsEnabled = mode == QrStartMode.Binary;
        }

        private void UpdateBarcodeDynamicPanels(BarcodeElement bcEl)
        {
            var is2D = BarcodeElement.Is2DSymbology(bcEl.Symbology);
            var isAutoFit = DlgBarcodeAutoFitCheck.IsChecked == true;

            DlgBarcodeXDimBox.IsEnabled = !isAutoFit;
            DlgBarcodeXDimDecBtn.IsEnabled = !isAutoFit;
            DlgBarcodeXDimIncBtn.IsEnabled = !isAutoFit;
            DlgBarcodeRatioCombo.IsEnabled = BarcodeLayoutCalculator.SupportsWideToNarrowRatio(bcEl.Symbology);
            DlgBarcodeDensityBox.IsEnabled = !is2D;
            DlgBarcodeHeightBox.IsEnabled = !is2D;
            DlgBarcodeBwrBox.IsEnabled = !is2D;

            var borderEnabled = DlgBarcodeBorderEnabledCheck.IsChecked == true;
            DlgBarcodeBorderWidthBox.IsEnabled = borderEnabled;
            DlgBarcodeBorderDashCombo.IsEnabled = borderEnabled;
            DlgBarcodeBorderCornerRadiusBox.IsEnabled = borderEnabled;
            DlgBarcodeBorderPaddingBox.IsEnabled = borderEnabled;

            PanelQrOptions.Visibility = Visibility.Collapsed;
            PanelDmOptions.Visibility = Visibility.Collapsed;
            PanelPdf417Options.Visibility = Visibility.Collapsed;
            PanelCode128Options.Visibility = Visibility.Collapsed;
            PanelCode39Options.Visibility = Visibility.Collapsed;
            PanelItf14Options.Visibility = Visibility.Collapsed;
            PanelEanUpcOptions.Visibility = Visibility.Collapsed;
            PanelAztecOptions.Visibility = Visibility.Collapsed;
            PanelInterleaved2Of5Options.Visibility = Visibility.Collapsed;
            PanelCodabarOptions.Visibility = Visibility.Collapsed;

            switch (bcEl.Symbology)
            {
                case BarcodeSymbology.QrCode:
                case BarcodeSymbology.Gs1QrCode:
                    PanelQrOptions.Visibility = Visibility.Visible;
                    DlgQrEncodingCombo.IsEnabled = bcEl.QrStartMode == QrStartMode.Binary;
                    break;
                case BarcodeSymbology.Aztec:
                    PanelAztecOptions.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.DataMatrix:
                case BarcodeSymbology.Gs1DataMatrix:
                    PanelDmOptions.Visibility = Visibility.Visible;
                    DlgDmPrefixCombo.IsEnabled = bcEl.Symbology == BarcodeSymbology.DataMatrix;
                    break;
                case BarcodeSymbology.Pdf417:
                    PanelPdf417Options.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.Code128:
                case BarcodeSymbology.Gs1_128:
                    PanelCode128Options.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.Code39:
                    PanelCode39Options.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.Itf14:
                    PanelItf14Options.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.Interleaved2Of5:
                    PanelInterleaved2Of5Options.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.Codabar:
                    PanelCodabarOptions.Visibility = Visibility.Visible;
                    break;
                case BarcodeSymbology.Ean13:
                case BarcodeSymbology.Ean8:
                case BarcodeSymbology.UpcA:
                case BarcodeSymbology.UpcE:
                    PanelEanUpcOptions.Visibility = Visibility.Visible;
                    break;
            }

            // HRI symbology-specific checkboxes
            var showHideCheck = bcEl.Symbology is BarcodeSymbology.Code39 or BarcodeSymbology.Itf14
                or BarcodeSymbology.Interleaved2Of5
                or BarcodeSymbology.Ean13 or BarcodeSymbology.Ean8 or BarcodeSymbology.UpcA or BarcodeSymbology.UpcE;
            var showStartStop = bcEl.Symbology is BarcodeSymbology.Code39 or BarcodeSymbology.Codabar;
            var showGs1Paren = bcEl.Symbology is BarcodeSymbology.Gs1_128 or BarcodeSymbology.Gs1DataMatrix or BarcodeSymbology.Gs1QrCode;

            DlgHriHideCheckDigitCheck.Visibility = showHideCheck ? Visibility.Visible : Visibility.Collapsed;
            DlgHriShowStartStopCheck.Visibility = showStartStop ? Visibility.Visible : Visibility.Collapsed;
            DlgHriGs1ParenCheck.Visibility = showGs1Paren ? Visibility.Visible : Visibility.Collapsed;
            PanelHriSpecialOptions.Visibility = (showHideCheck || showStartStop || showGs1Paren)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        internal bool CommitBarcodeDetailsForTest() => CommitBarcodeDetailsLive();

        private bool CommitBarcodeDetailsLive(bool symbologyChanged = false)
        {
            if (_isLoading || _isSyncing) return false;
            if (Element is not BarcodeElement bc) return false;

            DialogErrorBanner.Visibility = Visibility.Collapsed;

            var newSymbology = (DlgSymbologyCombo.SelectedItem as SymbologyOptionItem)?.Value ?? bc.Symbology;
            var actualSymbologyChanged = symbologyChanged || newSymbology != bc.Symbology;
            var enteringGs1 = newSymbology != bc.Symbology &&
                newSymbology is BarcodeSymbology.Gs1_128 or BarcodeSymbology.Gs1DataMatrix or BarcodeSymbology.Gs1QrCode;
            var oldIs2D = BarcodeElement.Is2DSymbology(bc.Symbology);
            var newIs2D = BarcodeElement.Is2DSymbology(newSymbology);

            var isAutoFit = DlgBarcodeAutoFitCheck.IsChecked == true;
            double? newXDim = null;
            if (!isAutoFit)
            {
                if (!double.TryParse(DlgBarcodeXDimBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedX) ||
                    !double.IsFinite(parsedX) || parsedX <= 0 || parsedX > 50.0)
                {
                    ShowError("尺寸(X) 必须为大于 0 且不超过 50 mm 的有效数值。");
                    return false;
                }
                newXDim = Math.Round(parsedX, 2, MidpointRounding.AwayFromZero);
            }

            var newHeight = BarcodeLayoutCalculator.GetLocalBarHeightMm(bc);
            if (!newIs2D && !actualSymbologyChanged)
            {
                if (!double.TryParse(DlgBarcodeHeightBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedH) ||
                    !double.IsFinite(parsedH) || parsedH <= 0)
                {
                    ShowError("条码高度(H) 必须为大于 0 的有效数值。");
                    return false;
                }
                newHeight = Math.Round(parsedH, 2, MidpointRounding.AwayFromZero);
            }

            var showHri = DlgHriVisibilityCombo.SelectedIndex == 0;
            if (actualSymbologyChanged && oldIs2D != newIs2D)
            {
                showHri = !newIs2D;
                if (newXDim.HasValue)
                {
                    if (newIs2D && Math.Abs(newXDim.Value - BarcodeLayoutCalculator.Default1DXDimensionMm) < 0.005)
                    {
                        newXDim = BarcodeLayoutCalculator.Default2DXDimensionMm;
                    }
                    else if (!newIs2D && Math.Abs(newXDim.Value - BarcodeLayoutCalculator.Default2DXDimensionMm) < 0.005)
                    {
                        newXDim = BarcodeLayoutCalculator.Default1DXDimensionMm;
                    }
                }
                if (!newIs2D && newHeight < 5.0)
                {
                    newHeight = BarcodeLayoutCalculator.Default1DHeightMm;
                }
            }

            var hriFontSize = bc.HriFontSizePt;
            var hriFontFamily = bc.HriFontFamily;
            if (showHri)
            {
                if (!double.TryParse(DlgHriFontSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedHriPt) ||
                    !double.IsFinite(parsedHriPt) || parsedHriPt <= 0)
                {
                    ShowError("HRI 字号（pt）必须为大于 0 的有效数值。");
                    return false;
                }
                var fam = (DlgHriFontFamilyCombo.SelectedItem as FontFamilyOptionItem)?.FamilyName?.Trim();
                if (string.IsNullOrEmpty(fam))
                {
                    ShowError("请选择 HRI 字体。");
                    return false;
                }
                hriFontSize = parsedHriPt;
                hriFontFamily = fam!;
            }

            if (!double.TryParse(DlgHriOffsetXBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hriOffsetX) || !double.IsFinite(hriOffsetX) ||
                !double.TryParse(DlgHriOffsetYBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hriOffsetY) || !double.IsFinite(hriOffsetY))
            {
                ShowError("HRI 偏移必须为有效毫米数值。");
                return false;
            }

            // T2.8-P2 validation: BWR & Border
            var bwrDots = 0;
            if (!newIs2D)
            {
                if (!int.TryParse(DlgBarcodeBwrBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out bwrDots) || bwrDots < 0)
                {
                    ShowError("条宽削减（BWR）点数必须为不小于 0 的整数。");
                    return false;
                }
            }

            var borderEnabled = DlgBarcodeBorderEnabledCheck.IsChecked == true;
            if (!double.TryParse(DlgBarcodeBorderWidthBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var borderWidthMm) ||
                !double.IsFinite(borderWidthMm) || borderWidthMm < 0)
            {
                ShowError("边框线宽必须为不小于 0 的有效毫米数值。");
                return false;
            }
            if (borderEnabled && borderWidthMm <= 0)
            {
                ShowError("启用边框时，边框线宽必须大于 0 mm。");
                return false;
            }

            if (!double.TryParse(DlgBarcodeBorderPaddingBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var borderPaddingMm) ||
                !double.IsFinite(borderPaddingMm) || borderPaddingMm < 0)
            {
                ShowError("边框内边距必须为不小于 0 的有效毫米数值。");
                return false;
            }

            if (!double.TryParse(DlgBarcodeBorderCornerRadiusBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var borderRadiusMm) ||
                !double.IsFinite(borderRadiusMm) || borderRadiusMm < 0)
            {
                ShowError("边框圆角半径必须为不小于 0 的有效毫米数值。");
                return false;
            }

            var borderDashStyle = (DlgBarcodeBorderDashCombo.SelectedItem as ShapeDashStyleOptionItem)?.Value ?? ShapeDashStyle.Solid;
            var invertColors = DlgBarcodeInvertCheck.IsChecked == true;

            var aztecEcPercent = bc.AztecErrorCorrectionPercent;
            if (!actualSymbologyChanged && newSymbology == BarcodeSymbology.Aztec)
            {
                if (!int.TryParse(DlgAztecEcPercentBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out aztecEcPercent) ||
                    aztecEcPercent < 5 || aztecEcPercent > 95)
                {
                    ShowError("Aztec 纠错百分比必须为 5 到 95 之间的整数。");
                    return false;
                }
            }

            var qrStartMode = (DlgQrStartModeCombo.SelectedItem as QrStartModeOptionItem)?.Value ?? QrStartMode.Auto;
            var textEncoding = actualSymbologyChanged
                ? bc.TextEncoding
                : newSymbology switch
                {
                    BarcodeSymbology.QrCode or BarcodeSymbology.Gs1QrCode => bc.QrStartMode == QrStartMode.Binary && qrStartMode == QrStartMode.Binary
                        ? ((DlgQrEncodingCombo.SelectedItem as BarcodeTextEncodingOptionItem)?.Value ?? bc.TextEncoding)
                        : bc.TextEncoding,
                    BarcodeSymbology.Aztec =>
                        (DlgAztecEncodingCombo.SelectedItem as BarcodeTextEncodingOptionItem)?.Value ?? bc.TextEncoding,
                    BarcodeSymbology.DataMatrix or BarcodeSymbology.Gs1DataMatrix =>
                        (DlgDmEncodingCombo.SelectedItem as BarcodeTextEncodingOptionItem)?.Value ?? bc.TextEncoding,
                    BarcodeSymbology.Pdf417 =>
                        (DlgPdf417EncodingCombo.SelectedItem as BarcodeTextEncodingOptionItem)?.Value ?? bc.TextEncoding,
                    _ => bc.TextEncoding
                };

            var dmSize = DlgDmSizeCombo.SelectedItem as DataMatrixSizeOptionItem;

            _onBeforeMutate();
            bc.Symbology = newSymbology;
            bc.XDimensionMm = newXDim;
            bc.WideToNarrowRatio = BarcodeLayoutCalculator.SupportsWideToNarrowRatio(newSymbology)
                ? (DlgBarcodeRatioCombo.SelectedItem as NullableDoubleOptionItem)?.Value
                : null;
            BarcodeLayoutCalculator.SetLocalBarHeightMm(bc, newHeight);

            // QR Code
            bc.QrVersion = (DlgQrVersionCombo.SelectedItem as NullableIntOptionItem)?.Value;
            bc.QrModel = 2;
            bc.QrMaskPattern = (DlgQrMaskCombo.SelectedItem as NullableIntOptionItem)?.Value;
            bc.QrStartMode = qrStartMode;
            bc.QrErrorCorrection = (DlgQrEcCombo.SelectedItem as QrErrorCorrectionOptionItem)?.Value ?? QrErrorCorrectionLevel.M;
            bc.TextEncoding = textEncoding;

            // Data Matrix
            if (dmSize != null)
            {
                bc.DataMatrixShape = dmSize.Shape;
                bc.DataMatrixFixedWidth = dmSize.FixedWidth;
                bc.DataMatrixFixedHeight = dmSize.FixedHeight;
            }
            bc.DataMatrixPrefix = newSymbology == BarcodeSymbology.Gs1DataMatrix
                ? DataMatrixPrefixMode.Gs1Fnc1
                : ((DlgDmPrefixCombo.SelectedItem as DataMatrixPrefixOptionItem)?.Value ?? DataMatrixPrefixMode.None);

            // PDF417
            bc.Pdf417ErrorCorrectionLevel = (DlgPdf417EcCombo.SelectedItem as NullableIntOptionItem)?.Value;
            bc.Pdf417Columns = (DlgPdf417ColsCombo.SelectedItem as NullableIntOptionItem)?.Value;
            bc.Pdf417Rows = (DlgPdf417RowsCombo.SelectedItem as NullableIntOptionItem)?.Value;
            bc.Pdf417RowHeightMultiplier = (DlgPdf417RowHeightCombo.SelectedItem as IntOptionItem)?.Value ?? 3;
            bc.Pdf417Compact = DlgPdf417CompactCheck.IsChecked == true;

            // 1D options
            bc.Code128CodeSet = (DlgCode128CodeSetCombo.SelectedItem as Code128CodeSetOptionItem)?.Value ?? Code128CodeSetMode.Auto;
            bc.Code39FullAscii = (DlgCode39CharSetCombo.SelectedItem as BoolOptionItem)?.Value ?? false;
            bc.Code39IncludeCheckDigit = DlgCode39CheckDigitCheck.IsChecked == true;
            bc.Itf14BearerBar = (DlgItf14BearerBarCombo.SelectedItem as Itf14BearerBarOptionItem)?.Value ?? Itf14BearerBarMode.None;
            bc.EanUpcExtendGuardBars = DlgEanUpcExtendGuardCheck.IsChecked == true;

            // T2.27 extended options
            bc.AztecErrorCorrectionPercent = aztecEcPercent;
            bc.AztecLayers = (DlgAztecLayersCombo.SelectedItem as NullableIntOptionItem)?.Value;
            bc.ItfIncludeCheckDigit = DlgItfIncludeCheckDigitCheck.IsChecked == true;
            if (DlgCodabarStartCombo.SelectedItem is string cbStartStr && cbStartStr.Length == 1)
            {
                bc.CodabarStartChar = cbStartStr[0];
            }
            if (DlgCodabarStopCombo.SelectedItem is string cbStopStr && cbStopStr.Length == 1)
            {
                bc.CodabarStopChar = cbStopStr[0];
            }

            // HRI
            bc.ShowHumanReadableText = showHri;
            bc.HriPosition = (DlgHriPosCombo.SelectedItem as HriPositionOptionItem)?.Value ?? HriPosition.Bottom;
            bc.HriAlignment = (DlgHriAlignCombo.SelectedItem as BarcodeHriAlignmentOptionItem)?.Value ?? BarcodeHriAlignment.Center;
            bc.HriOffsetXMm = Math.Round(hriOffsetX, 2, MidpointRounding.AwayFromZero);
            bc.HriOffsetYMm = Math.Round(hriOffsetY, 2, MidpointRounding.AwayFromZero);
            bc.HriFontSizePt = hriFontSize;
            bc.HriFontFamily = hriFontFamily;
            bc.HriIsBold = DlgHriBoldCheck.IsChecked == true;
            bc.HriIsItalic = DlgHriItalicCheck.IsChecked == true;
            bc.HriHideCheckDigit = DlgHriHideCheckDigitCheck.IsChecked == true;
            bc.HriShowStartStop = DlgHriShowStartStopCheck.IsChecked == true;
            bc.HriGs1Parentheses = enteringGs1 ? true : (DlgHriGs1ParenCheck.IsChecked == true);

            // T2.8-P2: Invert, BWR, Border
            bc.InvertColors = invertColors;
            bc.BarWidthReductionDots = newIs2D ? 0 : bwrDots;
            bc.BorderEnabled = borderEnabled;
            bc.BorderWidthMm = Math.Round(borderWidthMm, 2, MidpointRounding.AwayFromZero);
            bc.BorderDashStyle = borderDashStyle;
            bc.BorderCornerRadiusMm = Math.Round(borderRadiusMm, 2, MidpointRounding.AwayFromZero);
            bc.BorderPaddingMm = Math.Round(borderPaddingMm, 2, MidpointRounding.AwayFromZero);

            // Fixed X-dimension drives bounding box W (and H for 2D), respecting 90°/270° rotation
            if (bc.XDimensionMm.HasValue && bc.XDimensionMm.Value > 0)
            {
                var metrics = BarcodeLayoutCalculator.CalculateLayout(bc, ResolveElementPreview());
                BarcodeLayoutCalculator.ApplyNaturalCanvasBounds(bc, metrics);
            }

            // Clamp corner radius check against final bounding box (reject over-half-short-side)
            if (bc.BorderCornerRadiusMm > 0)
            {
                var maxRadius = Math.Min(bc.WidthMm, bc.HeightMm) / 2.0;
                if (bc.BorderCornerRadiusMm > maxRadius + 1e-9)
                {
                    bc.BorderCornerRadiusMm = Math.Round(Math.Max(0, maxRadius), 2, MidpointRounding.AwayFromZero);
                    ShowError($"边框圆角半径不能超过外框短边的一半（最大 {maxRadius:0.##} mm），已自动限制。");
                }
            }

            _onMutated();

            _isLoading = true;
            try
            {
                DlgWBox.Text = bc.WidthMm.ToString("0.##", CultureInfo.InvariantCulture);
                DlgHBox.Text = bc.HeightMm.ToString("0.##", CultureInfo.InvariantCulture);
                PopulateBarcodeControls(bc);
            }
            finally
            {
                _isLoading = false;
            }

            DialogStatusText.Text = "已实时生效（支持 Ctrl+Z 撤销）";
            return true;
        }

        private void OnBarcodeSymbologyCommit(object sender, EventArgs e) => CommitBarcodeDetailsLive(symbologyChanged: true);

        private void OnBarcodeSymbologySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (sender is ComboBox cb && (cb.IsDropDownOpen || cb.IsKeyboardFocusWithin))
            {
                CommitBarcodeDetailsLive(symbologyChanged: true);
            }
        }

        private void OnBarcodeXDimStepClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing || Element is not BarcodeElement) return;
            if (sender is Button btn &&
                double.TryParse(btn.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var delta) &&
                double.TryParse(DlgBarcodeXDimBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cur))
            {
                var next = Math.Max(BarcodeLayoutCalculator.MinXDimensionMm, Math.Min(BarcodeLayoutCalculator.MaxXDimensionMm, Math.Round(cur + delta, 2, MidpointRounding.AwayFromZero)));
                DlgBarcodeXDimBox.Text = next.ToString("0.00##", CultureInfo.InvariantCulture);
                CommitBarcodeDetailsLive();
            }
        }

        private void OnBarcodeAutoFitClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing || Element is not BarcodeElement bc) return;
            var autoFit = DlgBarcodeAutoFitCheck.IsChecked == true;
            if (!autoFit && (!double.TryParse(DlgBarcodeXDimBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cur) || cur <= 0))
            {
                var defX = BarcodeElement.Is2DSymbology(bc.Symbology)
                    ? BarcodeLayoutCalculator.Default2DXDimensionMm
                    : BarcodeLayoutCalculator.Default1DXDimensionMm;
                DlgBarcodeXDimBox.Text = defX.ToString("0.00##", CultureInfo.InvariantCulture);
            }
            CommitBarcodeDetailsLive();
        }

        private void OnBarcodeDetailTextCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitBarcodeDetailsLive();

        private void OnBarcodeDetailTextKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitBarcodeDetailsLive();
            }
        }

        private void OnBarcodeDetailComboCommit(object sender, EventArgs e) => CommitBarcodeDetailsLive();

        private void OnBarcodeDetailComboSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (sender is ComboBox cb && (cb.IsDropDownOpen || cb.IsKeyboardFocusWithin))
            {
                CommitBarcodeDetailsLive();
            }
        }

        private void OnBarcodeDetailCheckClick(object sender, RoutedEventArgs e) => CommitBarcodeDetailsLive();

        private void OnBarcodeBorderEnabledClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing || Element is not BarcodeElement) return;
            var enabled = DlgBarcodeBorderEnabledCheck.IsChecked == true;
            if (enabled && (!double.TryParse(DlgBarcodeBorderWidthBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) || w <= 0))
            {
                DlgBarcodeBorderWidthBox.Text = "0.3";
            }
            CommitBarcodeDetailsLive();
        }

        private void OnBarcodePrintMethodClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing || Element is not BarcodeElement bc) return;
            var dlg = new BarcodePrintMethodDialog(bc) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                ApplyBarcodePrintMethod(dlg.SelectedPrintMethod);
            }
        }

        internal void ApplyBarcodePrintMethodForTest(BarcodePrintMethod method) => ApplyBarcodePrintMethod(method);

        private void ApplyBarcodePrintMethod(BarcodePrintMethod method)
        {
            if (Element is not BarcodeElement bc) return;
            if (bc.PrintMethod == method) return;

            _onBeforeMutate();
            bc.PrintMethod = method;
            _onMutated();

            _isLoading = true;
            try
            {
                UpdateBarcodePrintMethodSummary(bc);
            }
            finally
            {
                _isLoading = false;
            }

            DialogStatusText.Text = "已实时生效（支持 Ctrl+Z 撤销）";
        }

        private void OnHriVisibilityCommit(object sender, EventArgs e)
        {
            UpdateHriControlsEnabled(DlgHriVisibilityCombo.SelectedIndex == 0);
            CommitBarcodeDetailsLive();
        }

        private void OnHriVisibilitySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (sender is ComboBox cb && (cb.IsDropDownOpen || cb.IsKeyboardFocusWithin))
            {
                UpdateHriControlsEnabled(DlgHriVisibilityCombo.SelectedIndex == 0);
                CommitBarcodeDetailsLive();
            }
        }

        private void PopulateShapeControls(RectElement rectEl)
        {
            DlgShapeKindCombo.SelectedItem = ElementPropertyService.ShapeKindOptions.FirstOrDefault(k => k.Value == rectEl.ShapeKind)
                ?? ElementPropertyService.ShapeKindOptions[0];
            DlgRectThicknessBox.Text = rectEl.StrokeThicknessMm.ToString("0.##", CultureInfo.InvariantCulture);
            DlgShapeDashStyleCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.FirstOrDefault(d => d.Value == rectEl.DashStyle)
                ?? ElementPropertyService.ShapeDashStyleOptions[0];

            DlgRectCornerRadiusBox.Text = rectEl.CornerRadiusMm.ToString("0.##", CultureInfo.InvariantCulture);
            DlgShapeSidesBox.Text = (rectEl.Sides ?? ShapeLibraryCatalog.GetDefaultSides(rectEl.ShapeKind)).ToString(CultureInfo.InvariantCulture);
            DlgShapeInnerRatioBox.Text = (rectEl.InnerRatio ?? ShapeLibraryCatalog.GetDefaultInnerRatio(rectEl.ShapeKind)).ToString("0.##", CultureInfo.InvariantCulture);

            if (ShapeLibraryCatalog.TryGetAdjustRatio1Range(rectEl.ShapeKind, out _, out _, out var def1))
            {
                DlgShapeAdjust1Box.Text = (rectEl.AdjustRatio1 ?? def1).ToString("0.##", CultureInfo.InvariantCulture);
            }
            if (ShapeLibraryCatalog.TryGetAdjustRatio2Range(rectEl.ShapeKind, out _, out _, out var def2))
            {
                DlgShapeAdjust2Box.Text = (rectEl.AdjustRatio2 ?? def2).ToString("0.##", CultureInfo.InvariantCulture);
            }

            DlgShapeDoubleArrowCheck.IsChecked = rectEl.IsDoubleArrow;
            DlgShapeArcStartBox.Text = (rectEl.ArcStartAngleDeg ?? ShapeLibraryCatalog.DefaultArcStartAngleDeg).ToString("0.##", CultureInfo.InvariantCulture);
            DlgShapeArcSweepBox.Text = (rectEl.ArcSweepAngleDeg ?? ShapeLibraryCatalog.DefaultArcSweepAngleDeg).ToString("0.##", CultureInfo.InvariantCulture);
            DlgShapeArcClosureCombo.SelectedItem = ElementPropertyService.ShapeArcClosureOptions.FirstOrDefault(c => c.Value == rectEl.ArcClosure)
                ?? ElementPropertyService.ShapeArcClosureOptions[0];

            UpdateShapeDynamicPanels(rectEl.ShapeKind, rectEl.ArcClosure, rectEl.IsFilled);
            RefreshShapePreview(rectEl);
        }

        private void UpdateShapeDynamicPanels(ShapeKind kind, ShapeArcClosure arcClosure, bool isFilled)
        {
            var spec = ElementPropertyService.GetShapeParameterUiSpec(kind);

            DlgRectCornerRadiusPanel.Visibility = spec.UsesCornerRadius ? Visibility.Visible : Visibility.Collapsed;
            if (spec.CornerRadiusLabel != null) DlgRectCornerRadiusLabel.Text = spec.CornerRadiusLabel;

            DlgShapeSidesPanel.Visibility = spec.UsesSides ? Visibility.Visible : Visibility.Collapsed;
            if (spec.SidesLabel != null) DlgShapeSidesLabel.Text = spec.SidesLabel;

            DlgShapeInnerRatioPanel.Visibility = spec.UsesInnerRatio ? Visibility.Visible : Visibility.Collapsed;
            if (spec.InnerRatioLabel != null) DlgShapeInnerRatioLabel.Text = spec.InnerRatioLabel;
            DlgShapeSidesInnerRow.Visibility = (spec.UsesSides || spec.UsesInnerRatio) ? Visibility.Visible : Visibility.Collapsed;

            DlgShapeAdjust1Panel.Visibility = spec.UsesAdjustRatio1 ? Visibility.Visible : Visibility.Collapsed;
            if (spec.AdjustRatio1Label != null) DlgShapeAdjust1Label.Text = spec.AdjustRatio1Label;

            DlgShapeAdjust2Panel.Visibility = spec.UsesAdjustRatio2 ? Visibility.Visible : Visibility.Collapsed;
            if (spec.AdjustRatio2Label != null) DlgShapeAdjust2Label.Text = spec.AdjustRatio2Label;
            DlgShapeAdjustRow.Visibility = (spec.UsesAdjustRatio1 || spec.UsesAdjustRatio2) ? Visibility.Visible : Visibility.Collapsed;

            DlgShapeDoubleArrowCheck.Visibility = spec.UsesDoubleArrow ? Visibility.Visible : Visibility.Collapsed;
            DlgShapeArcPanel.Visibility = spec.UsesArcAngles ? Visibility.Visible : Visibility.Collapsed;
            DlgShapeGeometryHintText.Text = spec.HintText;

            var supportsFill = RectElement.ShapeSupportsFill(kind, arcClosure);
            DlgShapeFillSolidRadio.IsEnabled = supportsFill;
            DlgShapeFillNoneRadio.IsChecked = !supportsFill || !isFilled;
            DlgShapeFillSolidRadio.IsChecked = supportsFill && isFilled;
            DlgShapeFillDisabledHint.Visibility = supportsFill ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshShapePreview(RectElement rectEl)
        {
            if (DlgShapePreviewImage == null) return;
            try
            {
                var maxDim = Math.Max(rectEl.WidthMm, rectEl.HeightMm);
                var scale = maxDim > 26.0 ? 26.0 / maxDim : (maxDim < 8.0 && maxDim > 0 ? 12.0 / maxDim : 1.0);
                var previewEl = new RectElement
                {
                    WidthMm = Math.Max(4.0, rectEl.WidthMm * scale),
                    HeightMm = Math.Max(4.0, rectEl.HeightMm * scale),
                    Rotation = rectEl.Rotation,
                    StrokeThicknessMm = rectEl.StrokeThicknessMm,
                    CornerRadiusMm = rectEl.CornerRadiusMm * scale,
                    ShapeKind = rectEl.ShapeKind,
                    DashStyle = rectEl.DashStyle,
                    IsFilled = rectEl.IsFilled,
                    InnerRatio = rectEl.InnerRatio,
                    AdjustRatio1 = rectEl.AdjustRatio1,
                    AdjustRatio2 = rectEl.AdjustRatio2,
                    Sides = rectEl.Sides,
                    ArcStartAngleDeg = rectEl.ArcStartAngleDeg,
                    ArcSweepAngleDeg = rectEl.ArcSweepAngleDeg,
                    ArcClosure = rectEl.ArcClosure,
                    IsDoubleArrow = rectEl.IsDoubleArrow
                };

                using var skBitmap = SkiaLabelRenderer.RenderShapeElement1bpp(previewEl, 203);
                using var skImage = SKImage.FromBitmap(skBitmap);
                using var pngData = skImage.Encode(SKEncodedImageFormat.Png, 100);
                using var ms = new MemoryStream();
                pngData.SaveTo(ms);
                ms.Position = 0;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                DlgShapePreviewImage.Source = bmp;
            }
            catch
            {
                DlgShapePreviewImage.Source = null;
            }
        }

        private void OnDlgShapeKindCommit(object sender, EventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (DlgShapeKindCombo.SelectedItem is not ShapeKindOptionItem opt) return;
            PrepareDialogDefaultsForShapeKind(opt.Value);
            ApplyChangesLive();
        }

        private void OnDlgShapeKindSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (DlgShapeKindCombo.IsDropDownOpen || DlgShapeKindCombo.IsKeyboardFocusWithin)
            {
                OnDlgShapeKindCommit(sender, e);
            }
        }

        private void PrepareDialogDefaultsForShapeKind(ShapeKind newKind)
        {
            var prev = _isLoading;
            _isLoading = true;
            try
            {
                if (newKind == ShapeKind.RoundedRectangle || newKind == ShapeKind.ChamferedRectangle)
                {
                    if (!double.TryParse(DlgRectCornerRadiusBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) || r <= 0)
                    {
                        DlgRectCornerRadiusBox.Text = "2";
                    }
                }
                DlgShapeSidesBox.Text = ShapeLibraryCatalog.GetDefaultSides(newKind).ToString(CultureInfo.InvariantCulture);
                DlgShapeInnerRatioBox.Text = ShapeLibraryCatalog.GetDefaultInnerRatio(newKind).ToString("0.##", CultureInfo.InvariantCulture);
                if (ShapeLibraryCatalog.TryGetAdjustRatio1Range(newKind, out _, out _, out var def1))
                {
                    DlgShapeAdjust1Box.Text = def1.ToString("0.##", CultureInfo.InvariantCulture);
                }
                if (ShapeLibraryCatalog.TryGetAdjustRatio2Range(newKind, out _, out _, out var def2))
                {
                    DlgShapeAdjust2Box.Text = def2.ToString("0.##", CultureInfo.InvariantCulture);
                }
                if (newKind == ShapeKind.Arc)
                {
                    DlgShapeArcStartBox.Text = ShapeLibraryCatalog.DefaultArcStartAngleDeg.ToString("0.##", CultureInfo.InvariantCulture);
                    DlgShapeArcSweepBox.Text = ShapeLibraryCatalog.DefaultArcSweepAngleDeg.ToString("0.##", CultureInfo.InvariantCulture);
                    DlgShapeArcClosureCombo.SelectedItem = ElementPropertyService.ShapeArcClosureOptions[0];
                }
                var closure = (DlgShapeArcClosureCombo.SelectedItem as ShapeArcClosureOptionItem)?.Value ?? ShapeArcClosure.Chord;
                UpdateShapeDynamicPanels(newKind, closure, DlgShapeFillSolidRadio.IsChecked == true);
            }
            finally
            {
                _isLoading = prev;
            }
        }

        private void OnDlgShapeArcClosureCommit(object sender, EventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            var kind = (DlgShapeKindCombo.SelectedItem as ShapeKindOptionItem)?.Value ?? ShapeKind.Arc;
            var closure = (DlgShapeArcClosureCombo.SelectedItem as ShapeArcClosureOptionItem)?.Value ?? ShapeArcClosure.Chord;
            UpdateShapeDynamicPanels(kind, closure, DlgShapeFillSolidRadio.IsChecked == true);
            ApplyChangesLive();
        }

        private void OnDlgShapeArcClosureSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (DlgShapeArcClosureCombo.IsDropDownOpen || DlgShapeArcClosureCombo.IsKeyboardFocusWithin)
            {
                OnDlgShapeArcClosureCommit(sender, e);
            }
        }

        private void OnDlgShapeFillModeClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            ApplyChangesLive();
        }

        internal bool ApplyChangesForTest() => ApplyChangesLive();

        /// <summary>Applies position / style properties (data source substrings are committed separately).</summary>
        private bool ApplyChangesLive()
        {
            if (_isLoading) return false;
            var el = Element;
            if (el == null) return false;

            DialogErrorBanner.Visibility = Visibility.Collapsed;

            var rotation = DlgRotationCombo.SelectedIndex switch
            {
                1 => RotationDegrees.Deg90,
                2 => RotationDegrees.Deg180,
                3 => RotationDegrees.Deg270,
                _ => RotationDegrees.Deg0
            };

            var input = new ElementPropertyEditInput(
                XText: DlgXBox.Text,
                YText: DlgYBox.Text,
                WText: DlgWBox.Text,
                HText: DlgHBox.Text,
                Rotation: rotation,
                FontFamily: (DlgFontFamilyCombo.SelectedItem as FontFamilyOptionItem)?.FamilyName,
                FontSizePtText: DlgFontSizeBox.Text,
                IsBold: DlgBoldCheck.IsChecked == true,
                IsItalic: DlgItalicCheck.IsChecked == true,
                Alignment: (DlgTextAlignCombo.SelectedItem as TextAlignmentOptionItem)?.Value ?? LabelCraft.Core.Models.TextAlignment.Left,
                LineSpacingText: DlgLineSpacingBox.Text,
                WordWrap: DlgWordWrapCheck.IsChecked == true,
                Symbology: (DlgSymbologyCombo.SelectedItem as SymbologyOptionItem)?.Value ?? BarcodeSymbology.Code128,
                ShowHumanReadableText: DlgHriVisibilityCombo.SelectedIndex == 0,
                HriPosition: (DlgHriPosCombo.SelectedItem as HriPositionOptionItem)?.Value ?? HriPosition.Bottom,
                HriFontSizePtText: DlgHriFontSizeBox.Text,
                HriFontFamily: (DlgHriFontFamilyCombo.SelectedItem as FontFamilyOptionItem)?.FamilyName,
                KeepAspectRatio: DlgKeepAspectCheck.IsChecked == true,
                LineIsHorizontal: (DlgLineOrientationCombo.SelectedItem as LineOrientationOptionItem)?.IsHorizontal ?? true,
                LineStrokeThicknessText: DlgLineThicknessBox.Text,
                RectStrokeThicknessText: DlgRectThicknessBox.Text,
                RectCornerRadiusText: DlgRectCornerRadiusPanel.Visibility == Visibility.Visible ? DlgRectCornerRadiusBox.Text : null,
                RectShapeKind: (DlgShapeKindCombo.SelectedItem as ShapeKindOptionItem)?.Value,
                RectDashStyle: (DlgShapeDashStyleCombo.SelectedItem as ShapeDashStyleOptionItem)?.Value,
                RectIsFilled: DlgShapeFillSolidRadio.IsChecked == true,
                RectInnerRatioText: DlgShapeInnerRatioPanel.Visibility == Visibility.Visible ? DlgShapeInnerRatioBox.Text : null,
                RectAdjustRatio1Text: DlgShapeAdjust1Panel.Visibility == Visibility.Visible ? DlgShapeAdjust1Box.Text : null,
                RectAdjustRatio2Text: DlgShapeAdjust2Panel.Visibility == Visibility.Visible ? DlgShapeAdjust2Box.Text : null,
                RectSidesText: DlgShapeSidesPanel.Visibility == Visibility.Visible ? DlgShapeSidesBox.Text : null,
                RectArcStartAngleText: DlgShapeArcPanel.Visibility == Visibility.Visible ? DlgShapeArcStartBox.Text : null,
                RectArcSweepAngleText: DlgShapeArcPanel.Visibility == Visibility.Visible ? DlgShapeArcSweepBox.Text : null,
                RectArcClosure: (DlgShapeArcClosureCombo.SelectedItem as ShapeArcClosureOptionItem)?.Value,
                RectIsDoubleArrow: DlgShapeDoubleArrowCheck.Visibility == Visibility.Visible ? DlgShapeDoubleArrowCheck.IsChecked == true : null,
                LineOrientation: (DlgLineOrientationCombo.SelectedItem as LineOrientationOptionItem)?.Value,
                TextIsUnderline: DlgTextUnderlineCheck.IsChecked == true,
                TextIsStrikethrough: DlgTextStrikethroughCheck.IsChecked == true,
                TextFontScaleXPercentText: DlgTextFontScaleXBox.Text,
                TextLetterSpacingMmText: DlgTextLetterSpacingBox.Text,
                TextInvertColors: DlgTextInvertCheck.IsChecked == true,
                TextVerticalAlignment: (DlgTextVerticalAlignCombo.SelectedItem as TextVerticalAlignmentOptionItem)?.Value ?? TextVerticalAlignment.Top,
                TextAutoFitMode: (DlgTextAutoFitCombo.SelectedItem as TextAutoFitModeOptionItem)?.Value ?? TextAutoFitMode.None,
                TextAutoFitMinFontSizePtText: DlgTextAutoFitMinFontBox.Text,
                TextAutoFitMinScaleXPercentText: DlgTextAutoFitMinScaleXBox.Text,
                TextBorderEnabled: DlgTextBorderEnabledCheck.IsChecked == true,
                TextBorderWidthMmText: DlgTextBorderWidthBox.Text,
                TextBorderDashStyle: (DlgTextBorderDashCombo.SelectedItem as ShapeDashStyleOptionItem)?.Value ?? ShapeDashStyle.Solid,
                TextBorderCornerRadiusMmText: DlgTextBorderCornerRadiusBox.Text,
                TextBorderPaddingMmText: DlgTextBorderPaddingBox.Text);

            if (!ElementPropertyService.TryValidate(el, input, out var patch, out var propErr) || patch == null)
            {
                ShowError(propErr ?? "属性值无效，请检查输入。");
                SyncCheckBoxesFromElement(el);
                return false;
            }

            var oldW = el.WidthMm;
            var oldH = el.HeightMm;
            var oldRot = el.Rotation;

            _onBeforeMutate();
            ElementPropertyService.ApplyPatch(el, patch);

            if (el is TextElement)
            {
                RefreshTextPreview();
            }

            if (el is BarcodeElement bc && bc.XDimensionMm.HasValue && bc.XDimensionMm.Value > 0)
            {
                var previewData = ResolveElementPreview();
                var is2D = BarcodeElement.Is2DSymbology(bc.Symbology);
                var rotated90 = BarcodeLayoutCalculator.IsRotated90(bc.Rotation);
                var rotatedChanged = BarcodeLayoutCalculator.IsRotated90(oldRot) != rotated90;

                if (!rotatedChanged)
                {
                    var wChanged = Math.Abs(bc.WidthMm - oldW) > 1e-6;
                    var hChanged = Math.Abs(bc.HeightMm - oldH) > 1e-6;
                    var longAxisChanged = rotated90 ? hChanged : wChanged;
                    var shortAxisChanged = rotated90 ? wChanged : hChanged;
                    if (longAxisChanged || (is2D && shortAxisChanged))
                    {
                        var localW = rotated90 ? bc.HeightMm : bc.WidthMm;
                        var localH = rotated90 ? bc.WidthMm : bc.HeightMm;
                        bc.XDimensionMm = BarcodeLayoutCalculator.BackCalculateXDimensionFromBox(
                            bc, previewData, localW, localH, useHeightAxis: is2D && !longAxisChanged && shortAxisChanged);
                    }
                }

                var metrics = BarcodeLayoutCalculator.CalculateLayout(bc, previewData);
                BarcodeLayoutCalculator.ApplyNaturalCanvasBounds(bc, metrics);
            }

            _onMutated();

            // Refresh W/H and cross-page Barcode controls after Position/Rotation changes
            _isLoading = true;
            try
            {
                DlgWBox.Text = el.WidthMm.ToString("0.##", CultureInfo.InvariantCulture);
                DlgHBox.Text = el.HeightMm.ToString("0.##", CultureInfo.InvariantCulture);
                if (el is BarcodeElement updatedBc)
                {
                    PopulateBarcodeControls(updatedBc);
                }
                else if (el is RectElement updatedRect)
                {
                    PopulateShapeControls(updatedRect);
                }
            }
            finally
            {
                _isLoading = false;
            }

            DialogStatusText.Text = "已实时生效（支持 Ctrl+Z 撤销）";
            return true;
        }

        private void OnCustomAngleCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitCustomAngle();

        private void OnCustomAngleKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitCustomAngle();
        }

        private void CommitCustomAngle()
        {
            if (_isLoading || _isSyncing) return;
            var el = Element;
            if (el == null) return;
            if (!double.TryParse(DlgCustomAngleBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var deg) ||
                !CanvasGeometryHelper.IsFinite(deg))
            {
                DialogErrorText.Text = "旋转角度必须为有效数字（0°–359.9°）。";
                DialogErrorBanner.Visibility = Visibility.Visible;
                return;
            }
            DialogErrorBanner.Visibility = Visibility.Collapsed;

            _onBeforeMutate();
            CanvasGeometryHelper.SetRotationAngle(el, deg);
            _onMutated();
            _isLoading = true;
            try
            {
                DlgCustomAngleBox.Text = CanvasGeometryHelper.GetEffectiveRotationAngleDeg(el).ToString("0.##", CultureInfo.InvariantCulture);
                DlgRotationCombo.SelectedIndex = el.Rotation switch
                {
                    RotationDegrees.Deg90 => 1,
                    RotationDegrees.Deg180 => 2,
                    RotationDegrees.Deg270 => 3,
                    _ => 0
                };
            }
            finally
            {
                _isLoading = false;
            }
            DialogStatusText.Text = "旋转角度已更新（支持 Ctrl+Z 撤销）";
        }

        private void OnAnchorPointSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            var el = Element;
            if (el == null || DlgAnchorPointCombo.SelectedIndex < 0) return;
            var next = (ElementAnchorPoint)DlgAnchorPointCombo.SelectedIndex;
            if (el.AnchorPoint == next) return;
            _onBeforeMutate();
            el.AnchorPoint = next;
            _onMutated();
            DialogStatusText.Text = "定位锚点已更新（支持 Ctrl+Z 撤销）";
        }

        private void OnElementNameCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitElementName();

        private void OnElementNameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitElementName();
        }

        private void CommitElementName()
        {
            if (_isLoading || _isSyncing) return;
            var el = Element;
            if (el == null) return;

            var newName = (DlgElementNameBox.Text ?? string.Empty).Trim();
            if (newName.Length == 0)
            {
                ShowError("对象名称不能为空。");
                DlgElementNameBox.Text = FieldConfigurationService.DescribeElement(el, _template);
                return;
            }

            if (string.Equals(el.Name, newName, StringComparison.Ordinal)) return;

            if (_template.Elements.Any(other => !ReferenceEquals(other, el) && string.Equals(other.Name, newName, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError($"对象名称「{newName}」已存在，请使用唯一名称。");
                DlgElementNameBox.Text = FieldConfigurationService.DescribeElement(el, _template);
                return;
            }

            DialogErrorBanner.Visibility = Visibility.Collapsed;
            _onBeforeMutate();
            el.Name = newName;
            _onMutated();
            ObjectHeaderText.Text = newName;
            DialogStatusText.Text = "已实时生效（支持 Ctrl+Z 撤销）";
        }

        private void OnLiveTextCommit(object sender, KeyboardFocusChangedEventArgs e) => ApplyChangesLive();

        private void OnLiveTextKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ApplyChangesLive();
            }
        }

        private void OnLiveComboCommit(object sender, EventArgs e) => ApplyChangesLive();

        private void OnLiveComboSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && (cb.IsDropDownOpen || cb.IsKeyboardFocusWithin))
            {
                ApplyChangesLive();
            }
        }

        private void OnLiveCheckClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            ApplyChangesLive();
        }

        private void OnLiveCheckChanged(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing) return;
            if (!ApplyChangesLive()) return;

            // Guard against rapid multi-click state drift: if UI checkbox diverged during synchronous re-render, re-apply once.
            if (Element is TextElement textEl &&
                (DlgTextInvertCheck.IsChecked == true) != textEl.InvertColors)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_isLoading && !_isSyncing)
                    {
                        ApplyChangesLive();
                    }
                }));
            }
        }

        private void SyncCheckBoxesFromElement(LabelElement el)
        {
            var prevLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (el is TextElement textEl)
                {
                    DlgBoldCheck.IsChecked = textEl.IsBold;
                    DlgItalicCheck.IsChecked = textEl.IsItalic;
                    DlgTextUnderlineCheck.IsChecked = textEl.IsUnderline;
                    DlgTextStrikethroughCheck.IsChecked = textEl.IsStrikethrough;
                    DlgTextInvertCheck.IsChecked = textEl.InvertColors;
                    DlgWordWrapCheck.IsChecked = textEl.WordWrap;
                    DlgTextBorderEnabledCheck.IsChecked = textEl.BorderEnabled;
                }
                else if (el is ImageElement imgEl)
                {
                    DlgKeepAspectCheck.IsChecked = imgEl.KeepAspectRatio;
                }
                else if (el is RectElement rectEl)
                {
                    DlgShapeDoubleArrowCheck.IsChecked = rectEl.IsDoubleArrow;
                }
            }
            finally
            {
                _isLoading = prevLoading;
            }
        }

        private void OnReplaceImageClick(object sender, RoutedEventArgs e)
        {
            if (_onReplaceImage != null && _onReplaceImage())
            {
                PopulateFromElement();
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

        private void ShowError(string message)
        {
            DialogErrorText.Text = message;
            DialogErrorBanner.Visibility = Visibility.Visible;
        }

        // ------------------------------------------------------------------
        // Substring commit (single undo snapshot per user action)
        // ------------------------------------------------------------------

        /// <summary>
        /// Writes <see cref="_workingSegments"/> to the element, optionally applying a template change
        /// (e.g. auto-created field) inside the same undo snapshot. Reverts working copy on failure.
        /// </summary>
        private bool CommitSegments(Action? templateChange = null, int? reselectSegment = null)
        {
            if (_isLoading) return false;
            var el = Element;
            var target = SegmentValueResolver.GetSegments(el);
            if (el == null || target == null) return false;

            DialogErrorBanner.Visibility = Visibility.Collapsed;

            var fieldsSnapshot = templateChange != null ? FieldConfigurationService.CloneFields(_template.Fields) : null;
            _onBeforeMutate();
            templateChange?.Invoke();

            bool ok;
            string? err = null;
            if (_workingSegments.Count == 0)
            {
                target.Clear();
                ok = true;
            }
            else
            {
                ok = FieldConfigurationService.TryApplyElementSegments(el, _template, _workingSegments, out err);
            }

            if (!ok && fieldsSnapshot != null)
            {
                _template.Fields.Clear();
                _template.Fields.AddRange(fieldsSnapshot);
            }

            if (ok && el is BarcodeElement bc && bc.XDimensionMm.HasValue && bc.XDimensionMm.Value > 0)
            {
                var metrics = BarcodeLayoutCalculator.CalculateLayout(bc, ResolveElementPreview());
                BarcodeLayoutCalculator.ApplyNaturalCanvasBounds(bc, metrics);
            }

            _onMutated();

            if (!ok)
            {
                ReloadWorkingSegmentsFromElement();
                ShowError(err ?? "子字符串配置无效，请检查后重试。");
            }
            else
            {
                if (el is BarcodeElement updatedBc)
                {
                    _isLoading = true;
                    try
                    {
                        DlgWBox.Text = updatedBc.WidthMm.ToString("0.##", CultureInfo.InvariantCulture);
                        DlgHBox.Text = updatedBc.HeightMm.ToString("0.##", CultureInfo.InvariantCulture);
                        PopulateBarcodeControls(updatedBc);
                    }
                    finally
                    {
                        _isLoading = false;
                    }
                }
                DialogStatusText.Text = "已实时生效（支持 Ctrl+Z 撤销）";
            }

            var keep = reselectSegment ?? _selectedSegmentIndex;
            if (keep >= _workingSegments.Count) keep = _workingSegments.Count - 1;
            if (CategoryListBox.SelectedItem is NavItem { Key: "datasource" } && reselectSegment == null)
            {
                BuildNavigation("datasource", -1);
            }
            else
            {
                SelectSegmentNav(keep);
            }
            return ok;
        }

        // ------------------------------------------------------------------
        // Toolbar: New / Delete / Copy / Paste / Up / Down
        // ------------------------------------------------------------------

        private void OnNewSegmentButtonClick(object sender, RoutedEventArgs e)
        {
            BuildNewSegmentMenu();
            NewSegmentMenu.PlacementTarget = SegNewBtn;
            NewSegmentMenu.Placement = PlacementMode.Top;
            NewSegmentMenu.IsOpen = true;
        }

        private void BuildNewSegmentMenu()
        {
            NewSegmentMenu.Items.Clear();
            void AddItem(string header, Action action, bool enabled = true)
            {
                var mi = new MenuItem { Header = LocalizationService.TranslateRuntimeText(header), IsEnabled = enabled };
                mi.Click += (_, _) => action();
                NewSegmentMenu.Items.Add(mi);
            }

            AddItem("一般数据（固定值）", () => AddSegmentForTest(KindFixed));
            AddItem("变量（新建）", () => AddSegmentForTest(KindManual));
            AddItem("一般数据 — 日期 / 时间（当前时间）", () => AddSegmentForTest(KindDate));
            AddItem("一般数据 — 流水号", () => AddSegmentForTest(KindSerial));
            NewSegmentMenu.Items.Add(new Separator());

            var fieldMenu = new MenuItem { Header = LocalizationService.TranslateRuntimeText("引用已有数据源（当前标签）"), IsEnabled = _template.Fields.Count > 0 };
            foreach (var f in _template.Fields)
            {
                var fieldId = f.Id;
                var mi = new MenuItem { Header = $"[{LocalizationService.TranslateRuntimeText(FieldKindLabel(f.SourceType))}] {f.DisplayName}" };
                mi.Click += (_, _) => InsertSegment(DataSegment.Field(fieldId), null);
                fieldMenu.Items.Add(mi);
            }
            NewSegmentMenu.Items.Add(fieldMenu);

            var globalList = _globalDataSources?.DataSources ?? new List<TemplateField>();
            var globalMenu = new MenuItem { Header = LocalizationService.TranslateRuntimeText("🌐 引用全局数据源（跨标签共享）"), IsEnabled = globalList.Count > 0 };
            foreach (var g in globalList)
            {
                var globalId = g.Id;
                var globalName = g.DisplayName;
                var mi = new MenuItem { Header = $"🌐 [{LocalizationService.TranslateRuntimeText(FieldKindLabel(g.SourceType))}] {globalName}" };
                mi.Click += (_, _) => InsertSegment(DataSegment.GlobalDataSource(globalId, globalName), null);
                globalMenu.Items.Add(mi);
            }
            NewSegmentMenu.Items.Add(globalMenu);

            var refs = Element != null ? SegmentValueResolver.GetReferenceableElements(_template, Element.Id) : new List<LabelElement>();
            var objMenu = new MenuItem { Header = LocalizationService.TranslateRuntimeText("引用对象（取其他对象最终值）"), IsEnabled = refs.Count > 0 };
            foreach (var target in refs)
            {
                var targetId = target.Id;
                var mi = new MenuItem { Header = DescribeObjectOption(target) };
                mi.Click += (_, _) => InsertSegment(DataSegment.ObjectRef(targetId), null);
                objMenu.Items.Add(mi);
            }
            NewSegmentMenu.Items.Add(objMenu);
        }

        /// <summary>Adds a new substring of the given kind after the selected substring (auto-creates a field for field kinds).</summary>
        internal bool AddSegmentForTest(string kindKey)
        {
            if (!HasDataSource) return false;
            switch (kindKey)
            {
                case KindFixed:
                    return InsertSegment(DataSegment.Fixed("文本"), null);
                case KindManual:
                case KindDate:
                case KindTime:
                case KindSerial:
                {
                    var field = CreateFieldForKind(kindKey);
                    return InsertSegment(DataSegment.Field(field.Id), () => _template.Fields.Add(field));
                }
                case KindObject:
                {
                    var el = Element;
                    var refs = el != null ? SegmentValueResolver.GetReferenceableElements(_template, el.Id) : new List<LabelElement>();
                    if (refs.Count == 0)
                    {
                        ShowError("当前模板中没有可引用的其他文字或条码对象。");
                        return false;
                    }
                    return InsertSegment(DataSegment.ObjectRef(refs[0].Id), null);
                }
                default:
                    return false;
            }
        }

        internal bool AddGlobalDataSourceSegmentForTest(string globalId, string? nameSnapshot = null)
        {
            if (!HasDataSource || string.IsNullOrWhiteSpace(globalId)) return false;
            return InsertSegment(DataSegment.GlobalDataSource(globalId, nameSnapshot), null);
        }

        private bool InsertSegment(DataSegment segment, Action? templateChange)
        {
            var insertAt = SelectedSegment != null && CategoryListBox.SelectedItem is NavItem { Key: "segment" }
                ? _selectedSegmentIndex + 1
                : _workingSegments.Count;
            _workingSegments.Insert(insertAt, segment);
            _selectedSegmentIndex = insertAt;
            return CommitSegments(templateChange, insertAt);
        }

        private void OnRemoveSegmentClick(object sender, RoutedEventArgs e) => DeleteSelectedSegmentForTest();

        internal bool DeleteSelectedSegmentForTest()
        {
            if (SelectedSegment == null) return false;
            var idx = _selectedSegmentIndex;
            _workingSegments.RemoveAt(idx);
            var next = _workingSegments.Count == 0 ? -1 : Math.Max(0, idx - 1);
            _selectedSegmentIndex = next;
            if (next < 0)
            {
                var ok = CommitSegments();
                BuildNavigation("datasource", -1);
                return ok;
            }
            return CommitSegments(null, next);
        }

        private void OnCopySegmentClick(object sender, RoutedEventArgs e) => CopySelectedSegmentForTest();

        internal bool CopySelectedSegmentForTest()
        {
            var seg = SelectedSegment;
            if (seg == null) return false;
            SegmentClipboard.Clear();
            SegmentClipboard.Add(seg.Clone());
            DialogStatusText.Text = "已复制子字符串，可粘贴到当前或其他对象。";
            UpdateToolbarState();
            return true;
        }

        private void OnPasteSegmentClick(object sender, RoutedEventArgs e) => PasteSegmentsForTest();

        internal bool PasteSegmentsForTest()
        {
            if (!HasDataSource || SegmentClipboard.Count == 0) return false;
            var insertAt = SelectedSegment != null && CategoryListBox.SelectedItem is NavItem { Key: "segment" }
                ? _selectedSegmentIndex + 1
                : _workingSegments.Count;
            var clones = SegmentClipboard.Select(s => s.Clone()).ToList();
            _workingSegments.InsertRange(insertAt, clones);
            _selectedSegmentIndex = insertAt;
            return CommitSegments(null, insertAt);
        }

        private void OnMoveSegmentUpClick(object sender, RoutedEventArgs e) => MoveSelectedSegmentForTest(-1);

        private void OnMoveSegmentDownClick(object sender, RoutedEventArgs e) => MoveSelectedSegmentForTest(1);

        internal bool MoveSelectedSegmentForTest(int delta)
        {
            var idx = _selectedSegmentIndex;
            var to = idx + delta;
            if (SelectedSegment == null || to < 0 || to >= _workingSegments.Count) return false;
            (_workingSegments[idx], _workingSegments[to]) = (_workingSegments[to], _workingSegments[idx]);
            _selectedSegmentIndex = to;
            return CommitSegments(null, to);
        }

        // ------------------------------------------------------------------
        // Overview page
        // ------------------------------------------------------------------

        private void RefreshOverview()
        {
            _isSyncing = true;
            try
            {
                DataSourceSummaryText.Text = _workingSegments.Count == 0
                    ? "暂无子字符串。点击左下角「＋」新建固定文本、人工输入、日期、时间、流水号、引用字段或对象值。"
                    : $"共 {_workingSegments.Count} 个子字符串，按顺序拼接为最终内容。在左侧选择子字符串进行编辑，或使用左下角工具栏新建、复制、粘贴与排序。";
                DlgSegmentsList.ItemsSource = _workingSegments
                    .Select((seg, i) => FieldConfigurationService.FormatSegmentDisplay(seg, i, _template))
                    .ToList();
                DlgSegmentsList.SelectedIndex = -1;
                DlgSegmentsPreviewText.Text = "完整内容预览：" + FormatVisibleControlChars(ResolveElementPreview());
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void OnOverviewSegmentSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing) return;
            var idx = DlgSegmentsList.SelectedIndex;
            if (idx >= 0 && idx < _workingSegments.Count)
            {
                _selectedSegmentIndex = idx;
                Dispatcher.BeginInvoke(new Action(() => SelectSegmentNav(idx)));
            }
        }

        // ------------------------------------------------------------------
        // Substring editor sync
        // ------------------------------------------------------------------

        private void SyncSegmentEditor()
        {
            var seg = SelectedSegment;
            if (seg == null) return;

            _isSyncing = true;
            try
            {
                SegPageTitleText.Text = $"子字符串 {_selectedSegmentIndex + 1} / {_workingSegments.Count}";
                var kind = GetKindKey(seg);
                var isGeneralSource = kind is KindFixed or KindDate or KindTime or KindSerial;
                var isVariable = kind == KindManual;
                var isObject = kind == KindObject;

                var dt = seg.DataType;
                var isLegacyDate = kind == KindDate;
                var isLegacyTime = kind == KindTime;
                var isSerialEnabled = kind == KindSerial;

                // Determine effective RC3 DataType index: 0=文本, 1=日期, 2=时间, 3=数字
                int dtIdx;
                if (dt?.ValueType == SegmentValueType.Date || (dt == null && isLegacyDate) || (dt?.ValueType == SegmentValueType.DateTime && !isLegacyTime))
                {
                    dtIdx = 1;
                }
                else if (dt?.ValueType == SegmentValueType.Time || (dt == null && isLegacyTime) || (dt?.ValueType == SegmentValueType.DateTime && isLegacyTime))
                {
                    dtIdx = 2;
                }
                else if (dt?.ValueType == SegmentValueType.Number)
                {
                    dtIdx = 3;
                }
                else
                {
                    dtIdx = 0;
                }

                var isDateOrTimeType = dtIdx is 1 or 2;
                var isSystemClockMode = isDateOrTimeType &&
                    (isLegacyDate || isLegacyTime || (dt?.DateTimeSource ?? DateTimeSourceMode.SystemClock) == DateTimeSourceMode.SystemClock);
                var hideFixedInput = isGeneralSource && (isSystemClockMode || isSerialEnabled);

                var uiSourceKey = isVariable ? KindManual : (isObject ? KindObject : KindFixed);
                SegKindCombo.SelectedItem = KindOptions.FirstOrDefault(k => k.Key == uiSourceKey) ?? KindOptions[0];

                SegFixedPanel.Visibility = (!isObject && !hideFixedInput) ? Visibility.Visible : Visibility.Collapsed;
                SegAutoGenSourcePanel.Visibility = hideFixedInput ? Visibility.Visible : Visibility.Collapsed;
                SegObjectPanel.Visibility = isObject ? Visibility.Visible : Visibility.Collapsed;

                // T2.8-P2: Barcode per-substring HRI visibility
                var isBarcodeElement = Element is BarcodeElement;
                SegBarcodeHriVisibleCard.Visibility = isBarcodeElement ? Visibility.Visible : Visibility.Collapsed;
                if (isBarcodeElement)
                {
                    SegHriVisibleCheck.IsChecked = seg.HriVisible;
                }

                // Name + Share menu
                SegFieldNameBox.IsEnabled = !isObject;
                SegShareMenuBtn.IsEnabled = !isObject;

                if (kind == KindFixed)
                {
                    SegFieldNameBox.Text = UnnamedDisplay;
                    SegEmbeddedLabelText.Text = "固定值";
                    SegFixedTextBox.Text = FormatVisibleControlChars(seg.Value ?? string.Empty);
                    SegManualPanel.Visibility = Visibility.Collapsed;
                    if (hideFixedInput)
                    {
                        SegAutoGenSourceHintText.Text = "当前数据类型使用「当前系统日期 / 时间」，由系统时钟自动生成，已隐藏固定值输入。如需格式化固定日期或变量，请在「数据类型」中切换为「解析数据源值」。";
                    }
                }
                else if (isVariable)
                {
                    var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                    SegFieldNameBox.Text = field?.DisplayName ?? UnnamedDisplay;
                    SegEmbeddedLabelText.Text = "默认值（外部接口未传值时使用）";
                    var defVal = field != null
                        ? (field.DefaultValue ?? (_manualValues != null && _manualValues.TryGetValue(field.Id, out var saved) ? (saved ?? string.Empty) : string.Empty))
                        : string.Empty;
                    SegFixedTextBox.Text = FormatVisibleControlChars(defVal);
                    SegManualPanel.Visibility = field != null ? Visibility.Visible : Visibility.Collapsed;
                    if (field != null)
                    {
                        SegSdkNameBox.Text = field.SdkFieldName ?? string.Empty;
                        SegFixedLengthBox.Text = field.FixedLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                        SegRequiredCheck.IsChecked = field.IsRequired;
                    }
                }
                else if (isLegacyDate || isLegacyTime || isSerialEnabled)
                {
                    SyncFieldPanel(kind, seg.Value);
                    SegAutoGenSourceHintText.Text = isSerialEnabled
                        ? "当前子字符串已启用「转换 → 序列化（流水号）」，按序列化规则自动递增，已隐藏固定值输入。可在「转换 → 序列化」中调整规则。"
                        : "当前数据类型使用「当前系统日期 / 时间」，由系统时钟自动生成，已隐藏固定值输入。可在「数据类型」中调整格式，或在「转换 → 偏移」中设置日期偏移。";
                }
                else if (isObject)
                {
                    SegFieldNameBox.Text = UnnamedDisplay;
                    var el = Element!;
                    var options = SegmentValueResolver.GetReferenceableElements(_template, el.Id)
                        .Select(t => new ObjOpt(t.Id, DescribeObjectOption(t)))
                        .ToList();
                    if (!options.Any(o => string.Equals(o.ElementId, seg.Value, StringComparison.Ordinal)))
                    {
                        options.Insert(0, new ObjOpt(seg.Value ?? string.Empty, "⚠ 无效引用（请重新选择）"));
                    }
                    SegObjectCombo.ItemsSource = options;
                    SegObjectCombo.SelectedItem = options.FirstOrDefault(o => string.Equals(o.ElementId, seg.Value, StringComparison.Ordinal));
                }

                // Data type tab (T2.7-RC3: 文本 / 日期 / 时间 / 数字)
                SegValueTypeCombo.SelectedIndex = dtIdx;
                var allowSystemClock = isGeneralSource && !isSerialEnabled;
                SegDateSourceClockItem.IsEnabled = allowSystemClock;
                SegDateSourceCombo.SelectedIndex = (!allowSystemClock || dt?.DateTimeSource == DateTimeSourceMode.DataSourceValue) ? 1 : 0;
                SegDateTimeZoneCombo.SelectedIndex = (int)(dt?.TimeZone ?? DateTimeTimeZoneMode.Local);

                var linkedField = seg.Kind == SegmentSourceKind.FieldReference
                    ? _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal))
                    : null;
                var effectiveFormat = !string.IsNullOrWhiteSpace(dt?.DateTimeFormat)
                    ? dt!.DateTimeFormat!
                    : (!string.IsNullOrWhiteSpace(linkedField?.DateTimeFormat)
                        ? linkedField!.DateTimeFormat!
                        : (dtIdx == 2 ? SegmentValueResolver.DefaultTimeFormat : SegmentValueResolver.DefaultDateFormat));
                SegDateFormatBox.Text = effectiveFormat;

                SegDecimalsBox.Text = (dt?.DecimalPlaces ?? 0).ToString(CultureInfo.InvariantCulture);
                SegThousandsCheck.IsChecked = dt?.UseThousandsSeparator == true;
                SegLeadingZeroCheck.IsChecked = dt?.SuppressLeadingZero != true;
                SegNegativeFormatCombo.SelectedIndex = (int)(dt?.NegativeFormat ?? NegativeNumberFormat.Minus);

                // T2.7-P2: Character template / Input mask / Custom character set
                if (!string.IsNullOrEmpty(dt?.CharacterTemplate))
                {
                    SegCharPatternModeCombo.SelectedIndex = 1;
                    SegCharPatternBox.Text = dt!.CharacterTemplate!;
                    SegCharPatternBox.IsEnabled = true;
                }
                else if (!string.IsNullOrEmpty(dt?.InputMask))
                {
                    SegCharPatternModeCombo.SelectedIndex = 2;
                    SegCharPatternBox.Text = dt!.InputMask!;
                    SegCharPatternBox.IsEnabled = true;
                }
                else
                {
                    SegCharPatternModeCombo.SelectedIndex = 0;
                    SegCharPatternBox.Text = string.Empty;
                    SegCharPatternBox.IsEnabled = false;
                }
                SegCustomCharSetBox.Text = dt?.CustomCharacterSet ?? string.Empty;
                UpdateDataTypePanels();

                // Transform tab (BT-style summary list + dynamic visibility)
                RowTransformOffset.Visibility = isDateOrTimeType ? Visibility.Visible : Visibility.Collapsed;

                var tr = seg.Transform;
                SegSuppressionCombo.SelectedIndex = (int)(tr?.SuppressionMode ?? SuppressionMode.None);
                SegCondSuppressEnabledCheck.IsChecked = tr?.ConditionalSuppression != null;
                SegCondSuppressPanel.Visibility = tr?.ConditionalSuppression != null ? Visibility.Visible : Visibility.Collapsed;
                SegCondSuppressOpCombo.SelectedIndex = (int)(tr?.ConditionalSuppression?.Operator ?? ConditionalSuppressionOperator.Equal);
                SegCondSuppressOperandBox.Text = tr?.ConditionalSuppression?.Operand ?? string.Empty;

                var offsetFieldOptions = _template.Fields
                    .Where(f => !string.IsNullOrEmpty(f.Id) && !(seg.Kind == SegmentSourceKind.FieldReference && string.Equals(f.Id, seg.Value, StringComparison.Ordinal)))
                    .Select(f => new FieldOpt(f.Id, f.DisplayName))
                    .ToList();
                SegOffsetFieldCombo.ItemsSource = offsetFieldOptions;
                var hasVarOffset = !string.IsNullOrEmpty(tr?.DateTimeOffsetFieldId);
                SegOffsetModeCombo.SelectedIndex = hasVarOffset ? 1 : 0;
                SegOffsetFixedPanel.Visibility = hasVarOffset ? Visibility.Collapsed : Visibility.Visible;
                SegOffsetFieldPanel.Visibility = hasVarOffset ? Visibility.Visible : Visibility.Collapsed;
                SegOffsetAmountBox.Text = (tr?.DateTimeOffsetAmount ?? 0).ToString(CultureInfo.InvariantCulture);
                SegOffsetFieldCombo.SelectedItem = hasVarOffset
                    ? offsetFieldOptions.FirstOrDefault(o => string.Equals(o.FieldId, tr!.DateTimeOffsetFieldId, StringComparison.Ordinal))
                    : offsetFieldOptions.FirstOrDefault();
                SegOffsetUnitCombo.SelectedIndex = (int)(tr?.DateTimeOffsetUnit ?? DateTimeOffsetUnit.Days);

                var effectiveFilter = tr != null && tr.CharacterFilter != SegmentCharacterFilter.All
                    ? tr.CharacterFilter
                    : (dt?.CharacterFilter ?? SegmentCharacterFilter.All);
                SegFilterCombo.SelectedIndex = (int)effectiveFilter;
                SegCaseCombo.SelectedIndex = (int)(tr?.CaseMode ?? TextCaseMode.None);

                SegTrimLeftCheck.IsChecked = tr?.TrimLeft == true;
                SegTrimRightCheck.IsChecked = tr?.TrimRight == true;
                SegDiscardLeftBox.Text = (tr?.DiscardLeftCount ?? 0).ToString(CultureInfo.InvariantCulture);
                SegDiscardRightBox.Text = (tr?.DiscardRightCount ?? 0).ToString(CultureInfo.InvariantCulture);
                SegTruncateCombo.SelectedIndex = (int)(tr?.TruncateMode ?? TruncateMode.None);
                SegTruncateLengthBox.Text = tr != null && tr.TruncateMode != TruncateMode.None ? tr.TruncateLength.ToString(CultureInfo.InvariantCulture) : string.Empty;
                SegTruncateLengthBox.IsEnabled = SegTruncateCombo.SelectedIndex > 0;

                // Never silently copy legacy field.FixedLength into SegmentTransform (avoids silent v3 bump & shared constraint conflict)
                int? minLen = tr?.MinLength;
                int? maxLen = tr?.MaxLength;
                SegMinLengthBox.Text = minLen?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                SegMaxLengthBox.Text = maxLen?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                SegPadDirectionCombo.SelectedIndex = (int)(tr?.PaddingDirection ?? PaddingDirection.None);
                SegPadCharBox.Text = string.IsNullOrEmpty(tr?.PaddingChar) ? "0" : tr!.PaddingChar!;
                SegPadCharBox.IsEnabled = SegPadDirectionCombo.SelectedIndex > 0;
                if (isVariable && linkedField?.FixedLength.HasValue == true)
                {
                    SegFixedLengthCompatHintText.Text = $"提示：共享变量「{linkedField.DisplayName}」当前存在字段级固定长度约束（{linkedField.FixedLength.Value} 位，来自旧模板或数据源管理），打印前校验会先校验原始输入长度。";
                    SegFixedLengthCompatHintText.Visibility = Visibility.Visible;
                }
                else
                {
                    SegFixedLengthCompatHintText.Visibility = Visibility.Collapsed;
                }

                // Serialization transform controls
                SegSerialEnabledCheck.IsEnabled = isGeneralSource;
                SegSerialEnabledCheck.IsChecked = isSerialEnabled;
                SegSerialOptionsPanel.Visibility = isSerialEnabled ? Visibility.Visible : Visibility.Collapsed;
                if (isSerialEnabled && linkedField?.SerialRule != null)
                {
                    var sr = linkedField.SerialRule;
                    SegSerialStartBox.Text = sr.InitialStart.ToString(CultureInfo.InvariantCulture);
                    SegSerialDigitsBox.Text = sr.DigitLength.ToString(CultureInfo.InvariantCulture);
                    SegSerialStepBox.Text = sr.EffectiveStep.ToString(CultureInfo.InvariantCulture);
                    SegSerialDirectionCombo.SelectedIndex = (int)sr.Direction;
                    SegSerialRadixCombo.SelectedIndex = sr.EffectiveRadix switch { 36 => 1, 34 => 2, _ => 0 };
                    SegSerialResetAtBox.Text = sr.ResetAt?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                    SegSerialCopiesPerNumBox.Text = sr.CopiesPerNumber.HasValue && sr.CopiesPerNumber.Value > 1
                        ? sr.CopiesPerNumber.Value.ToString(CultureInfo.InvariantCulture)
                        : string.Empty;
                    SegSerialResetCombo.SelectedIndex = (int)sr.ResetPolicy;
                    SegSerialPreserveLenCheck.IsChecked = sr.PreserveCharacterLength;
                    SerialProgress? curProg = null;
                    var hasProg = _runtimeState != null && _runtimeState.SerialProgressMap.TryGetValue(linkedField.Id, out curProg);
                    var progText = hasProg && curProg != null ? $"当前已占用：{curProg.LastUsedNumber}；" : "当前无历史进度；";
                    var nextSample = sr.Direction == SerialDirection.Descending
                        ? Math.Max(0, sr.InitialStart - sr.EffectiveStep)
                        : sr.InitialStart + sr.EffectiveStep;
                    if (sr.ResetAt.HasValue && sr.InitialStart == sr.ResetAt.Value) nextSample = sr.InitialStart;
                    SegSerialSummaryText.Text = $"{progText}首号 {BatchDataExpander.FormatSerial(sr, sr.InitialStart)}，次号 {BatchDataExpander.FormatSerial(sr, nextSample)}。";
                    BtnSerialResetNow.IsEnabled = hasProg;
                }
                else
                {
                    BtnSerialResetNow.IsEnabled = false;
                }

                SegReplaceList.ItemsSource = (tr?.SearchReplace ?? new List<SearchReplaceRule>())
                    .Select(r => $"“{r.Find}”  →  “{r.Replace}”{(r.IsRegex ? "  [正则]" : string.Empty)}{(r.FirstOnly ? "  [仅首次]" : string.Empty)}")
                    .ToList();

                SegPosEditList.ItemsSource = (tr?.PositionEdits ?? new List<PositionEditRule>())
                    .Select(p => p.Kind == PositionEditKind.Insert
                        ? $"插入 @ {p.Index}：“{p.Text}”"
                        : $"删除 @ {p.Index}，长度 {p.Length ?? 0}")
                    .ToList();

                SegPrefixBox.Text = FormatVisibleControlChars(tr?.Prefix ?? string.Empty);
                SegSuffixBox.Text = FormatVisibleControlChars(tr?.Suffix ?? string.Empty);
                SegDefaultBox.Text = tr?.DefaultValue ?? string.Empty;
                SegLegacyDefaultPanel.Visibility = !string.IsNullOrEmpty(tr?.DefaultValue) ? Visibility.Visible : Visibility.Collapsed;

                UpdateTransformSummaries(seg, linkedField, effectiveFilter, isSerialEnabled, minLen, maxLen);
                ShowTransformEditor(null);

                UpdateSegmentTabs();
                RefreshSegmentPreview();
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void SyncFieldPanel(string kind, string? fieldId)
        {
            var isDateTimeKind = kind is KindDate or KindTime;
            var sourceType = KindToSourceType(kind);
            var options = _template.Fields
                .Where(f => isDateTimeKind
                    ? (f.SourceType == FieldSourceType.CurrentDate || f.SourceType == FieldSourceType.CurrentTime)
                    : f.SourceType == sourceType)
                .Select(f => new FieldOpt(f.Id, f.DisplayName))
                .ToList();
            options.Add(new FieldOpt(NewFieldOptionId, $"＋ 新建{FieldKindLabel(sourceType)}"));
            SegFieldCombo.ItemsSource = options;
            SegFieldCombo.SelectedItem = options.FirstOrDefault(o => string.Equals(o.FieldId, fieldId, StringComparison.Ordinal));

            var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, fieldId, StringComparison.Ordinal));
            if (field == null) return;

            var actualType = field.SourceType;
            SegFieldNameBox.Text = field.DisplayName;
            SegManualPanel.Visibility = actualType == FieldSourceType.ManualInput ? Visibility.Visible : Visibility.Collapsed;
            SegDateTimePanel.Visibility = actualType is FieldSourceType.CurrentDate or FieldSourceType.CurrentTime ? Visibility.Visible : Visibility.Collapsed;
            SegSerialSummaryText.Visibility = actualType == FieldSourceType.SerialNumber ? Visibility.Visible : Visibility.Collapsed;

            SegSdkNameBox.Text = field.SdkFieldName ?? string.Empty;
            SegFixedLengthBox.Text = field.FixedLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            SegRequiredCheck.IsChecked = field.IsRequired;
            SegDateFormatBox.Text = field.DateTimeFormat ?? (actualType == FieldSourceType.CurrentTime
                ? BatchDataExpander.DefaultTimeFormat
                : BatchDataExpander.DefaultDateFormat);

            if (field.SerialRule != null)
            {
                var r = field.SerialRule;
                SegSerialSummaryText.Text =
                    $"规则：前缀「{r.Prefix}」+ {r.DigitLength} 位数字 + 后缀「{r.Suffix}」，初始起始号 {r.InitialStart}，步长 +1。" +
                    "\n流水号规则涉及进度核实，请在主界面「数据源管理」中修改。";
            }
        }

        private void UpdateSegmentTabs()
        {
            SegSourceTab.Visibility = SegTabSourceRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SegDataTypeTab.Visibility = SegTabTypeRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SegTransformTab.Visibility = SegTabTransformRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSegmentTabChecked(object sender, RoutedEventArgs e)
        {
            if (SegSourceTab == null || SegDataTypeTab == null || SegTransformTab == null) return;
            UpdateSegmentTabs();
        }

        private void UpdateDataTypePanels()
        {
            var idx = SegValueTypeCombo.SelectedIndex;
            SegTextInfoPanel.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            SegDateTimePanel.Visibility = idx is 1 or 2 ? Visibility.Visible : Visibility.Collapsed;
            SegDatePresetsPanel.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            SegTimePresetsPanel.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
            SegNumberPanel.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSelectTransformEditorClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string key)
            {
                OpenTransformEditorDialog(key);
            }
        }

        private void ShowTransformEditor(string? key)
        {
            // Transform editors are presented in modal popup dialogs; keep inline host collapsed
            TransformEditorCard.Visibility = Visibility.Collapsed;
        }

        internal bool OpenTransformEditorDialogForTest(string key, Action<Window>? onOpened = null)
            => OpenTransformEditorDialog(key, onOpened);

        private bool OpenTransformEditorDialog(string key, Action<Window>? onOpened = null)
        {
            var (title, panel) = key switch
            {
                "Suppression" => ("抑制", (FrameworkElement)EditSuppressionPanel),
                "Offset" => ("偏移", EditOffsetPanel),
                "Filter" => ("字符筛选器", EditFilterPanel),
                "Replace" => ("搜索并替换", EditReplacePanel),
                "PosEdit" => ("位置插入与删除", EditPosEditPanel),
                "Truncate" => ("截短", EditTruncatePanel),
                "CharCount" => ("字符数", EditCharCountPanel),
                "Serial" => ("序列化", EditSerialPanel),
                "Affix" => ("前缀和后缀", EditAffixPanel),
                _ => (string.Empty, (FrameworkElement?)null)
            };
            if (panel == null) return false;

            var originalIndex = TransformEditorHost.Children.IndexOf(panel);
            if (originalIndex < 0) return false;

            TransformEditorHost.Children.RemoveAt(originalIndex);
            panel.Visibility = Visibility.Visible;

            var popupErrorText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28)),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };

            var contentHost = new ContentControl { Content = panel };
            var okBtn = new Button
            {
                Content = "确定",
                Width = 84,
                Height = 30,
                IsDefault = false,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var footer = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10),
                Child = okBtn
            };

            var body = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
            body.Children.Add(popupErrorText);
            body.Children.Add(contentHost);

            var root = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            root.Children.Add(body);

            var popup = new Window
            {
                Title = title,
                Owner = IsLoaded ? this : null,
                WindowStartupLocation = IsLoaded ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = 440,
                MaxWidth = 540,
                ShowInTaskbar = false,
                Background = Brushes.White,
                Content = root
            };

            popup.PreviewKeyDown += (_, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    popup.DialogResult = false;
                    popup.Close();
                }
            };

            okBtn.Click += (_, _) =>
            {
                okBtn.Focus();
                DialogErrorBanner.Visibility = Visibility.Collapsed;
                popupErrorText.Visibility = Visibility.Collapsed;

                bool ok;
                if (key == "Serial")
                {
                    ok = !IsSerialEnabledForTest || CommitSerialRuleFromControls();
                }
                else
                {
                    ok = CommitTransformFromControls();
                }

                if (!ok && DialogErrorBanner.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(DialogErrorText.Text))
                {
                    popupErrorText.Text = DialogErrorText.Text;
                    popupErrorText.Visibility = Visibility.Visible;
                    return;
                }

                popup.DialogResult = true;
                popup.Close();
            };

            try
            {
                if (onOpened != null)
                {
                    popup.Loaded += (_, _) => onOpened(popup);
                }
                popup.ShowDialog();
                return true;
            }
            finally
            {
                contentHost.Content = null;
                panel.Visibility = Visibility.Collapsed;
                TransformEditorHost.Children.Insert(Math.Min(originalIndex, TransformEditorHost.Children.Count), panel);
                SyncSegmentEditor();
            }
        }

        private void UpdateTransformSummaries(
            DataSegment seg,
            TemplateField? linkedField,
            SegmentCharacterFilter effectiveFilter,
            bool isSerialEnabled,
            int? minLen,
            int? maxLen)
        {
            var tr = seg.Transform;
            var suppParts = new List<string>();
            var baseSupp = (tr?.SuppressionMode ?? SuppressionMode.None) switch
            {
                SuppressionMode.WhenSelfEmptySuppressAffixes => "自身为空时抑制前后缀",
                SuppressionMode.WhenPreviousEmpty => "上一子字符串为空时抑制",
                SuppressionMode.WhenNextEmpty => "下一子字符串为空时抑制",
                _ => string.Empty
            };
            if (baseSupp.Length > 0) suppParts.Add(baseSupp);
            if (tr?.ConditionalSuppression != null)
            {
                var opLabel = tr.ConditionalSuppression.Operator switch
                {
                    ConditionalSuppressionOperator.NotEqual => "≠",
                    ConditionalSuppressionOperator.Contains => "包含",
                    ConditionalSuppressionOperator.StartsWith => "开头为",
                    ConditionalSuppressionOperator.EndsWith => "结尾为",
                    ConditionalSuppressionOperator.Regex => "正则",
                    _ => "="
                };
                suppParts.Add($"条件：{opLabel} \"{tr.ConditionalSuppression.Operand}\"");
            }
            SummarySuppressionBox.Text = LocalizationService.TranslateRuntimeText(suppParts.Count > 0 ? string.Join("；", suppParts) : "<无>");

            var offsetUnitLabel = (tr?.DateTimeOffsetUnit ?? DateTimeOffsetUnit.Days) switch
            {
                DateTimeOffsetUnit.Years => "年",
                DateTimeOffsetUnit.Months => "月",
                DateTimeOffsetUnit.Hours => "小时",
                DateTimeOffsetUnit.Minutes => "分钟",
                DateTimeOffsetUnit.Seconds => "秒",
                _ => "天"
            };
            if (tr != null && !string.IsNullOrEmpty(tr.DateTimeOffsetFieldId))
            {
                var offsetField = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, tr.DateTimeOffsetFieldId, StringComparison.Ordinal));
                var fieldLabel = offsetField?.DisplayName ?? tr.DateTimeOffsetFieldId;
                SummaryOffsetBox.Text = $"变量「{fieldLabel}」({offsetUnitLabel})";
            }
            else if (tr != null && tr.DateTimeOffsetAmount != 0)
            {
                SummaryOffsetBox.Text = $"{(tr.DateTimeOffsetAmount > 0 ? "+" : string.Empty)}{tr.DateTimeOffsetAmount} {offsetUnitLabel}";
            }
            else
            {
                SummaryOffsetBox.Text = UnnamedDisplay;
            }

            var filterParts = new List<string>();
            if (effectiveFilter != SegmentCharacterFilter.All) filterParts.Add(SegmentValueResolver.DescribeFilter(effectiveFilter));
            if (tr?.CaseMode == TextCaseMode.Upper) filterParts.Add("全大写");
            else if (tr?.CaseMode == TextCaseMode.Lower) filterParts.Add("全小写");
            SummaryFilterBox.Text = LocalizationService.TranslateRuntimeText(filterParts.Count > 0 ? string.Join("，", filterParts) : "<无>");

            var truncParts = new List<string>();
            if (tr?.TrimLeft == true) truncParts.Add("去左空格");
            if (tr?.TrimRight == true) truncParts.Add("去右空格");
            if (tr != null && tr.DiscardLeftCount > 0) truncParts.Add($"丢弃左 {tr.DiscardLeftCount} 位");
            if (tr != null && tr.DiscardRightCount > 0) truncParts.Add($"丢弃右 {tr.DiscardRightCount} 位");
            if (tr != null && tr.TruncateMode == TruncateMode.KeepLeft && tr.TruncateLength > 0) truncParts.Add($"保留左 {tr.TruncateLength} 位");
            else if (tr != null && tr.TruncateMode == TruncateMode.KeepRight && tr.TruncateLength > 0) truncParts.Add($"保留右 {tr.TruncateLength} 位");
            SummaryTruncateBox.Text = LocalizationService.TranslateRuntimeText(truncParts.Count > 0 ? string.Join("，", truncParts) : "<无>");

            var lenParts = new List<string>();
            if (minLen.HasValue) lenParts.Add($"最小 {minLen.Value} 位");
            if (maxLen.HasValue) lenParts.Add($"最大 {maxLen.Value} 位");
            if (tr != null && tr.PaddingDirection != PaddingDirection.None)
            {
                var ch = string.IsNullOrEmpty(tr.PaddingChar) ? "0" : tr.PaddingChar!;
                lenParts.Add(tr.PaddingDirection == PaddingDirection.Left ? $"左补 '{ch}'" : $"右补 '{ch}'");
            }
            SummaryCharCountBox.Text = LocalizationService.TranslateRuntimeText(lenParts.Count > 0 ? string.Join("，", lenParts) : "<无>");

            if (isSerialEnabled && linkedField?.SerialRule != null)
            {
                var sr = linkedField.SerialRule;
                var dirLabel = sr.Direction == SerialDirection.Descending ? "递减 -" : "递增 +";
                var radixLabel = sr.EffectiveRadix != 10 ? $"，{sr.EffectiveRadix} 进制" : string.Empty;
                var resetAtLabel = sr.ResetAt.HasValue ? $"，到 {sr.ResetAt.Value} 重置" : string.Empty;
                var copiesLabel = sr.EffectiveCopiesPerNumber > 1 ? $"，每号 {sr.EffectiveCopiesPerNumber} 份" : string.Empty;
                var resetLabel = sr.ResetPolicy switch
                {
                    SerialResetPolicy.Daily => "每天重置",
                    SerialResetPolicy.Monthly => "每月重置",
                    _ => "不重置"
                };
                SummarySerialBox.Text = LocalizationService.TranslateRuntimeText($"{dirLabel}{sr.EffectiveStep}，{sr.DigitLength} 位{radixLabel}{resetAtLabel}{copiesLabel}，{resetLabel}");
            }
            else
            {
                SummarySerialBox.Text = UnnamedDisplay;
            }

            var replaceCount = tr?.SearchReplace?.Count ?? 0;
            SummaryReplaceBox.Text = LocalizationService.TranslateRuntimeText(replaceCount > 0 ? $"{replaceCount} 条规则" : "<无>");

            var posEditCount = tr?.PositionEdits?.Count ?? 0;
            SummaryPosEditBox.Text = LocalizationService.TranslateRuntimeText(posEditCount > 0 ? $"{posEditCount} 条操作" : "<无>");

            var affixParts = new List<string>();
            if (!string.IsNullOrEmpty(tr?.Prefix)) affixParts.Add($"前缀 \"{FormatVisibleControlChars(tr!.Prefix)}\"");
            if (!string.IsNullOrEmpty(tr?.Suffix)) affixParts.Add($"后缀 \"{FormatVisibleControlChars(tr!.Suffix)}\"");
            if (!string.IsNullOrEmpty(tr?.DefaultValue)) affixParts.Add($"旧默认值 \"{tr!.DefaultValue}\"");
            SummaryAffixBox.Text = LocalizationService.TranslateRuntimeText(affixParts.Count > 0 ? string.Join("，", affixParts) : "<无>");
        }

        // ------------------------------------------------------------------
        // Substring editor: 数据源
        // ------------------------------------------------------------------

        private void OnSegmentKindChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing || _isLoading) return;
            if (SegKindCombo.SelectedItem is KindOpt opt)
            {
                var seg = SelectedSegment;
                if (seg != null && opt.Key == KindFixed && GetKindKey(seg) is KindDate or KindTime or KindSerial)
                {
                    return; // Already 一般数据 (with Date/Time or Serial data type)
                }
                SetSelectedSegmentKindForTest(opt.Key);
            }
        }

        internal bool SetSelectedSegmentKindForTest(string kindKey)
        {
            var seg = SelectedSegment;
            if (seg == null) return false;
            if (GetKindKey(seg) == kindKey) return true;

            Action? templateChange = null;
            switch (kindKey)
            {
                case KindFixed:
                    seg.IsObjectReference = false;
                    seg.IsFieldReference = false;
                    seg.Value = "文本";
                    if (seg.DataType != null && seg.DataType.ValueType is SegmentValueType.DateTime or SegmentValueType.SerialNumber)
                    {
                        seg.DataType = null;
                    }
                    break;
                case KindManual:
                case KindDate:
                case KindTime:
                case KindSerial:
                {
                    var st = KindToSourceType(kindKey);
                    var existing = (kindKey is KindDate or KindTime)
                        ? _template.Fields.FirstOrDefault(f => f.SourceType == FieldSourceType.CurrentDate || f.SourceType == FieldSourceType.CurrentTime)
                        : _template.Fields.FirstOrDefault(f => f.SourceType == st);
                    if (existing == null)
                    {
                        var created = CreateFieldForKind(kindKey);
                        templateChange = () => _template.Fields.Add(created);
                        existing = created;
                    }
                    seg.IsObjectReference = false;
                    seg.IsFieldReference = true;
                    seg.Value = existing.Id;
                    seg.DataType = null;
                    break;
                }
                case KindObject:
                {
                    var refs = SegmentValueResolver.GetReferenceableElements(_template, Element!.Id);
                    if (refs.Count == 0)
                    {
                        ShowError("当前模板中没有可引用的其他文字或条码对象。");
                        SyncSegmentEditor();
                        return false;
                    }
                    seg.IsFieldReference = false;
                    seg.IsObjectReference = true;
                    seg.Value = refs[0].Id;
                    if (seg.DataType != null && seg.DataType.ValueType is SegmentValueType.DateTime or SegmentValueType.SerialNumber)
                    {
                        seg.DataType = null;
                    }
                    else if (seg.DataType != null &&
                             (seg.DataType.ValueType == SegmentValueType.Date || seg.DataType.ValueType == SegmentValueType.Time) &&
                             seg.DataType.DateTimeSource == DateTimeSourceMode.SystemClock)
                    {
                        seg.DataType.DateTimeSource = DateTimeSourceMode.DataSourceValue;
                    }
                    break;
                }
                default:
                    return false;
            }

            return CommitSegments(templateChange);
        }

        internal bool SetSelectedFixedTextForTest(string text)
        {
            var seg = SelectedSegment;
            if (seg == null) return false;
            var parsed = ParseVisibleControlChars(text ?? string.Empty);

            if (seg.Kind == SegmentSourceKind.FixedText)
            {
                if (string.Equals(seg.Value, parsed, StringComparison.Ordinal)) return true;
                seg.Value = parsed;
                return CommitSegments();
            }

            if (seg.Kind == SegmentSourceKind.FieldReference)
            {
                var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                if (field != null && field.SourceType == FieldSourceType.ManualInput)
                {
                    if (string.Equals(field.DefaultValue, parsed, StringComparison.Ordinal)) return true;
                    return CommitSegments(() => field.DefaultValue = parsed);
                }
            }

            return false;
        }

        private void OnSegmentTextCommit(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_isSyncing) return;
            SetSelectedFixedTextForTest(SegFixedTextBox.Text ?? string.Empty);
        }

        private void OnSegmentTextKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            SetSelectedFixedTextForTest(SegFixedTextBox.Text ?? string.Empty);
        }

        private void OnAffixControlCharButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;
            var targetBox = ReferenceEquals(btn, SegSuffixControlCharBtn) ? SegSuffixBox : SegPrefixBox;
            var menu = BuildAsciiControlCharMenu(token =>
            {
                var marker = $"«{token}»";
                var caret = targetBox.CaretIndex;
                var current = targetBox.Text ?? string.Empty;
                if (caret < 0 || caret > current.Length) caret = current.Length;
                targetBox.Text = current.Insert(caret, marker);
                targetBox.CaretIndex = caret + marker.Length;
                CommitTransformFromControls();
                targetBox.Focus();
            });
            menu.PlacementTarget = btn;
            menu.Placement = PlacementMode.Right;
            menu.IsOpen = true;
        }

        private static ContextMenu BuildAsciiControlCharMenu(Action<string> onSelectToken)
        {
            var menu = new ContextMenu { MaxHeight = 420 };
            (string? Token, string? Label)[] items =
            {
                ("NUL", "NUL   Null 字符 (0x00)"),
                (null, null),
                ("SOH", "SOH   标题开始 (0x01)"),
                ("STX", "STX   文本开始 (0x02)"),
                ("ETX", "ETX   文本结尾 (0x03)"),
                ("EOT", "EOT   传送结束 (0x04)"),
                ("ETB", "ETB   信息块传输结束 (0x17)"),
                ("EM",  "EM    中间结尾 (0x19)"),
                (null, null),
                ("ENQ", "ENQ   询问符 (0x05)"),
                ("ACK", "ACK   肯定符 (0x06)"),
                ("BEL", "BEL   报警符 (0x07)"),
                ("BS",  "BS    退格 (0x08)"),
                ("HT",  "HT    水平制表符 (0x09)"),
                ("VT",  "VT    纵向制表符 (0x0B)"),
                (null, null),
                ("FF",  "FF    换页 (0x0C)"),
                ("CR",  "CR    回车 (0x0D)"),
                ("LF",  "LF    换行 (0x0A)"),
                (null, null),
                ("SO",  "SO    移出 (0x0E)"),
                ("SI",  "SI    移入 (0x0F)"),
                ("DLE", "DLE   数据链接转义 (0x10)"),
                (null, null),
                ("DC1", "DC1   设备控制 1 (XON, 0x11)"),
                ("DC2", "DC2   设备控制 2 (0x12)"),
                ("DC3", "DC3   设备控制 3 (XOFF, 0x13)"),
                ("DC4", "DC4   设备控制 4 (0x14)"),
                (null, null),
                ("FS",  "FS    文件分隔符 (0x1C)"),
                ("GS",  "GS    组分隔符 (0x1D)"),
                ("RS",  "RS    记录分隔符 (0x1E)"),
                ("US",  "US    单元分隔符 (0x1F)"),
                (null, null),
                ("NAK", "NAK   否认 (0x15)"),
                ("SYN", "SYN   同步空闲 (0x16)"),
                ("CAN", "CAN   取消 (0x18)"),
                ("SUB", "SUB   代替 (0x1A)"),
                ("ESC", "ESC   转义符 (0x1B)"),
                ("DEL", "DEL   删除 (0x7F)")
            };

            foreach (var (token, label) in items)
            {
                if (token == null)
                {
                    menu.Items.Add(new Separator());
                    continue;
                }
                var t = token;
                var mi = new MenuItem { Header = label, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI") };
                mi.Click += (_, _) => onSelectToken(t);
                menu.Items.Add(mi);
            }
            return menu;
        }

        private void OnControlCharButtonClick(object sender, RoutedEventArgs e)
        {
            var menu = BuildAsciiControlCharMenu(token =>
            {
                var marker = $"«{token}»";
                var caret = SegFixedTextBox.CaretIndex;
                var current = SegFixedTextBox.Text ?? string.Empty;
                if (caret < 0 || caret > current.Length) caret = current.Length;
                SegFixedTextBox.Text = current.Insert(caret, marker);
                SegFixedTextBox.CaretIndex = caret + marker.Length;
                SetSelectedFixedTextForTest(SegFixedTextBox.Text);
                SegFixedTextBox.Focus();
            });
            menu.PlacementTarget = SegControlCharBtn;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void OnInsertControlCharClick(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem mi || mi.Tag is not string token) return;
            var marker = $"«{token}»";
            var caret = SegFixedTextBox.CaretIndex;
            var current = SegFixedTextBox.Text ?? string.Empty;
            if (caret < 0 || caret > current.Length) caret = current.Length;
            SegFixedTextBox.Text = current.Insert(caret, marker);
            SegFixedTextBox.CaretIndex = caret + marker.Length;
            SetSelectedFixedTextForTest(SegFixedTextBox.Text);
            SegFixedTextBox.Focus();
        }

        private void OnSegmentNameCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitSegmentName();

        private void OnSegmentNameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitSegmentName();
        }

        private void CommitSegmentName()
        {
            if (_isSyncing || _isLoading) return;
            var seg = SelectedSegment;
            if (seg == null) return;

            var rawName = (SegFieldNameBox.Text ?? string.Empty).Trim();
            var wantUnnamed = rawName.Length == 0 || string.Equals(rawName, UnnamedDisplay, StringComparison.OrdinalIgnoreCase);

            if (seg.Kind == SegmentSourceKind.FixedText)
            {
                if (wantUnnamed) return;
                ShareEmbeddedSegmentWithName(rawName);
                return;
            }

            if (seg.Kind == SegmentSourceKind.FieldReference)
            {
                var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                if (field == null) return;

                if (wantUnnamed && field.SourceType == FieldSourceType.ManualInput)
                {
                    UnshareManualSegmentToFixed(field);
                    return;
                }

                CommitFieldProperties();
            }
        }

        internal bool ShareEmbeddedSegmentWithNameForTest(string name) => ShareEmbeddedSegmentWithName(name);

        private bool ShareEmbeddedSegmentWithName(string name)
        {
            var seg = SelectedSegment;
            if (seg == null || seg.Kind != SegmentSourceKind.FixedText) return false;
            var trimmed = (name ?? string.Empty).Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, UnnamedDisplay, StringComparison.OrdinalIgnoreCase)) return false;

            if (seg.DataType != null &&
                (seg.DataType.ValueType == SegmentValueType.Date || seg.DataType.ValueType == SegmentValueType.Time) &&
                seg.DataType.DateTimeSource == DateTimeSourceMode.SystemClock)
            {
                seg.DataType.DateTimeSource = DateTimeSourceMode.DataSourceValue;
            }

            var existing = _template.Fields.FirstOrDefault(f =>
                f.SourceType == FieldSourceType.ManualInput &&
                string.Equals(f.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                seg.IsObjectReference = false;
                seg.IsFieldReference = true;
                seg.Value = existing.Id;
                return CommitSegments();
            }

            var initialVal = seg.Value ?? string.Empty;
            var upperName = trimmed.ToUpperInvariant();
            var created = new TemplateField
            {
                Id = "f_manual_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = upperName,
                SdkFieldName = upperName,
                SourceType = FieldSourceType.ManualInput,
                DefaultValue = initialVal
            };
            seg.IsObjectReference = false;
            seg.IsFieldReference = true;
            seg.Value = created.Id;
            return CommitSegments(() => _template.Fields.Add(created));
        }

        internal bool UnshareManualSegmentToFixedForTest()
        {
            var seg = SelectedSegment;
            if (seg == null || seg.Kind != SegmentSourceKind.FieldReference) return false;
            var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
            if (field == null || field.SourceType != FieldSourceType.ManualInput) return false;
            return UnshareManualSegmentToFixed(field);
        }

        private bool UnshareManualSegmentToFixed(TemplateField field)
        {
            var seg = SelectedSegment;
            if (seg == null) return false;
            var preserved = field.DefaultValue
                ?? (_manualValues != null && _manualValues.TryGetValue(field.Id, out var val) && val != null ? val : string.Empty);
            seg.IsObjectReference = false;
            seg.IsFieldReference = false;
            seg.Value = preserved;
            return CommitSegments();
        }

        private void OnSegShareMenuClick(object sender, RoutedEventArgs e)
        {
            var seg = SelectedSegment;
            if (seg == null || SegShareContextMenu == null) return;
            SegShareContextMenu.Items.Clear();

            var kind = GetKindKey(seg);
            var isEmbedded = kind is KindFixed or KindManual;
            var isDate = kind is KindDate or KindTime;
            var isSerial = kind == KindSerial;

            IEnumerable<TemplateField> matchingFields = isEmbedded
                ? _template.Fields.Where(f => f.SourceType == FieldSourceType.ManualInput)
                : isDate
                    ? _template.Fields.Where(f => f.SourceType is FieldSourceType.CurrentDate or FieldSourceType.CurrentTime)
                    : isSerial
                        ? _template.Fields.Where(f => f.SourceType == FieldSourceType.SerialNumber)
                        : Enumerable.Empty<TemplateField>();

            var list = matchingFields.ToList();
            if (list.Count > 0)
            {
                foreach (var f in list)
                {
                    var fid = f.Id;
                    var isCurrent = seg.Kind == SegmentSourceKind.FieldReference && string.Equals(seg.Value, fid, StringComparison.Ordinal);
                    var mi = new MenuItem { Header = isCurrent ? $"✓ {f.DisplayName}" : f.DisplayName };
                    mi.Click += (_, _) =>
                    {
                        if (isEmbedded && seg.DataType != null &&
                            (seg.DataType.ValueType == SegmentValueType.Date || seg.DataType.ValueType == SegmentValueType.Time) &&
                            seg.DataType.DateTimeSource == DateTimeSourceMode.SystemClock)
                        {
                            seg.DataType.DateTimeSource = DateTimeSourceMode.DataSourceValue;
                        }
                        seg.IsObjectReference = false;
                        seg.IsFieldReference = true;
                        seg.Value = fid;
                        CommitSegments();
                    };
                    SegShareContextMenu.Items.Add(mi);
                }
                SegShareContextMenu.Items.Add(new Separator());
            }

            var newMi = new MenuItem { Header = LocalizationService.TranslateRuntimeText(isEmbedded ? "＋ 新建变量" : "＋ 新建共享数据源") };
            newMi.Click += (_, _) =>
            {
                var targetKind = isEmbedded ? KindManual : (isDate ? KindDate : KindSerial);
                var created = CreateFieldForKind(targetKind);
                if (isEmbedded && seg.Kind == SegmentSourceKind.FixedText)
                {
                    created.DefaultValue = seg.Value ?? string.Empty;
                }
                if (isEmbedded && seg.DataType != null &&
                    (seg.DataType.ValueType == SegmentValueType.Date || seg.DataType.ValueType == SegmentValueType.Time) &&
                    seg.DataType.DateTimeSource == DateTimeSourceMode.SystemClock)
                {
                    seg.DataType.DateTimeSource = DateTimeSourceMode.DataSourceValue;
                }
                seg.IsObjectReference = false;
                seg.IsFieldReference = true;
                seg.Value = created.Id;
                CommitSegments(() => _template.Fields.Add(created));
            };
            SegShareContextMenu.Items.Add(newMi);

            if (kind == KindManual)
            {
                var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                if (field != null)
                {
                    var unshareMi = new MenuItem { Header = LocalizationService.TranslateRuntimeText("取消共享（改为仅本对象固定文本）") };
                    unshareMi.Click += (_, _) => UnshareManualSegmentToFixed(field);
                    SegShareContextMenu.Items.Add(unshareMi);
                }
            }

            SegShareContextMenu.PlacementTarget = SegShareMenuBtn;
            SegShareContextMenu.Placement = PlacementMode.Bottom;
            SegShareContextMenu.IsOpen = true;
        }

        private void OnSegmentFieldChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing || _isLoading) return;
            if (SegFieldCombo.SelectedItem is not FieldOpt opt) return;
            var seg = SelectedSegment;
            if (seg == null) return;

            if (opt.FieldId == NewFieldOptionId)
            {
                var created = CreateFieldForKind(GetKindKey(seg));
                seg.IsFieldReference = true;
                seg.IsObjectReference = false;
                seg.Value = created.Id;
                CommitSegments(() => _template.Fields.Add(created));
                return;
            }

            if (string.Equals(seg.Value, opt.FieldId, StringComparison.Ordinal)) return;
            seg.Value = opt.FieldId;
            CommitSegments();
        }

        private void OnSegmentObjectChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing || _isLoading) return;
            if (SegObjectCombo.SelectedItem is not ObjOpt opt) return;
            var seg = SelectedSegment;
            if (seg == null || string.Equals(seg.Value, opt.ElementId, StringComparison.Ordinal)) return;
            seg.Value = opt.ElementId;
            CommitSegments();
        }

        private void OnSegmentFieldPropCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitFieldProperties();

        private void OnSegmentFieldPropKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitFieldProperties();
        }

        private void OnSegmentFieldPropClick(object sender, RoutedEventArgs e) => CommitFieldProperties();

        private void OnSegmentHriVisibleClick(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _isSyncing || SelectedSegment == null || Element is not BarcodeElement) return;
            SelectedSegment.HriVisible = SegHriVisibleCheck.IsChecked == true;
            CommitSegments(null, _selectedSegmentIndex);
        }

        private void OnSegDateFormatPresetClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string fmt)
            {
                SegDateFormatBox.Text = fmt;
                CommitDataTypeFromControls();
            }
        }

        internal bool CommitFieldPropertiesForTest() => CommitFieldProperties();

        /// <summary>Edits the shared template field behind the selected substring (name / SDK / required / length / date-time format).</summary>
        private bool CommitFieldProperties()
        {
            if (_isSyncing || _isLoading) return false;
            var seg = SelectedSegment;
            if (seg == null || seg.Kind != SegmentSourceKind.FieldReference) return false;
            var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
            if (field == null) return false;

            var rawName = (SegFieldNameBox.Text ?? string.Empty).Trim();
            if (rawName.Length == 0)
            {
                ShowError("字段名称不能为空。");
                return false;
            }

            // REQ-DES-04 (T2.26): normalize edited field names to uppercase while preserving untouched legacy names.
            var existingName = (field.DisplayName ?? string.Empty).Trim();
            var name = string.Equals(rawName, existingName, StringComparison.Ordinal)
                ? rawName
                : rawName.ToUpperInvariant();
            if (!string.Equals(SegFieldNameBox.Text, name, StringComparison.Ordinal))
            {
                _isSyncing = true;
                try { SegFieldNameBox.Text = name; }
                finally { _isSyncing = false; }
            }

            var sdk = field.SdkFieldName;
            int? fixedLength = field.FixedLength;
            var required = field.IsRequired;
            var format = field.DateTimeFormat;

            if (field.SourceType == FieldSourceType.ManualInput)
            {
                if (!string.Equals(name, (field.DisplayName ?? string.Empty).Trim(), StringComparison.Ordinal))
                {
                    sdk = name;
                }
                var lenText = (SegFixedLengthBox.Text ?? string.Empty).Trim();
                if (lenText.Length == 0)
                {
                    fixedLength = null;
                }
                else if (int.TryParse(lenText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) && len > 0)
                {
                    fixedLength = len;
                }
                else
                {
                    ShowError("固定长度必须为大于 0 的整数，或留空表示不限制。");
                    return false;
                }
                required = SegRequiredCheck.IsChecked == true;
            }
            else if (field.SourceType is FieldSourceType.CurrentDate or FieldSourceType.CurrentTime)
            {
                var fmt = (SegDateFormatBox.Text ?? string.Empty).Trim();
                if (fmt.Length == 0)
                {
                    ShowError("日期/时间格式不能为空。");
                    return false;
                }
                try
                {
                    _ = DateTime.Now.ToString(fmt, CultureInfo.InvariantCulture);
                }
                catch (FormatException)
                {
                    ShowError($"日期/时间格式「{fmt}」无效。");
                    return false;
                }
                format = fmt;
            }

            if (name == field.DisplayName && sdk == field.SdkFieldName && fixedLength == field.FixedLength &&
                required == field.IsRequired && format == field.DateTimeFormat)
            {
                return true;
            }

            return CommitSegments(() =>
            {
                field.DisplayName = name;
                field.SdkFieldName = sdk;
                field.FixedLength = fixedLength;
                field.IsRequired = required;
                field.DateTimeFormat = format;
            });
        }

        // ------------------------------------------------------------------
        // Substring editor: 数据类型
        // ------------------------------------------------------------------

        private void OnSegmentDataTypeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing || _isLoading || SegTextInfoPanel == null) return;
            if (ReferenceEquals(sender, SegValueTypeCombo))
            {
                var idx = SegValueTypeCombo.SelectedIndex;
                if (idx == 1 && (string.IsNullOrWhiteSpace(SegDateFormatBox.Text) || SegDateFormatBox.Text.Contains('H')))
                {
                    SegDateFormatBox.Text = SegmentValueResolver.DefaultDateFormat;
                }
                else if (idx == 2 && (string.IsNullOrWhiteSpace(SegDateFormatBox.Text) || SegDateFormatBox.Text.Contains('y')))
                {
                    SegDateFormatBox.Text = SegmentValueResolver.DefaultTimeFormat;
                }
            }
            UpdateDataTypePanels();
            CommitDataTypeFromControls();
        }

        private void OnSegmentDataTypeTextCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitDataTypeFromControls();

        private void OnSegmentDataTypeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitDataTypeFromControls();
        }

        private void OnSegmentDataTypeClick(object sender, RoutedEventArgs e) => CommitDataTypeFromControls();

        private bool CommitDataTypeFromControls()
        {
            if (_isSyncing || _isLoading || SelectedSegment == null) return false;
            var seg = SelectedSegment;
            var kind = GetKindKey(seg);
            var isGeneralSource = kind is KindFixed or KindDate or KindTime or KindSerial;
            var idx = SegValueTypeCombo.SelectedIndex;

            // T2.7-P2: Character template / Input mask / Custom character set
            var patternMode = Math.Max(0, SegCharPatternModeCombo.SelectedIndex);
            SegCharPatternBox.IsEnabled = patternMode > 0;
            var rawPattern = patternMode > 0 ? (SegCharPatternBox.Text ?? string.Empty) : string.Empty;
            var customSet = string.IsNullOrEmpty(SegCustomCharSetBox.Text) ? null : SegCustomCharSetBox.Text;
            var charTemplate = patternMode == 1 && rawPattern.Length > 0 ? rawPattern : null;
            var inputMask = patternMode == 2 && rawPattern.Length > 0 ? rawPattern : null;

            if (!string.IsNullOrEmpty(rawPattern) && !SegmentValueResolver.ValidateCharacterPattern(rawPattern, customSet, out var patErr))
            {
                ShowError($"字符模板/输入掩码无效：{patErr}");
                return false;
            }

            if (idx is 1 or 2)
            {
                var valueType = idx == 1 ? SegmentValueType.Date : SegmentValueType.Time;
                var sourceMode = (!isGeneralSource || SegDateSourceCombo.SelectedIndex == 1)
                    ? DateTimeSourceMode.DataSourceValue
                    : DateTimeSourceMode.SystemClock;
                var tz = (DateTimeTimeZoneMode)Math.Max(0, SegDateTimeZoneCombo.SelectedIndex);
                var fmt = (SegDateFormatBox.Text ?? string.Empty).Trim();
                if (fmt.Length == 0)
                {
                    fmt = valueType == SegmentValueType.Time
                        ? SegmentValueResolver.DefaultTimeFormat
                        : SegmentValueResolver.DefaultDateFormat;
                }
                try
                {
                    _ = DateTime.UtcNow.ToString(fmt, CultureInfo.InvariantCulture);
                }
                catch (FormatException)
                {
                    ShowError($"日期/时间格式「{fmt}」无效。");
                    return false;
                }

                var dtDate = new SegmentDataType
                {
                    ValueType = valueType,
                    DateTimeSource = sourceMode,
                    DateTimeFormat = fmt,
                    TimeZone = tz,
                    CharacterTemplate = charTemplate,
                    InputMask = inputMask,
                    CustomCharacterSet = customSet
                };
                return SetSelectedDataTypeForTest(dtDate);
            }

            if (idx == 3)
            {
                if (!int.TryParse((SegDecimalsBox.Text ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var places) ||
                    places < 0 || places > SegmentDataType.MaxDecimalPlaces)
                {
                    ShowError($"小数位数必须为 0 到 {SegmentDataType.MaxDecimalPlaces} 之间的整数。");
                    return false;
                }
                var dtNum = new SegmentDataType
                {
                    ValueType = SegmentValueType.Number,
                    DecimalPlaces = places,
                    UseThousandsSeparator = SegThousandsCheck.IsChecked == true,
                    SuppressLeadingZero = SegLeadingZeroCheck.IsChecked == false,
                    NegativeFormat = (NegativeNumberFormat)Math.Max(0, SegNegativeFormatCombo.SelectedIndex),
                    CharacterTemplate = charTemplate,
                    InputMask = inputMask,
                    CustomCharacterSet = customSet
                };
                return SetSelectedDataTypeForTest(dtNum);
            }

            // idx == 0: 文本
            return SetSelectedDataTypeForTest(new SegmentDataType
            {
                ValueType = SegmentValueType.Text,
                CharacterTemplate = charTemplate,
                InputMask = inputMask,
                CustomCharacterSet = customSet
            });
        }

        internal bool SetSelectedDataTypeForTest(SegmentDataType? dataType)
        {
            var seg = SelectedSegment;
            if (seg == null) return false;

            var kind = GetKindKey(seg);
            var isGeneralSource = kind is KindFixed or KindDate or KindTime or KindSerial;

            // Backward compat for legacy RC2 callers passing DateTime / SerialNumber
            if (dataType != null && dataType.ValueType is SegmentValueType.DateTime or SegmentValueType.SerialNumber)
            {
                if (!isGeneralSource)
                {
                    ShowError("变量和引用对象不可使用当前系统日期/时间或序列化。");
                    SyncSegmentEditor();
                    return false;
                }
                var targetKind = dataType.ValueType == SegmentValueType.DateTime ? KindDate : KindSerial;
                return SetSelectedSegmentKindForTest(targetKind);
            }

            if (dataType != null && (dataType.ValueType == SegmentValueType.Date || dataType.ValueType == SegmentValueType.Time))
            {
                if ((!isGeneralSource || kind == KindSerial) && dataType.DateTimeSource == DateTimeSourceMode.SystemClock)
                {
                    ShowError(kind == KindSerial
                        ? "已启用序列化的子字符串不可同时使用当前系统日期/时间，请先关闭序列化。"
                        : "变量和引用对象不可使用当前系统日期/时间，请改为解析数据源值。");
                    SyncSegmentEditor();
                    return false;
                }

                // If switching a legacy CurrentDate/CurrentTime field to DataSourceValue, detach to FixedText
                if ((kind is KindDate or KindTime) && dataType.DateTimeSource == DateTimeSourceMode.DataSourceValue)
                {
                    seg.IsObjectReference = false;
                    seg.IsFieldReference = false;
                    seg.Value = dataType.ValueType == SegmentValueType.Time ? "12:00:00" : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }

                // Also sync legacy CurrentDate/CurrentTime field DateTimeFormat if still referencing one
                Action? fieldSync = null;
                if (seg.Kind == SegmentSourceKind.FieldReference && !string.IsNullOrWhiteSpace(dataType.DateTimeFormat))
                {
                    var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                    if (field != null && field.SourceType is FieldSourceType.CurrentDate or FieldSourceType.CurrentTime)
                    {
                        var newFmt = dataType.DateTimeFormat;
                        fieldSync = () => field.DateTimeFormat = newFmt;
                    }
                }

                var normalizedDt = dataType.Clone();
                if (SameDataType(seg.DataType, normalizedDt) && fieldSync == null) return true;
                seg.DataType = normalizedDt;
                return CommitSegments(fieldSync);
            }

            // Switching from legacy CurrentDate/CurrentTime back to Text/Number -> revert to FixedText
            if (kind is KindDate or KindTime)
            {
                seg.IsObjectReference = false;
                seg.IsFieldReference = false;
                seg.Value = "文本";
                seg.DataType = dataType == null || dataType.IsDefault ? null : dataType.Clone();
                return CommitSegments();
            }

            var normalized = dataType == null || dataType.IsDefault ? null : dataType.Clone();
            if (SameDataType(seg.DataType, normalized)) return true;
            seg.DataType = normalized;
            return CommitSegments();
        }

        // ------------------------------------------------------------------
        // Substring editor: 转换
        // ------------------------------------------------------------------

        private void OnSegmentTransformClick(object sender, RoutedEventArgs e) => CommitTransformFromControls();

        private void OnClearLegacyDefaultClick(object sender, RoutedEventArgs e)
        {
            SegDefaultBox.Text = string.Empty;
            CommitTransformFromControls();
        }

        private void OnSerialEnabledCheckClick(object sender, RoutedEventArgs e)
        {
            if (_isSyncing || _isLoading) return;
            var seg = SelectedSegment;
            if (seg == null) return;
            var kind = GetKindKey(seg);
            var isGeneralSource = kind is KindFixed or KindDate or KindTime or KindSerial;
            if (!isGeneralSource)
            {
                ShowError("变量和引用对象不可启用序列化递增。");
                SyncSegmentEditor();
                return;
            }

            if (SegSerialEnabledCheck.IsChecked == true)
            {
                SetSelectedSegmentKindForTest(KindSerial);
            }
            else if (kind == KindSerial)
            {
                var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                var fallbackText = field?.SerialRule != null
                    ? BatchDataExpander.FormatSerial(field.SerialRule, field.SerialRule.InitialStart)
                    : "0001";
                seg.IsObjectReference = false;
                seg.IsFieldReference = false;
                seg.Value = fallbackText;
                if (seg.DataType?.ValueType == SegmentValueType.SerialNumber)
                {
                    seg.DataType = null;
                }
                CommitSegments();
            }
        }

        private void OnSerialResetChanged(object sender, SelectionChangedEventArgs e) => CommitSerialRuleFromControls();
        private void OnSerialRuleClick(object sender, RoutedEventArgs e) => CommitSerialRuleFromControls();
        private void OnSerialRuleCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitSerialRuleFromControls();
        private void OnSerialRuleKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitSerialRuleFromControls();
        }

        private bool CommitSerialRuleFromControls()
        {
            if (_isSyncing || _isLoading) return false;
            var seg = SelectedSegment;
            if (seg == null || GetKindKey(seg) != KindSerial) return false;
            var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
            if (field == null || field.SourceType != FieldSourceType.SerialNumber) return false;

            if (!int.TryParse((SegSerialDigitsBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var digits) ||
                digits < 1 || digits > 18)
            {
                ShowError("流水号数字位数必须为 1 到 18 之间的整数。");
                return false;
            }
            var direction = (SerialDirection)Math.Max(0, SegSerialDirectionCombo.SelectedIndex);
            var radix = SegSerialRadixCombo.SelectedIndex switch { 1 => 36, 2 => 34, _ => 10 };
            var maxVal = BatchDataExpander.ComputeMaxSerialValue(digits, radix);
            if (!long.TryParse((SegSerialStartBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ||
                start < 0 || start > maxVal)
            {
                ShowError($"初始起始号必须为 0 到 {maxVal} 之间的整数（符合 {digits} 位 {radix} 进制上限）。");
                return false;
            }
            if (!int.TryParse((SegSerialStepBox.Text ?? "1").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step) ||
                step < 1)
            {
                ShowError("序列化步长必须为大于 0 的整数。");
                return false;
            }

            long? resetAt = null;
            var resetAtText = (SegSerialResetAtBox.Text ?? string.Empty).Trim();
            if (resetAtText.Length > 0)
            {
                if (!long.TryParse(resetAtText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedResetAt))
                {
                    ShowError("到达指定值重置必须为整数，留空表示不限。");
                    return false;
                }
                resetAt = parsedResetAt;
            }

            int? copiesPerNum = null;
            var copiesText = (SegSerialCopiesPerNumBox.Text ?? string.Empty).Trim();
            if (copiesText.Length > 0)
            {
                if (!int.TryParse(copiesText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCopies) || parsedCopies < 1)
                {
                    ShowError("每序号份数必须为大于 0 的整数，留空或 1 表示继承批次设置。");
                    return false;
                }
                copiesPerNum = parsedCopies == 1 ? (int?)null : parsedCopies;
            }

            var resetPolicy = (SerialResetPolicy)Math.Max(0, SegSerialResetCombo.SelectedIndex);
            var preserveLen = SegSerialPreserveLenCheck.IsChecked != false;

            var candidate = new SerialRule
            {
                Prefix = field.SerialRule?.Prefix ?? string.Empty,
                Suffix = field.SerialRule?.Suffix ?? string.Empty,
                DigitLength = digits,
                InitialStart = start,
                Step = step == 1 ? (int?)null : step,
                ResetPolicy = resetPolicy,
                PreserveCharacterLength = preserveLen,
                Direction = direction,
                Radix = radix == 10 ? (int?)null : radix,
                ResetAt = resetAt,
                CopiesPerNumber = copiesPerNum
            };

            if (!BatchDataExpander.ValidateSerialRule(candidate, field.DisplayName, out _, out var ruleErr))
            {
                ShowError(ruleErr ?? "序列化规则配置无效。");
                return false;
            }

            return CommitSegments(() =>
            {
                field.SerialRule ??= new SerialRule();
                field.SerialRule.DigitLength = candidate.DigitLength;
                field.SerialRule.InitialStart = candidate.InitialStart;
                field.SerialRule.Step = candidate.Step;
                field.SerialRule.ResetPolicy = candidate.ResetPolicy;
                field.SerialRule.PreserveCharacterLength = candidate.PreserveCharacterLength;
                field.SerialRule.Direction = candidate.Direction;
                field.SerialRule.Radix = candidate.Radix;
                field.SerialRule.ResetAt = candidate.ResetAt;
                field.SerialRule.CopiesPerNumber = candidate.CopiesPerNumber;
            });
        }

        private void OnSerialResetNowClick(object sender, RoutedEventArgs e) => ResetSelectedSerialProgressForTest();

        internal bool ResetSelectedSerialProgressForTest()
        {
            var seg = SelectedSegment;
            if (seg == null || GetKindKey(seg) != KindSerial) return false;
            var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
            if (field == null) return false;

            if (_onResetSerialProgress != null)
            {
                var (success, errMsg) = _onResetSerialProgress(field.Id);
                if (!success)
                {
                    ShowError(errMsg ?? "重置流水号进度失败，已保留原进度。");
                    return false;
                }
                _runtimeState?.SerialProgressMap.Remove(field.Id);
                _onRuntimeStateChanged?.Invoke();
                SyncSegmentEditor();
                return true;
            }

            if (_runtimeState == null || !_runtimeState.SerialProgressMap.Remove(field.Id)) return false;
            _onRuntimeStateChanged?.Invoke();
            SyncSegmentEditor();
            return true;
        }

        private void OnSegmentTransformChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing || _isLoading || SegTruncateLengthBox == null) return;
            SegTruncateLengthBox.IsEnabled = SegTruncateCombo.SelectedIndex > 0;
            SegPadCharBox.IsEnabled = SegPadDirectionCombo.SelectedIndex > 0;
            if (SegOffsetModeCombo != null)
            {
                var useVarOffset = SegOffsetModeCombo.SelectedIndex == 1;
                SegOffsetFixedPanel.Visibility = useVarOffset ? Visibility.Collapsed : Visibility.Visible;
                SegOffsetFieldPanel.Visibility = useVarOffset ? Visibility.Visible : Visibility.Collapsed;
            }
            if (SegTruncateCombo.SelectedIndex > 0 && string.IsNullOrWhiteSpace(SegTruncateLengthBox.Text))
            {
                if (ReferenceEquals(sender, SegTruncateCombo))
                {
                    SegTruncateLengthBox.Focus();
                    return;
                }
            }
            CommitTransformFromControls();
        }

        private void OnSegmentTransformTextCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitTransformFromControls();

        private void OnSegmentTransformKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitTransformFromControls();
        }

        private bool CommitTransformFromControls()
        {
            if (_isSyncing || _isLoading) return false;
            var seg = SelectedSegment;
            if (seg == null) return false;

            SegCondSuppressPanel.Visibility = SegCondSuppressEnabledCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            var useVarOffset = SegOffsetModeCombo.SelectedIndex == 1;
            int offsetAmount = 0;
            string? offsetFieldId = null;
            if (useVarOffset)
            {
                if (SegOffsetFieldCombo.SelectedItem is FieldOpt opt && !string.IsNullOrWhiteSpace(opt.FieldId))
                {
                    offsetFieldId = opt.FieldId;
                }
                else
                {
                    ShowError("请选择一个有效的偏移量引用字段。");
                    return false;
                }
            }
            else
            {
                if (!int.TryParse((SegOffsetAmountBox.Text ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out offsetAmount))
                {
                    ShowError("日期/时间偏移量必须为整数（正数向后，负数向前，0 为不偏移）。");
                    return false;
                }
            }

            ConditionalSuppressionRule? condSupp = null;
            if (SegCondSuppressEnabledCheck.IsChecked == true)
            {
                var op = (ConditionalSuppressionOperator)Math.Max(0, SegCondSuppressOpCombo.SelectedIndex);
                var operand = SegCondSuppressOperandBox.Text ?? string.Empty;
                if (op == ConditionalSuppressionOperator.Regex)
                {
                    try
                    {
                        _ = new System.Text.RegularExpressions.Regex(operand, System.Text.RegularExpressions.RegexOptions.None, SegmentValueResolver.RegexTimeout);
                    }
                    catch (ArgumentException)
                    {
                        ShowError("条件抑制正则表达式语法无效。");
                        return false;
                    }
                }
                condSupp = new ConditionalSuppressionRule { Operator = op, Operand = operand };
            }

            if (!int.TryParse((SegDiscardLeftBox.Text ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var discardLeft) || discardLeft < 0)
            {
                ShowError("丢弃左侧字符数必须为非负整数。");
                return false;
            }

            if (!int.TryParse((SegDiscardRightBox.Text ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var discardRight) || discardRight < 0)
            {
                ShowError("丢弃右侧字符数必须为非负整数。");
                return false;
            }

            int? minLen = null;
            var minText = (SegMinLengthBox.Text ?? string.Empty).Trim();
            if (minText.Length > 0)
            {
                if (!int.TryParse(minText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v <= 0)
                {
                    ShowError("最小字符数必须为大于 0 的整数，留空表示不限。");
                    return false;
                }
                minLen = v;
            }

            int? maxLen = null;
            var maxText = (SegMaxLengthBox.Text ?? string.Empty).Trim();
            if (maxText.Length > 0)
            {
                if (!int.TryParse(maxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v <= 0)
                {
                    ShowError("最大字符数必须为大于 0 的整数，留空表示不限。");
                    return false;
                }
                maxLen = v;
            }

            if (minLen.HasValue && maxLen.HasValue && minLen.Value > maxLen.Value)
            {
                ShowError("最小字符数不能大于最大字符数。");
                return false;
            }

            var padDir = (PaddingDirection)Math.Max(0, SegPadDirectionCombo.SelectedIndex);
            var padChar = padDir != PaddingDirection.None
                ? (string.IsNullOrEmpty(SegPadCharBox.Text) ? "0" : SegPadCharBox.Text.Substring(0, 1))
                : null;

            var transform = new SegmentTransform
            {
                Prefix = ParseVisibleControlChars(SegPrefixBox.Text ?? string.Empty),
                Suffix = ParseVisibleControlChars(SegSuffixBox.Text ?? string.Empty),
                DefaultValue = string.IsNullOrEmpty(SegDefaultBox.Text) ? null : SegDefaultBox.Text,
                SuppressionMode = (SuppressionMode)Math.Max(0, SegSuppressionCombo.SelectedIndex),
                DateTimeOffsetAmount = offsetAmount,
                DateTimeOffsetFieldId = offsetFieldId,
                DateTimeOffsetUnit = (DateTimeOffsetUnit)Math.Max(0, SegOffsetUnitCombo.SelectedIndex),
                ConditionalSuppression = condSupp,
                CharacterFilter = (SegmentCharacterFilter)Math.Max(0, SegFilterCombo.SelectedIndex),
                CaseMode = (TextCaseMode)Math.Max(0, SegCaseCombo.SelectedIndex),
                TrimLeft = SegTrimLeftCheck.IsChecked == true,
                TrimRight = SegTrimRightCheck.IsChecked == true,
                DiscardLeftCount = discardLeft,
                DiscardRightCount = discardRight,
                TruncateMode = (TruncateMode)Math.Max(0, SegTruncateCombo.SelectedIndex),
                MinLength = minLen,
                MaxLength = maxLen,
                PaddingDirection = padDir,
                PaddingChar = padChar,
                SearchReplace = seg.Transform?.SearchReplace?.Select(r => new SearchReplaceRule { Find = r.Find, Replace = r.Replace, FirstOnly = r.FirstOnly, IsRegex = r.IsRegex }).ToList(),
                PositionEdits = seg.Transform?.PositionEdits?.Select(p => p.Clone()).ToList()
            };

            if (transform.TruncateMode != TruncateMode.None)
            {
                if (!int.TryParse((SegTruncateLengthBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) || len <= 0)
                {
                    ShowError("截断字符数必须为大于 0 的整数。");
                    return false;
                }
                transform.TruncateLength = len;
            }

            // Migrate legacy DataType.CharacterFilter into Transform.CharacterFilter cleanly
            if (seg.DataType != null && seg.DataType.CharacterFilter != SegmentCharacterFilter.All)
            {
                seg.DataType.CharacterFilter = SegmentCharacterFilter.All;
                if (seg.DataType.IsDefault) seg.DataType = null;
            }

            return SetSelectedTransformForTest(transform);
        }

        internal bool SetSelectedTransformForTest(SegmentTransform? transform, Action? extraTemplateChange = null)
        {
            var seg = SelectedSegment;
            if (seg == null) return false;
            if (transform != null && transform.TruncateMode != TruncateMode.None && transform.TruncateLength <= 0)
            {
                ShowError("截断字符数必须为大于 0 的整数。");
                return false;
            }
            var normalized = transform == null || transform.IsEmpty ? null : transform.Clone();
            if (SameTransform(seg.Transform, normalized) && extraTemplateChange == null) return true;
            seg.Transform = normalized;
            return CommitSegments(extraTemplateChange);
        }

        private void OnAddReplaceRuleClick(object sender, RoutedEventArgs e)
        {
            var seg = SelectedSegment;
            if (seg == null) return;
            var find = SegFindBox.Text ?? string.Empty;
            if (find.Length == 0)
            {
                ShowError("查找内容不能为空。");
                return;
            }
            var isRegex = SegReplaceRegexCheck.IsChecked == true;
            if (isRegex)
            {
                try
                {
                    _ = new System.Text.RegularExpressions.Regex(find, System.Text.RegularExpressions.RegexOptions.None, SegmentValueResolver.RegexTimeout);
                }
                catch (ArgumentException)
                {
                    ShowError("搜索替换正则表达式语法无效。");
                    return;
                }
            }
            var transform = seg.Transform?.Clone() ?? new SegmentTransform();
            transform.SearchReplace ??= new List<SearchReplaceRule>();
            transform.SearchReplace.Add(new SearchReplaceRule
            {
                Find = find,
                Replace = SegReplaceBox.Text ?? string.Empty,
                FirstOnly = SegReplaceFirstOnlyCheck.IsChecked == true,
                IsRegex = isRegex
            });
            SegFindBox.Text = string.Empty;
            SegReplaceBox.Text = string.Empty;
            SegReplaceFirstOnlyCheck.IsChecked = false;
            SegReplaceRegexCheck.IsChecked = false;
            SetSelectedTransformForTest(transform);
        }

        private void OnRemoveReplaceRuleClick(object sender, RoutedEventArgs e)
        {
            var seg = SelectedSegment;
            var idx = SegReplaceList.SelectedIndex;
            if (seg?.Transform?.SearchReplace == null || idx < 0 || idx >= seg.Transform.SearchReplace.Count) return;
            var transform = seg.Transform.Clone();
            transform.SearchReplace!.RemoveAt(idx);
            if (transform.SearchReplace.Count == 0) transform.SearchReplace = null;
            SetSelectedTransformForTest(transform);
        }

        private void OnPosEditKindChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SegPosEditTextBox == null || SegPosEditLengthBox == null) return;
            var isDelete = SegPosEditKindCombo.SelectedIndex == 1;
            SegPosEditTextBox.Visibility = isDelete ? Visibility.Collapsed : Visibility.Visible;
            SegPosEditLengthBox.Visibility = isDelete ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnAddPosEditRuleClick(object sender, RoutedEventArgs e)
        {
            var seg = SelectedSegment;
            if (seg == null) return;
            if (!int.TryParse((SegPosEditIndexBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 0)
            {
                ShowError("位置索引必须为大于或等于 0 的整数。");
                return;
            }
            var isDelete = SegPosEditKindCombo.SelectedIndex == 1;
            PositionEditRule rule;
            if (isDelete)
            {
                if (!int.TryParse((SegPosEditLengthBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) || len < 0)
                {
                    ShowError("删除长度必须为大于或等于 0 的整数。");
                    return;
                }
                rule = new PositionEditRule { Kind = PositionEditKind.Delete, Index = index, Length = len };
            }
            else
            {
                rule = new PositionEditRule { Kind = PositionEditKind.Insert, Index = index, Text = SegPosEditTextBox.Text ?? string.Empty };
            }

            var transform = seg.Transform?.Clone() ?? new SegmentTransform();
            transform.PositionEdits ??= new List<PositionEditRule>();
            transform.PositionEdits.Add(rule);
            SegPosEditTextBox.Text = string.Empty;
            SetSelectedTransformForTest(transform);
        }

        private void OnRemovePosEditRuleClick(object sender, RoutedEventArgs e)
        {
            var seg = SelectedSegment;
            var idx = SegPosEditList.SelectedIndex;
            if (seg?.Transform?.PositionEdits == null || idx < 0 || idx >= seg.Transform.PositionEdits.Count) return;
            var transform = seg.Transform.Clone();
            transform.PositionEdits!.RemoveAt(idx);
            if (transform.PositionEdits.Count == 0) transform.PositionEdits = null;
            SetSelectedTransformForTest(transform);
        }

        // ------------------------------------------------------------------
        // Preview
        // ------------------------------------------------------------------

        private Dictionary<string, string> BuildSampleFieldValues()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var now = DateTime.Now;
            foreach (var f in _template.Fields)
            {
                try
                {
                    values[f.Id] = f.SourceType switch
                    {
                        FieldSourceType.ManualInput => !string.IsNullOrEmpty(f.DefaultValue)
                            ? f.DefaultValue!
                            : (f.DefaultValue == null && _manualValues != null && _manualValues.TryGetValue(f.Id, out var v) && !string.IsNullOrEmpty(v)
                                ? v
                                : $"[{f.DisplayName}]"),
                        FieldSourceType.CurrentDate => now.ToString(string.IsNullOrWhiteSpace(f.DateTimeFormat) ? BatchDataExpander.DefaultDateFormat : f.DateTimeFormat, CultureInfo.InvariantCulture),
                        FieldSourceType.CurrentTime => now.ToString(string.IsNullOrWhiteSpace(f.DateTimeFormat) ? BatchDataExpander.DefaultTimeFormat : f.DateTimeFormat, CultureInfo.InvariantCulture),
                        FieldSourceType.SerialNumber when f.SerialRule != null => BatchDataExpander.FormatSerial(f.SerialRule, f.SerialRule.InitialStart),
                        _ => $"[{f.DisplayName}]"
                    };
                }
                catch (Exception)
                {
                    values[f.Id] = $"[{f.DisplayName}]";
                }
            }
            return values;
        }

        private Dictionary<string, string> ResolvePreviewElementValues(out ProjectedTemplateContext? projectedCtx, out Dictionary<string, string> effectiveSample)
        {
            var sample = BuildSampleFieldValues();
            if (!GlobalDataSourceResolver.HasGlobalReferences(_template))
            {
                projectedCtx = null;
                effectiveSample = sample;
                return SegmentValueResolver.ResolveElementValues(_template, sample, strict: false);
            }

            projectedCtx = GlobalDataSourceResolver.Project(_template, _runtimeState, _globalDataSources);
            effectiveSample = new Dictionary<string, string>(sample, StringComparer.Ordinal);
            foreach (var gf in projectedCtx.EffectiveTemplate.Fields)
            {
                if (!GlobalDataSourceResolver.IsProjectedGlobalFieldId(gf.Id)) continue;
                var globalId = projectedCtx.ProjectedToGlobalId.TryGetValue(gf.Id, out var gid) ? gid : gf.Id;
                effectiveSample[gf.Id] = ResolveSampleValueForField(gf, _globalDataSources?.RuntimeState, globalId);
            }

            return SegmentValueResolver.ResolveElementValues(projectedCtx.EffectiveTemplate, effectiveSample, strict: false);
        }

        private string ResolveSampleValueForField(TemplateField field, TemplateRuntimeState? runtime, string stateKey)
        {
            if (field.SourceType == FieldSourceType.ManualInput)
            {
                if (field.DefaultValue != null) return field.DefaultValue;
                if (runtime?.LastManualValues != null && runtime.LastManualValues.TryGetValue(stateKey, out var lastVal) && lastVal != null) return lastVal;
                return string.Empty;
            }
            if (field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime)
            {
                return DateTime.Now.ToString(FieldConfigurationService.GetEffectiveDateTimeFormat(field.SourceType, field.DateTimeFormat), CultureInfo.InvariantCulture);
            }
            if (field.SourceType == FieldSourceType.SerialNumber && field.SerialRule != null)
            {
                SerialProgress? progress = null;
                runtime?.SerialProgressMap?.TryGetValue(stateKey, out progress);
                var start = BatchDataExpander.ResolveDefaultSerialStart(field.SerialRule, progress, DateTime.Now, 1).StartNumber;
                return BatchDataExpander.FormatSerial(field.SerialRule, start);
            }
            return string.Empty;
        }

        private string ResolveElementPreview()
        {
            var el = Element;
            if (el == null) return string.Empty;
            var resolved = ResolvePreviewElementValues(out _, out _);
            return resolved.TryGetValue(el.Id, out var v) ? v : string.Empty;
        }

        private void RefreshSegmentPreview()
        {
            var seg = SelectedSegment;
            if (seg == null) return;
            var elementValues = ResolvePreviewElementValues(out var projectedCtx, out var sample);
            if (seg.Kind == SegmentSourceKind.GlobalDataSource)
            {
                var gField = _globalDataSources?.DataSources?.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                if (gField == null)
                {
                    var missingName = !string.IsNullOrWhiteSpace(seg.GlobalDataSourceNameSnapshot) ? seg.GlobalDataSourceNameSnapshot : seg.Value;
                    SegPreviewText.Text = $"⚠ 全局数据源「{missingName}」缺失（打印时将阻止，请在数据源面板导入/补建或转为当前标签）";
                    SegFullPreviewText.Text = "完整内容：" + FormatVisibleControlChars(Element != null && elementValues.TryGetValue(Element.Id, out var fullMissing) ? fullMissing : string.Empty);
                    return;
                }

                var projectedId = GlobalDataSourceResolver.ToProjectedFieldId(gField.Id);
                var gRaw = sample.TryGetValue(projectedId, out var gVal) ? gVal : string.Empty;
                try
                {
                    SegPreviewText.Text = "本段输出（全局）：" + FormatVisibleControlChars(SegmentValueResolver.ApplySegmentPipeline(gRaw, seg, strict: true, elementId: Element?.Id, linkedField: gField, fieldValues: sample));
                }
                catch (LabelCraftException ex)
                {
                    SegPreviewText.Text = "⚠ 示例值不符合数据类型（打印时将阻止）：" + ex.Message;
                }
                SegFullPreviewText.Text = "完整内容：" + FormatVisibleControlChars(Element != null && elementValues.TryGetValue(Element.Id, out var fullGlobal) ? fullGlobal : string.Empty);
                return;
            }

            string raw = seg.Kind switch
            {
                SegmentSourceKind.FieldReference => sample.TryGetValue(seg.Value ?? string.Empty, out var fv) ? fv : string.Empty,
                SegmentSourceKind.ObjectValue => elementValues.TryGetValue(seg.Value ?? string.Empty, out var ov) ? ov : string.Empty,
                _ => seg.Value ?? string.Empty
            };

            try
            {
                var linkedField = seg.Kind == SegmentSourceKind.FieldReference
                    ? _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal))
                    : null;
                SegPreviewText.Text = "本段输出：" + FormatVisibleControlChars(SegmentValueResolver.ApplySegmentPipeline(raw, seg, strict: true, elementId: Element?.Id, linkedField: linkedField, fieldValues: sample));
            }
            catch (LabelCraftException ex)
            {
                SegPreviewText.Text = "⚠ 示例值不符合数据类型（打印时将阻止）：" + ex.Message;
            }

            SegFullPreviewText.Text = "完整内容：" + FormatVisibleControlChars(Element != null && elementValues.TryGetValue(Element.Id, out var full) ? full : string.Empty);
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private string GetKindKey(DataSegment seg)
        {
            switch (seg.Kind)
            {
                case SegmentSourceKind.ObjectValue:
                    return KindObject;
                case SegmentSourceKind.GlobalDataSource:
                {
                    var gField = _globalDataSources?.DataSources?.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                    return gField?.SourceType switch
                    {
                        FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => KindDate,
                        FieldSourceType.SerialNumber => KindSerial,
                        _ => KindManual
                    };
                }
                case SegmentSourceKind.FieldReference:
                {
                    var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                    return field?.SourceType switch
                    {
                        FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => KindDate,
                        FieldSourceType.SerialNumber => KindSerial,
                        _ => KindManual
                    };
                }
                default:
                    return KindFixed;
            }
        }

        private static FieldSourceType KindToSourceType(string kind) => kind switch
        {
            KindDate => FieldSourceType.CurrentDate,
            KindTime => FieldSourceType.CurrentTime,
            KindSerial => FieldSourceType.SerialNumber,
            _ => FieldSourceType.ManualInput
        };

        private static string FieldKindLabel(FieldSourceType type) => type switch
        {
            FieldSourceType.ManualInput => "数据源",
            FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => "日期/时间",
            FieldSourceType.SerialNumber => "流水号",
            _ => "数据源"
        };

        private TemplateField CreateFieldForKind(string kind)
        {
            var type = KindToSourceType(kind);
            var baseName = FieldKindLabel(type);
            var n = 1;
            string name;
            do
            {
                name = n == 1 ? baseName : $"{baseName}{n}";
                n++;
            }
            while (_template.Fields.Any(f => string.Equals(f.DisplayName, name, StringComparison.Ordinal)));

            var shortId = Guid.NewGuid().ToString("N").Substring(0, 8);
            return type switch
            {
                FieldSourceType.CurrentDate => new TemplateField { Id = "f_date_" + shortId, DisplayName = name, SourceType = type, DateTimeFormat = BatchDataExpander.DefaultDateFormat },
                FieldSourceType.CurrentTime => new TemplateField { Id = "f_time_" + shortId, DisplayName = name, SourceType = type, DateTimeFormat = BatchDataExpander.DefaultTimeFormat },
                FieldSourceType.SerialNumber => new TemplateField
                {
                    Id = "f_sn_" + shortId,
                    DisplayName = name,
                    SourceType = type,
                    SerialRule = new SerialRule { Prefix = string.Empty, Suffix = string.Empty, DigitLength = 4, InitialStart = 1 }
                },
                _ => new TemplateField { Id = "f_manual_" + shortId, DisplayName = name, SdkFieldName = name, SourceType = FieldSourceType.ManualInput, DefaultValue = string.Empty }
            };
        }

        private static readonly (char Char, string Token, string? AltToken)[] AsciiControlCharMap =
        {
            ('\u0000', "NUL", null),
            ('\u0001', "SOH", null),
            ('\u0002', "STX", null),
            ('\u0003', "ETX", null),
            ('\u0004', "EOT", null),
            ('\u0005', "ENQ", null),
            ('\u0006', "ACK", null),
            ('\u0007', "BEL", null),
            ('\u0008', "BS", null),
            ('\t',     "TAB", "HT"),
            ('\n',     "LF", null),
            ('\u000B', "VT", null),
            ('\u000C', "FF", null),
            ('\r',     "CR", null),
            ('\u000E', "SO", null),
            ('\u000F', "SI", null),
            ('\u0010', "DLE", null),
            ('\u0011', "DC1", null),
            ('\u0012', "DC2", null),
            ('\u0013', "DC3", null),
            ('\u0014', "DC4", null),
            ('\u0015', "NAK", null),
            ('\u0016', "SYN", null),
            ('\u0017', "ETB", null),
            ('\u0018', "CAN", null),
            ('\u0019', "EM", null),
            ('\u001A', "SUB", null),
            ('\u001B', "ESC", null),
            ('\u001C', "FS", null),
            ('\u001D', "GS", null),
            ('\u001E', "RS", null),
            ('\u001F', "US", null),
            ('\u007F', "DEL", null)
        };

        internal static string FormatVisibleControlChars(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var result = raw!;
            foreach (var (ch, token, _) in AsciiControlCharMap)
            {
                if (result.IndexOf(ch) >= 0)
                {
                    result = result.Replace(ch.ToString(), $"«{token}»");
                }
            }
            return result;
        }

        internal static string ParseVisibleControlChars(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var result = text!;
            foreach (var (ch, token, alt) in AsciiControlCharMap)
            {
                var replacement = ch.ToString();
                result = result.Replace($"«{token}»", replacement).Replace($"<{token}>", replacement);
                if (alt != null)
                {
                    result = result.Replace($"«{alt}»", replacement).Replace($"<{alt}>", replacement);
                }
            }
            return result;
        }

        private string DescribeSegmentShort(DataSegment seg)
        {
            var marks = (seg.Transform != null && !seg.Transform.IsEmpty ? " ⟲" : string.Empty) +
                        (seg.DataType != null && !seg.DataType.IsDefault ? " #" : string.Empty);
            var sample = BuildSampleFieldValues();
            switch (seg.Kind)
            {
                case SegmentSourceKind.ObjectValue:
                {
                    var target = _template.Elements.FirstOrDefault(e => string.Equals(e.Id, seg.Value, StringComparison.Ordinal));
                    if (target == null) return "⚠ 无效对象引用" + marks;
                    var vals = SegmentValueResolver.ResolveElementValues(_template, sample, strict: false);
                    var preview = vals.TryGetValue(target.Id, out var ov) ? FormatVisibleControlChars(ov) : string.Empty;
                    var display = string.IsNullOrEmpty(preview) ? FieldConfigurationService.DescribeElement(target, _template) : preview;
                    if (display.Length > 20) display = display.Substring(0, 20) + "…";
                    return $"→ {display}" + marks;
                }
                case SegmentSourceKind.GlobalDataSource:
                {
                    var gField = _globalDataSources?.DataSources?.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                    if (gField == null)
                    {
                        var snap = !string.IsNullOrWhiteSpace(seg.GlobalDataSourceNameSnapshot) ? seg.GlobalDataSourceNameSnapshot : seg.Value;
                        return $"⚠ [缺失全局] {snap}" + marks;
                    }
                    var gName = string.IsNullOrWhiteSpace(gField.DisplayName) ? gField.Id : gField.DisplayName;
                    if (gName.Length > 18) gName = gName.Substring(0, 18) + "…";
                    return $"🌐 {gName}" + marks;
                }
                case SegmentSourceKind.FieldReference:
                {
                    var field = _template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                    if (field == null) return "⚠ 无效字段引用" + marks;
                    var val = sample.TryGetValue(field.Id, out var fv) ? FormatVisibleControlChars(fv) : string.Empty;
                    var display = string.IsNullOrEmpty(val) ? field.DisplayName : val;
                    if (display.Length > 20) display = display.Substring(0, 20) + "…";
                    return display + marks;
                }
                default:
                {
                    var text = FormatVisibleControlChars(seg.Value ?? string.Empty);
                    if (text.Length == 0) text = "(空)";
                    if (text.Length > 20) text = text.Substring(0, 20) + "…";
                    return text + marks;
                }
            }
        }

        private string DescribeObjectOption(LabelElement target)
        {
            var preview = SegmentValueResolver.ResolveElementValues(_template, BuildSampleFieldValues(), strict: false)
                .TryGetValue(target.Id, out var v) ? v : string.Empty;
            if (preview.Length > 24) preview = preview.Substring(0, 24) + "…";
            return $"{FieldConfigurationService.DescribeElement(target, _template)}：{preview}";
        }

        private static bool SameDataType(SegmentDataType? a, SegmentDataType? b)
        {
            if (a == null || b == null) return a == null && b == null;
            return a.ValueType == b.ValueType &&
                   a.CharacterFilter == b.CharacterFilter &&
                   a.DecimalPlaces == b.DecimalPlaces &&
                   a.UseThousandsSeparator == b.UseThousandsSeparator &&
                   a.SuppressLeadingZero == b.SuppressLeadingZero &&
                   a.NegativeFormat == b.NegativeFormat &&
                   a.DateTimeSource == b.DateTimeSource &&
                   a.DateTimeFormat == b.DateTimeFormat &&
                   a.TimeZone == b.TimeZone &&
                   a.CharacterTemplate == b.CharacterTemplate &&
                   a.CustomCharacterSet == b.CustomCharacterSet &&
                   a.InputMask == b.InputMask;
        }

        private static bool SameTransform(SegmentTransform? a, SegmentTransform? b)
        {
            if (a == null || b == null) return a == null && b == null;
            var ra = a.SearchReplace ?? new List<SearchReplaceRule>();
            var rb = b.SearchReplace ?? new List<SearchReplaceRule>();
            var pa = a.PositionEdits ?? new List<PositionEditRule>();
            var pb = b.PositionEdits ?? new List<PositionEditRule>();
            var sameCond = (a.ConditionalSuppression == null && b.ConditionalSuppression == null) ||
                           (a.ConditionalSuppression != null && b.ConditionalSuppression != null &&
                            a.ConditionalSuppression.Operator == b.ConditionalSuppression.Operator &&
                            a.ConditionalSuppression.Operand == b.ConditionalSuppression.Operand);
            return a.DefaultValue == b.DefaultValue &&
                   a.Prefix == b.Prefix &&
                   a.Suffix == b.Suffix &&
                   a.SuppressionMode == b.SuppressionMode &&
                   a.DateTimeOffsetAmount == b.DateTimeOffsetAmount &&
                   a.DateTimeOffsetFieldId == b.DateTimeOffsetFieldId &&
                   a.DateTimeOffsetUnit == b.DateTimeOffsetUnit &&
                   sameCond &&
                   a.CharacterFilter == b.CharacterFilter &&
                   a.CaseMode == b.CaseMode &&
                   a.TrimLeft == b.TrimLeft &&
                   a.TrimRight == b.TrimRight &&
                   a.DiscardLeftCount == b.DiscardLeftCount &&
                   a.DiscardRightCount == b.DiscardRightCount &&
                   a.TruncateMode == b.TruncateMode &&
                   a.TruncateLength == b.TruncateLength &&
                   a.MinLength == b.MinLength &&
                   a.MaxLength == b.MaxLength &&
                   a.PaddingDirection == b.PaddingDirection &&
                   a.PaddingChar == b.PaddingChar &&
                   ra.Count == rb.Count &&
                   ra.Zip(rb, (x, y) => x.Find == y.Find && x.Replace == y.Replace && x.FirstOnly == y.FirstOnly && x.IsRegex == y.IsRegex).All(eq => eq) &&
                   pa.Count == pb.Count &&
                   pa.Zip(pb, (x, y) => x.Kind == y.Kind && x.Index == y.Index && x.Text == y.Text && x.Length == y.Length).All(eq => eq);
        }

        // ------------------------------------------------------------------
        // Test hooks
        // ------------------------------------------------------------------

        internal IReadOnlyList<DataSegment> WorkingSegmentsForTest => _workingSegments;

        internal IReadOnlyList<NavItem> NavigationItemsForTest =>
            (CategoryListBox.ItemsSource as IEnumerable<NavItem>)?.ToList() ?? new List<NavItem>();

        internal bool SelectSegmentForTest(int index)
        {
            if (index < 0 || index >= _workingSegments.Count) return false;
            SelectSegmentNav(index);
            return _selectedSegmentIndex == index;
        }

        internal IReadOnlyList<string> ReferenceableObjectIdsForTest =>
            Element == null
                ? Array.Empty<string>()
                : SegmentValueResolver.GetReferenceableElements(_template, Element.Id).Select(e => e.Id).ToList();

        internal bool SetSelectedObjectReferenceForTest(string elementId)
        {
            var seg = SelectedSegment;
            if (seg == null || seg.Kind != SegmentSourceKind.ObjectValue) return false;
            seg.Value = elementId;
            return CommitSegments();
        }

        /// <summary>Backward-compatible hook: sets the selected substring to fixed text or a field reference.</summary>
        internal bool UpdateSelectedSegmentForTest(bool isFieldReference, string value)
        {
            var seg = SelectedSegment;
            if (seg == null) return false;
            seg.IsObjectReference = false;
            seg.IsFieldReference = isFieldReference;
            seg.Value = value ?? string.Empty;
            return CommitSegments();
        }

        internal static void ClearSegmentClipboardForTest() => SegmentClipboard.Clear();

        internal IReadOnlyList<string> SourceOptionsForTest => KindOptions.Select(k => k.Label).ToList();

        internal IReadOnlyList<(string Label, bool IsEnabled)> DataTypeOptionsForTest => new[]
        {
            ((string)SegValueTypeTextItem.Content, SegValueTypeTextItem.IsEnabled),
            ((string)SegValueTypeDateItem.Content, SegValueTypeDateItem.IsEnabled),
            ((string)SegValueTypeTimeItem.Content, SegValueTypeTimeItem.IsEnabled),
            ((string)SegValueTypeNumberItem.Content, SegValueTypeNumberItem.IsEnabled)
        };

        internal bool IsFixedValueInputVisibleForTest => SegFixedPanel.Visibility == Visibility.Visible;

        internal bool IsOffsetRowVisibleForTest => RowTransformOffset.Visibility == Visibility.Visible;

        internal bool IsSerialEnabledForTest => SegSerialEnabledCheck.IsChecked == true;

        internal IReadOnlyDictionary<string, string> TransformSummariesForTest => new Dictionary<string, string>
        {
            ["Suppression"] = SummarySuppressionBox.Text ?? string.Empty,
            ["Offset"] = SummaryOffsetBox.Text ?? string.Empty,
            ["Filter"] = SummaryFilterBox.Text ?? string.Empty,
            ["Truncate"] = SummaryTruncateBox.Text ?? string.Empty,
            ["CharCount"] = SummaryCharCountBox.Text ?? string.Empty,
            ["Serial"] = SummarySerialBox.Text ?? string.Empty,
            ["Replace"] = SummaryReplaceBox.Text ?? string.Empty,
            ["PosEdit"] = SummaryPosEditBox.Text ?? string.Empty,
            ["Affix"] = SummaryAffixBox.Text ?? string.Empty
        };

        internal string SelectedSourceKeyForTest => (SegKindCombo.SelectedItem as KindOpt)?.Key ?? string.Empty;

        internal int SelectedDataTypeIndexForTest => SegValueTypeCombo.SelectedIndex;
    }
}
