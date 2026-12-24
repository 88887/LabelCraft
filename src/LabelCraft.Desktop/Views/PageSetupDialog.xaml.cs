using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;

namespace LabelCraft.Desktop.Views
{
    public partial class PageSetupDialog : Window
    {
        private sealed class CustomPresetDisplayItem
        {
            public LabelMediaPreset Preset { get; }
            public string DisplayLabel { get; }

            public CustomPresetDisplayItem(LabelMediaPreset preset)
            {
                Preset = preset;
                var gridPart = (preset.Rows > 1 || preset.Columns > 1)
                    ? $" · {Math.Max(1, preset.Rows)}×{Math.Max(1, preset.Columns)}"
                    : string.Empty;
                DisplayLabel = $"{preset.Name} ({preset.LabelWidthMm:0.##}×{preset.LabelHeightMm:0.##} mm{gridPart})";
            }
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b, byte a = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static readonly SolidColorBrush BrushAccentBlue = CreateFrozenBrush(0, 102, 204);
        private static readonly SolidColorBrush BrushAccentLightBg = CreateFrozenBrush(239, 246, 255);
        private static readonly SolidColorBrush BrushBorderSlate = CreateFrozenBrush(203, 213, 225);
        private static readonly SolidColorBrush BrushTextDark = CreateFrozenBrush(15, 23, 42);
        private static readonly SolidColorBrush BrushTextMuted = CreateFrozenBrush(100, 116, 139);
        private static readonly SolidColorBrush BrushTextDisabled = CreateFrozenBrush(148, 163, 184);
        private static readonly SolidColorBrush BrushReadOnlyBg = CreateFrozenBrush(241, 245, 249);
        private static readonly SolidColorBrush BrushErrorText = CreateFrozenBrush(185, 28, 28);
        private static readonly SolidColorBrush BrushErrorBg = CreateFrozenBrush(254, 242, 242);
        private static readonly SolidColorBrush BrushErrorBorder = CreateFrozenBrush(252, 165, 165);
        private static readonly SolidColorBrush BrushOkBg = CreateFrozenBrush(240, 253, 244);
        private static readonly SolidColorBrush BrushOkBorder = CreateFrozenBrush(134, 239, 172);
        private static readonly SolidColorBrush BrushOkText = CreateFrozenBrush(21, 128, 61);
        private static readonly SolidColorBrush BrushInfoBg = CreateFrozenBrush(239, 246, 255);
        private static readonly SolidColorBrush BrushInfoBorder = CreateFrozenBrush(147, 197, 253);
        private static readonly SolidColorBrush BrushInfoText = CreateFrozenBrush(29, 78, 216);
        private static readonly SolidColorBrush BrushWarnBg = CreateFrozenBrush(255, 251, 235);
        private static readonly SolidColorBrush BrushWarnBorder = CreateFrozenBrush(252, 211, 77);
        private static readonly SolidColorBrush BrushWarnText = CreateFrozenBrush(180, 83, 9);
        private static readonly SolidColorBrush BrushLinerFill = CreateFrozenBrush(236, 241, 247);
        private static readonly SolidColorBrush BrushRollEdge = CreateFrozenBrush(148, 163, 184);
        private static readonly SolidColorBrush BrushGhostStroke = CreateFrozenBrush(148, 163, 184, 120);
        private static readonly SolidColorBrush BrushGhostFill = CreateFrozenBrush(255, 255, 255, 90);

        private readonly Func<PrinterMediaInfo>? _queryDriverMedia;
        private readonly Action? _openPrinterPreferencesAction;
        private readonly LocalAppConfigService? _configService;
        private readonly IReadOnlyList<LabelElement>? _templateElements;
        private readonly bool _suppressModalDialogs;
        private readonly List<LabelMediaPreset> _customPresets = new();
        private PrinterMediaInfo? _cachedDriverMedia;
        private bool _hasQueriedDriverMedia;
        private bool _isInitializing;
        private bool _isUpdatingLinkedFields;

        public PageSetup ResultPage { get; private set; }
        public PrintOffset ResultOffset { get; private set; }
        internal DriverPaperCheckResult? LastDriverCheck { get; private set; }
        internal PrintableAreaRiskEvaluation? LastPrintableAreaRisk { get; private set; }
        internal bool IsPrintableAreaRiskBannerVisible => SchematicPrintableRiskBanner.Visibility == Visibility.Visible;
        internal string ValidationErrorMessage { get; private set; } = string.Empty;
        internal PageSetupFocusTarget ActiveFocusTarget { get; private set; } = PageSetupFocusTarget.None;
        internal SchematicRulerDescriptor? LastRulerDescriptor { get; private set; }
        internal int DriverQueryCountForTest { get; private set; }

        public PageSetupDialog(PageSetup page, PrintOffset offset)
            : this(page, offset, null, null, null, suppressModalDialogs: false, configService: null, templateElements: null)
        {
        }

        public PageSetupDialog(
            PageSetup page,
            PrintOffset offset,
            string? templateName,
            Func<PrinterMediaInfo>? queryDriverMedia = null,
            Action? openPrinterPreferencesAction = null,
            bool suppressModalDialogs = false,
            LocalAppConfigService? configService = null,
            IReadOnlyList<LabelElement>? templateElements = null)
        {
            _isInitializing = true;
            try
            {
                InitializeComponent();
                LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
                LocalizationService.AttachAutoTranslateTextBlock(TemplateSubtitleText);
                LocalizationService.AttachAutoTranslateTextBlock(ColGapLabelText);
                LocalizationService.AttachAutoTranslateTextBlock(TotalRowWidthText);
                LocalizationService.AttachAutoTranslateTextBlock(DriverPrinterHeaderText);
                LocalizationService.AttachAutoTranslateTextBlock(DriverPaperStatusText);
                LocalizationService.AttachAutoTranslateTextBlock(DriverPaperGuidanceText);
                LocalizationService.AttachAutoTranslateTextBlock(SchematicRowHeaderText);
                LocalizationService.AttachAutoTranslateTextBlock(SchematicOffsetSummaryText);
                LocalizationService.AttachAutoTranslateTextBlock(RulerHintText);

                _queryDriverMedia = queryDriverMedia;
                _openPrinterPreferencesAction = openPrinterPreferencesAction;
                _suppressModalDialogs = suppressModalDialogs;
                _configService = configService;
                _templateElements = templateElements;

                ResultPage = page.Clone();
                ResultOffset = new PrintOffset
                {
                    OffsetXMm = offset.OffsetXMm,
                    OffsetYMm = offset.OffsetYMm
                };

                TemplateSubtitleText.Text = string.IsNullOrWhiteSpace(templateName)
                    ? string.Empty
                    : $"— {templateName}";

                WidthBox.Text = FormatPreciseMm(page.LabelWidthMm);
                HeightBox.Text = FormatPreciseMm(page.LabelHeightMm);
                PaperWidthBox.Text = FormatPreciseMm(page.TotalPaperWidthMm);
                PaperHeightBox.Text = FormatPreciseMm(page.TotalPaperHeightMm);
                RowsBox.Text = Math.Max(1, page.Rows).ToString(CultureInfo.InvariantCulture);
                ColumnsBox.Text = Math.Max(1, page.Columns).ToString(CultureInfo.InvariantCulture);
                ColGapBox.Text = FormatPreciseMm(page.ColumnGapMm);
                RowGapBox.Text = FormatPreciseMm(page.RowGapMm);
                MarginTopBox.Text = FormatPreciseMm(page.MarginTopMm);
                MarginBottomBox.Text = FormatPreciseMm(page.MarginBottomMm);
                MarginLeftBox.Text = FormatPreciseMm(page.MarginLeftMm);
                MarginRightBox.Text = FormatPreciseMm(page.MarginRightMm);
                CornerRadiusBox.Text = FormatPreciseMm(page.CornerRadiusMm);
                SelectComboByTag(OrientationCombo, page.Orientation.ToString());
                SelectComboByTag(LabelShapeCombo, page.LabelShape.ToString());
                SelectComboByTag(PrintOrderCombo, page.PrintOrder.ToString());
                OffsetXBox.Text = FormatSignedMm(offset.OffsetXMm);
                OffsetYBox.Text = FormatSignedMm(offset.OffsetYMm);

                ManualTemplateSizeCheck.IsChecked = true;
                SymmetricMarginsCheck.IsChecked = PageSetupService.AreMarginsSymmetric(page);
                ApplyEditableFieldStates();
                LoadCustomPresets();
            }
            finally
            {
                _isInitializing = false;
            }

            RefreshLivePreviewAndDriverCheck(refreshDriverMedia: true);
        }

        private bool IsManualTemplateSize => ManualTemplateSizeCheck?.IsChecked != false;
        private bool IsSymmetricMargins => SymmetricMarginsCheck?.IsChecked == true;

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

        private PageOrientation SelectedOrientation =>
            Enum.TryParse<PageOrientation>((OrientationCombo?.SelectedItem as ComboBoxItem)?.Tag as string, out var o)
                ? o
                : PageOrientation.Portrait;

        private LabelPageShape SelectedLabelShape =>
            Enum.TryParse<LabelPageShape>((LabelShapeCombo?.SelectedItem as ComboBoxItem)?.Tag as string, out var s)
                ? s
                : LabelPageShape.Rectangle;

        private PagePrintOrder SelectedPrintOrder =>
            Enum.TryParse<PagePrintOrder>((PrintOrderCombo?.SelectedItem as ComboBoxItem)?.Tag as string, out var p)
                ? p
                : PagePrintOrder.TopLeftHorizontal;

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            if (combo == null) return;
            foreach (var item in combo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }
            if (combo.Items.Count > 0)
            {
                combo.SelectedIndex = 0;
            }
        }

        private void ApplyEditableFieldStates()
        {
            var manual = IsManualTemplateSize;
            SetReadOnlyState(WidthBox, !manual);
            SetReadOnlyState(HeightBox, !manual);
            SetReadOnlyState(PaperWidthBox, manual);
            SetReadOnlyState(PaperHeightBox, manual);

            var symmetric = IsSymmetricMargins;
            SetReadOnlyState(MarginBottomBox, symmetric);
            SetReadOnlyState(MarginRightBox, symmetric);

            var isRounded = SelectedLabelShape == LabelPageShape.RoundedRectangle;
            CornerRadiusBox.IsEnabled = isRounded;
            CornerRadiusBox.Background = isRounded ? Brushes.White : BrushReadOnlyBg;
            CornerRadiusBox.Foreground = isRounded ? BrushTextDark : BrushTextDisabled;

            ApplyColumnGapEnabledState();
        }

        private void ApplyColumnGapEnabledState()
        {
            var isMultiColumn = int.TryParse(ColumnsBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cols) && cols > 1;
            ColGapBox.IsEnabled = isMultiColumn;
            ColGapBox.Background = isMultiColumn ? Brushes.White : BrushReadOnlyBg;
            ColGapBox.Foreground = isMultiColumn ? BrushTextDark : BrushTextDisabled;
            ColGapLabelText.Text = isMultiColumn ? "列间距 (mm)" : "列间距 (单列禁用)";
        }

        private static void SetReadOnlyState(TextBox box, bool isReadOnly)
        {
            if (box == null) return;
            box.IsReadOnly = isReadOnly;
            box.Background = isReadOnly ? BrushReadOnlyBg : Brushes.White;
            box.Foreground = isReadOnly ? BrushTextMuted : BrushTextDark;
        }

        private void OnManualTemplateSizeChanged(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            ApplyEditableFieldStates();
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnLayoutComboSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _isUpdatingLinkedFields) return;
            ApplyEditableFieldStates();
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnRowsStepClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string deltaStr ||
                !int.TryParse(deltaStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delta))
            {
                return;
            }

            var current = int.TryParse(RowsBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 1;
            var next = Math.Max(1, current + delta);
            RowsBox.Text = next.ToString(CultureInfo.InvariantCulture);
        }

        private void OnSymmetricMarginsChanged(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            if (IsSymmetricMargins)
            {
                _isUpdatingLinkedFields = true;
                try
                {
                    MarginBottomBox.Text = string.IsNullOrWhiteSpace(MarginTopBox.Text) ? "0" : MarginTopBox.Text;
                    MarginRightBox.Text = string.IsNullOrWhiteSpace(MarginLeftBox.Text) ? "0" : MarginLeftBox.Text;
                }
                finally
                {
                    _isUpdatingLinkedFields = false;
                }
            }

            ApplyEditableFieldStates();
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnDimensionInputGotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string tag &&
                Enum.TryParse<PageSetupFocusTarget>(tag, out var target))
            {
                ActiveFocusTarget = target;
                RefreshLivePreviewAndDriverCheck();
            }
        }

        private void OnZeroDefaultNumericLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_isInitializing || _isUpdatingLinkedFields) return;
            if (sender is TextBox box && !box.IsReadOnly && string.IsNullOrWhiteSpace(box.Text))
            {
                box.Text = "0";
            }
        }

        internal void SetFocusTargetForTest(PageSetupFocusTarget target)
        {
            ActiveFocusTarget = target;
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnPresetClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                var parts = tag.Split(',');
                if (parts.Length == 2)
                {
                    _isUpdatingLinkedFields = true;
                    try
                    {
                        ManualTemplateSizeCheck.IsChecked = true;
                        WidthBox.Text = parts[0];
                        HeightBox.Text = parts[1];
                        ApplyEditableFieldStates();
                    }
                    finally
                    {
                        _isUpdatingLinkedFields = false;
                    }

                    ClearPresetStatus();
                    RefreshLivePreviewAndDriverCheck();
                }
            }
        }

        private void LoadCustomPresets()
        {
            _customPresets.Clear();
            if (_configService != null)
            {
                try
                {
                    _customPresets.AddRange(_configService.GetCustomMediaPresets());
                }
                catch
                {
                    // Do not block PageSetupDialog if local config cannot be read.
                }
            }

            RefreshCustomPresetCombo();
        }

        private void RefreshCustomPresetCombo()
        {
            var items = new List<CustomPresetDisplayItem>();
            foreach (var p in _customPresets)
            {
                items.Add(new CustomPresetDisplayItem(p));
            }

            CustomPresetCombo.ItemsSource = items;
            if (items.Count > 0)
            {
                CustomPresetCombo.SelectedIndex = 0;
                CustomPresetsRow.Visibility = Visibility.Visible;
            }
            else
            {
                CustomPresetCombo.SelectedIndex = -1;
                CustomPresetsRow.Visibility = Visibility.Collapsed;
            }
        }

        private void OnToggleSavePresetClick(object sender, RoutedEventArgs e)
        {
            var opening = SavePresetPanel.Visibility != Visibility.Visible;
            SavePresetPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            if (opening)
            {
                CustomPresetNameBox.Text = string.Empty;
                CustomPresetNameBox.Focus();
            }
            ClearPresetStatus();
        }

        private void OnCancelSavePresetClick(object sender, RoutedEventArgs e)
        {
            SavePresetPanel.Visibility = Visibility.Collapsed;
            ClearPresetStatus();
        }

        private void OnConfirmSavePresetClick(object sender, RoutedEventArgs e)
        {
            TrySaveCustomPreset(CustomPresetNameBox.Text);
        }

        internal bool TrySaveCustomPresetForTest(string? name) => TrySaveCustomPreset(name);

        private bool TrySaveCustomPreset(string? presetName)
        {
            var validation = ValidateCurrentInputs();
            if (!validation.IsValid || validation.Page == null)
            {
                var msg = validation.ErrorMessage ?? "当前页面参数无效，无法保存为预设。";
                ShowPresetStatus(msg, isError: true);
                return false;
            }

            var preset = new LabelMediaPreset
            {
                Name = (presetName ?? string.Empty).Trim(),
                LabelWidthMm = validation.Page.LabelWidthMm,
                LabelHeightMm = validation.Page.LabelHeightMm,
                Rows = validation.Page.Rows,
                Columns = validation.Page.Columns,
                ColumnGapMm = validation.Page.ColumnGapMm,
                RowGapMm = validation.Page.RowGapMm,
                MarginLeftMm = validation.Page.MarginLeftMm,
                MarginRightMm = validation.Page.MarginRightMm,
                MarginTopMm = validation.Page.MarginTopMm,
                MarginBottomMm = validation.Page.MarginBottomMm,
                Orientation = validation.Page.Orientation,
                LabelShape = validation.Page.LabelShape,
                CornerRadiusMm = validation.Page.CornerRadiusMm,
                PrintOrder = validation.Page.PrintOrder
            };

            try
            {
                if (_configService != null)
                {
                    _configService.SaveCustomMediaPreset(preset);
                    LoadCustomPresets();
                }
                else
                {
                    if (!LabelMediaPreset.TryValidate(preset, out var err))
                    {
                        ShowPresetStatus(err ?? "耗材预设参数无效。", isError: true);
                        return false;
                    }
                    if (LocalAppConfigService.IsBuiltInMediaPresetName(preset.Name))
                    {
                        ShowPresetStatus($"预设名称「{preset.Name}」与内置耗材预设重名，请更换其他名称。", isError: true);
                        return false;
                    }
                    if (_customPresets.Exists(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        ShowPresetStatus($"已存在同名自定义预设「{preset.Name}」，请更换名称或先删除旧预设。", isError: true);
                        return false;
                    }
                    _customPresets.Add(LabelMediaPreset.TrySanitize(preset)!);
                    RefreshCustomPresetCombo();
                }

                SavePresetPanel.Visibility = Visibility.Collapsed;
                CustomPresetNameBox.Text = string.Empty;
                ShowPresetStatus($"已保存本机预设「{preset.Name}」（不写入模板文件）。", isError: false);
                return true;
            }
            catch (LabelCraftException ex)
            {
                ShowPresetStatus(ex.Message, isError: true);
                return false;
            }
            catch
            {
                ShowPresetStatus("保存自定义耗材预设失败，请检查本机配置目录权限。", isError: true);
                return false;
            }
        }

        private void OnApplyCustomPresetClick(object sender, RoutedEventArgs e)
        {
            if (CustomPresetCombo.SelectedItem is CustomPresetDisplayItem item)
            {
                ApplyMediaPreset(item.Preset);
            }
        }

        internal void ApplyMediaPreset(LabelMediaPreset preset)
        {
            if (preset == null) return;

            _isUpdatingLinkedFields = true;
            try
            {
                ManualTemplateSizeCheck.IsChecked = true;
                WidthBox.Text = FormatPreciseMm(preset.LabelWidthMm);
                HeightBox.Text = FormatPreciseMm(preset.LabelHeightMm);
                RowsBox.Text = Math.Max(1, preset.Rows).ToString(CultureInfo.InvariantCulture);
                ColumnsBox.Text = Math.Max(1, preset.Columns).ToString(CultureInfo.InvariantCulture);
                ColGapBox.Text = FormatPreciseMm(preset.ColumnGapMm);
                RowGapBox.Text = FormatPreciseMm(preset.RowGapMm);
                MarginTopBox.Text = FormatPreciseMm(preset.MarginTopMm);
                MarginBottomBox.Text = FormatPreciseMm(preset.MarginBottomMm);
                MarginLeftBox.Text = FormatPreciseMm(preset.MarginLeftMm);
                MarginRightBox.Text = FormatPreciseMm(preset.MarginRightMm);
                CornerRadiusBox.Text = FormatPreciseMm(preset.CornerRadiusMm);
                SelectComboByTag(OrientationCombo, preset.Orientation.ToString());
                SelectComboByTag(LabelShapeCombo, preset.LabelShape.ToString());
                SelectComboByTag(PrintOrderCombo, preset.PrintOrder.ToString());

                var tempPage = new PageSetup
                {
                    MarginTopMm = preset.MarginTopMm,
                    MarginBottomMm = preset.MarginBottomMm,
                    MarginLeftMm = preset.MarginLeftMm,
                    MarginRightMm = preset.MarginRightMm
                };
                SymmetricMarginsCheck.IsChecked = PageSetupService.AreMarginsSymmetric(tempPage);
                ApplyEditableFieldStates();
            }
            finally
            {
                _isUpdatingLinkedFields = false;
            }

            ShowPresetStatus($"已应用预设「{preset.Name}」。", isError: false);
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnDeleteCustomPresetClick(object sender, RoutedEventArgs e)
        {
            if (CustomPresetCombo.SelectedItem is CustomPresetDisplayItem item)
            {
                TryDeleteCustomPreset(item.Preset.Name);
            }
        }

        internal bool TryDeleteCustomPresetForTest(string? name) => TryDeleteCustomPreset(name);

        private bool TryDeleteCustomPreset(string? name)
        {
            try
            {
                bool deleted;
                if (_configService != null)
                {
                    deleted = _configService.DeleteCustomMediaPreset(name);
                    LoadCustomPresets();
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        ShowPresetStatus("请选择要删除的自定义耗材预设。", isError: true);
                        return false;
                    }
                    if (LocalAppConfigService.IsBuiltInMediaPresetName(name))
                    {
                        ShowPresetStatus($"内置耗材预设「{name.Trim()}」不可删除。", isError: true);
                        return false;
                    }
                    deleted = _customPresets.RemoveAll(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
                    RefreshCustomPresetCombo();
                }

                if (deleted)
                {
                    ShowPresetStatus($"已删除本机预设「{name!.Trim()}」。", isError: false);
                }
                else
                {
                    ShowPresetStatus("未找到要删除的自定义耗材预设。", isError: true);
                }

                return deleted;
            }
            catch (LabelCraftException ex)
            {
                ShowPresetStatus(ex.Message, isError: true);
                return false;
            }
            catch
            {
                ShowPresetStatus("删除自定义耗材预设失败，请检查本机配置目录权限。", isError: true);
                return false;
            }
        }

        private void ShowPresetStatus(string message, bool isError)
        {
            PresetStatusText.Text = message;
            PresetStatusText.Foreground = isError
                ? new SolidColorBrush(Color.FromRgb(185, 28, 28))
                : new SolidColorBrush(Color.FromRgb(0, 102, 204));
            PresetStatusText.Visibility = Visibility.Visible;
        }

        private void ClearPresetStatus()
        {
            PresetStatusText.Text = string.Empty;
            PresetStatusText.Visibility = Visibility.Collapsed;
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
            if (_isInitializing || _isUpdatingLinkedFields) return;

            if (IsSymmetricMargins)
            {
                if (ReferenceEquals(sender, MarginTopBox))
                {
                    _isUpdatingLinkedFields = true;
                    try { MarginBottomBox.Text = string.IsNullOrWhiteSpace(MarginTopBox.Text) ? "0" : MarginTopBox.Text; }
                    finally { _isUpdatingLinkedFields = false; }
                }
                else if (ReferenceEquals(sender, MarginLeftBox))
                {
                    _isUpdatingLinkedFields = true;
                    try { MarginRightBox.Text = string.IsNullOrWhiteSpace(MarginLeftBox.Text) ? "0" : MarginLeftBox.Text; }
                    finally { _isUpdatingLinkedFields = false; }
                }
            }

            if (ReferenceEquals(sender, ColumnsBox))
            {
                ApplyColumnGapEnabledState();
            }

            RefreshLivePreviewAndDriverCheck();
        }

        private void OnSchematicSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isInitializing) return;
            RefreshLivePreviewAndDriverCheck();
        }

        private void OnRefreshDriverClick(object sender, RoutedEventArgs e)
        {
            RefreshLivePreviewAndDriverCheck(refreshDriverMedia: true);
        }

        private void OnOpenDriverPrefsClick(object sender, RoutedEventArgs e)
        {
            InvokeOpenDriverPreferences();
        }

        internal void InvokeOpenDriverPreferencesForTest() => InvokeOpenDriverPreferences();

        private void InvokeOpenDriverPreferences()
        {
            _openPrinterPreferencesAction?.Invoke();
            RefreshLivePreviewAndDriverCheck(refreshDriverMedia: true);
        }

        private PageSetupValidationResult ValidateCurrentInputs()
        {
            return PageSetupService.ValidateAndParseWithMode(
                manualTemplateSize: IsManualTemplateSize,
                labelWidthText: WidthBox.Text,
                labelHeightText: HeightBox.Text,
                paperWidthText: PaperWidthBox.Text,
                paperHeightText: PaperHeightBox.Text,
                rowsText: RowsBox.Text,
                columnsText: ColumnsBox.Text,
                columnGapText: ColGapBox.Text,
                rowGapText: RowGapBox.Text,
                offsetXText: OffsetXBox.Text,
                offsetYText: OffsetYBox.Text,
                marginLeftText: MarginLeftBox.Text,
                marginRightText: MarginRightBox.Text,
                marginTopText: MarginTopBox.Text,
                marginBottomText: MarginBottomBox.Text,
                orientation: SelectedOrientation,
                labelShape: SelectedLabelShape,
                cornerRadiusText: CornerRadiusBox.Text,
                printOrder: SelectedPrintOrder);
        }

        private void RefreshLivePreviewAndDriverCheck(bool refreshDriverMedia = false)
        {
            ApplyColumnGapEnabledState();
            var validation = ValidateCurrentInputs();

            if (!validation.IsValid || validation.Page == null || validation.Offset == null)
            {
                var err = validation.ErrorMessage ?? "参数无效：请检查单张宽高（>0）、列数（≥1）、边距/间距（≥0）与偏移数值";
                ShowInlineError(err);
                TotalRowWidthText.Text = $"⚠ {err}";
                SchematicRowHeaderText.Text = "参数无效";
                SchematicOffsetSummaryText.Text = string.Empty;
                PaperSizeSummaryText.Text = "--";
                TemplateSizeSummaryText.Text = "--";
                LastRulerDescriptor = null;
                SchematicCanvas.Children.Clear();
                UpdatePresetHighlight(null);
                ClearDriverPaperCheckForInvalidInput(validation.ErrorMessage);
                return;
            }

            ClearInlineError();
            var page = validation.Page;
            var offset = validation.Offset;

            // Sync derived dimension boxes without triggering recursive change events.
            _isUpdatingLinkedFields = true;
            try
            {
                if (IsManualTemplateSize)
                {
                    var paperW = FormatPreciseMm(page.TotalPaperWidthMm);
                    var paperH = FormatPreciseMm(page.TotalPaperHeightMm);
                    if (!string.Equals(PaperWidthBox.Text, paperW, StringComparison.Ordinal))
                    {
                        PaperWidthBox.Text = paperW;
                    }
                    if (!string.Equals(PaperHeightBox.Text, paperH, StringComparison.Ordinal))
                    {
                        PaperHeightBox.Text = paperH;
                    }
                }
                else
                {
                    var labelW = FormatPreciseMm(page.LabelWidthMm);
                    var labelH = FormatPreciseMm(page.LabelHeightMm);
                    if (!string.Equals(WidthBox.Text, labelW, StringComparison.Ordinal))
                    {
                        WidthBox.Text = labelW;
                    }
                    if (!string.Equals(HeightBox.Text, labelH, StringComparison.Ordinal))
                    {
                        HeightBox.Text = labelH;
                    }
                }
            }
            finally
            {
                _isUpdatingLinkedFields = false;
            }

            var orientLabel = page.Orientation == PageOrientation.Landscape ? "横向 90°" : "纵向 0°";
            var shapeLabel = page.LabelShape switch
            {
                LabelPageShape.RoundedRectangle => $"圆角矩形 R{page.CornerRadiusMm:0.##}",
                LabelPageShape.Ellipse => "椭圆",
                _ => "矩形"
            };
            var gridSummary = page.Rows > 1 ? $"{page.Rows}行×{page.Columns}列" : $"{page.Columns}列";

            TotalRowWidthText.Text = page.HasNonZeroMargins || page.Rows > 1 || page.Orientation == PageOrientation.Landscape
                ? $"纸张总尺寸 = {page.TotalPaperWidthMm:0.##} × {page.TotalPaperHeightMm:0.##} mm（输出 {page.EffectivePaperWidthMm:0.##}×{page.EffectivePaperHeightMm:0.##} mm · {orientLabel} · {gridSummary}）"
                : $"整排纸张尺寸 = {page.TotalRowWidthMm:0.##} mm × {page.LabelHeightMm:0.##} mm（{page.Columns} 列 · 列间距 {page.ColumnGapMm:0.##} mm）";

            PaperSizeSummaryText.Text = page.Orientation == PageOrientation.Landscape
                ? $"{page.EffectivePaperWidthMm:0.##} × {page.EffectivePaperHeightMm:0.##} mm（{orientLabel}）"
                : $"{page.TotalPaperWidthMm:0.##} × {page.TotalPaperHeightMm:0.##} mm";
            TemplateSizeSummaryText.Text = page.Rows > 1 || page.LabelShape != LabelPageShape.Rectangle
                ? $"{page.LabelWidthMm:0.##} × {page.LabelHeightMm:0.##} mm · {gridSummary} · {shapeLabel}"
                : $"{page.LabelWidthMm:0.##} × {page.LabelHeightMm:0.##} mm";

            UpdatePresetHighlight(page);
            UpdateDriverPaperCheck(page, refreshDriverMedia);
            UpdatePrintableAreaRisk(page, offset);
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
            btn.BorderBrush = active ? BrushAccentBlue : BrushBorderSlate;
            btn.Background = active ? BrushAccentLightBg : Brushes.White;
            btn.Foreground = active ? BrushAccentBlue : BrushTextDark;
        }

        private void ClearDriverPaperCheckForInvalidInput(string? reason)
        {
            LastDriverCheck = null;
            LastPrintableAreaRisk = null;
            SchematicPrintableRiskText.Text = string.Empty;
            SchematicPrintableRiskBanner.Visibility = Visibility.Collapsed;
            DriverPrinterHeaderText.Text = "等待有效页面参数";
            DriverPaperStatusText.Text = string.IsNullOrWhiteSpace(reason)
                ? "页面参数无效，修正后将重新核对驱动纸张尺寸"
                : $"页面参数无效（{reason}），修正后将重新核对驱动纸张尺寸";
            DriverPaperGuidanceText.Text = "请先修正无效的单张尺寸、纸张尺寸、列数、间距或偏移数值。";
            DriverPaperStatusBorder.Background = BrushWarnBg;
            DriverPaperStatusBorder.BorderBrush = BrushWarnBorder;
            DriverPaperStatusText.Foreground = BrushWarnText;
        }

        private void UpdateDriverPaperCheck(PageSetup page, bool refreshDriverMedia)
        {
            if (refreshDriverMedia || !_hasQueriedDriverMedia)
            {
                if (_queryDriverMedia != null)
                {
                    try
                    {
                        _cachedDriverMedia = _queryDriverMedia();
                    }
                    catch
                    {
                        _cachedDriverMedia = new PrinterMediaInfo
                        {
                            PrinterName = string.Empty,
                            IsAvailable = false,
                            PaperSizeAvailable = false
                        };
                    }
                    DriverQueryCountForTest++;
                }
                else
                {
                    _cachedDriverMedia = null;
                }
                _hasQueriedDriverMedia = true;
            }

            var check = PageSetupService.EvaluateDriverPaperMatch(page, _cachedDriverMedia);
            LastDriverCheck = check;

            DriverPrinterHeaderText.Text = check.PrinterHeaderText;
            DriverPaperStatusText.Text = check.StatusText;
            DriverPaperGuidanceText.Text = check.GuidanceText;

            switch (PageSetupService.GetVisualLevel(check.State))
            {
                case DriverPaperVisualLevel.Ok:
                    DriverPaperStatusBorder.Background = BrushOkBg;
                    DriverPaperStatusBorder.BorderBrush = BrushOkBorder;
                    DriverPaperStatusText.Foreground = BrushOkText;
                    break;
                case DriverPaperVisualLevel.Info:
                    DriverPaperStatusBorder.Background = BrushInfoBg;
                    DriverPaperStatusBorder.BorderBrush = BrushInfoBorder;
                    DriverPaperStatusText.Foreground = BrushInfoText;
                    break;
                case DriverPaperVisualLevel.Error:
                    DriverPaperStatusBorder.Background = BrushErrorBg;
                    DriverPaperStatusBorder.BorderBrush = BrushErrorBorder;
                    DriverPaperStatusText.Foreground = BrushErrorText;
                    break;
                case DriverPaperVisualLevel.Warning:
                default:
                    DriverPaperStatusBorder.Background = BrushWarnBg;
                    DriverPaperStatusBorder.BorderBrush = BrushWarnBorder;
                    DriverPaperStatusText.Foreground = BrushWarnText;
                    break;
            }
        }

        private void UpdatePrintableAreaRisk(PageSetup page, PrintOffset offset)
        {
            var risk = PageLayoutGeometry.EvaluatePrintableAreaRisk(
                page,
                offset,
                _templateElements,
                _cachedDriverMedia);
            LastPrintableAreaRisk = risk;

            if (risk.HasContentRisk)
            {
                SchematicPrintableRiskText.Text = risk.WarningText;
                SchematicPrintableRiskBanner.Visibility = Visibility.Visible;
            }
            else
            {
                SchematicPrintableRiskText.Text = string.Empty;
                SchematicPrintableRiskBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void RenderSchematic(PageSetup page, PrintOffset offset)
        {
            const int maxVisibleRows = 4;
            const int maxVisibleCols = 6;
            var visibleRows = Math.Min(Math.Max(1, page.Rows), maxVisibleRows);
            var visibleCols = Math.Min(Math.Max(1, page.Columns), maxVisibleCols);

            var capNote = string.Empty;
            if (page.Rows > maxVisibleRows && page.Columns > maxVisibleCols)
            {
                capNote = $"（仅示意前 {maxVisibleRows} 行 × {maxVisibleCols} 列，共 {page.Rows}×{page.Columns}）";
            }
            else if (page.Rows > maxVisibleRows)
            {
                capNote = $"（仅示意前 {maxVisibleRows} 行，共 {page.Rows} 行）";
            }
            else if (page.Columns > maxVisibleCols)
            {
                capNote = $"（仅示意前 {maxVisibleCols} 列，共 {page.Columns} 列）";
            }

            SchematicRowHeaderText.Text = page.HasNonZeroMargins || page.Rows > 1
                ? $"纸张 {page.TotalPaperWidthMm:0.##}×{page.TotalPaperHeightMm:0.##} mm · 模板 {page.LabelWidthMm:0.##}×{page.LabelHeightMm:0.##} mm{capNote}"
                : $"整排宽 {page.TotalRowWidthMm:0.##} mm × 高 {page.LabelHeightMm:0.##} mm{capNote}";
            SchematicOffsetSummaryText.Text = PageSetupService.FormatOffsetDirectionSummary(offset).Replace("\n", " · ");

            var ruler = PageSetupService.BuildRulerDescriptor(ActiveFocusTarget, page, offset);
            LastRulerDescriptor = ruler;
            RulerHintText.Text = ActiveFocusTarget == PageSetupFocusTarget.None
                ? "↑ 出纸方向 · 聚焦任意尺寸、边距或间距框查看标尺"
                : $"↑ 出纸方向 · {ruler.LabelText}（{ruler.HintText}）";

            SchematicCanvas.Children.Clear();
            var canvasW = SchematicCanvas.ActualWidth > 60 ? SchematicCanvas.ActualWidth : 310;
            var canvasH = SchematicCanvas.ActualHeight > 60 ? SchematicCanvas.ActualHeight : 330;

            var padX = 36.0;
            var padY = 50.0;
            var availW = Math.Max(60, canvasW - padX * 2);
            var availH = Math.Max(60, canvasH - padY * 2);

            // Compute schematic dimensions for visible grid (preserving true paper aspect when not truncated)
            var visRowW = visibleCols <= 1 ? page.LabelWidthMm : (page.LabelWidthMm * visibleCols) + (page.ColumnGapMm * (visibleCols - 1));
            var visColH = visibleRows <= 1 ? page.LabelHeightMm : (page.LabelHeightMm * visibleRows) + (page.RowGapMm * (visibleRows - 1));
            var visPaperW = visRowW + page.MarginLeftMm + page.MarginRightMm;
            var visPaperH = visColH + page.MarginTopMm + page.MarginBottomMm;

            var scale = Math.Min(availW / visPaperW, availH / visPaperH);
            var paperDrawW = Math.Max(28, visPaperW * scale);
            var paperDrawH = Math.Max(24, visPaperH * scale);
            var paperOriginX = (canvasW - paperDrawW) / 2.0;
            var paperOriginY = (canvasH - paperDrawH) / 2.0;

            // Continuous thermal roll top/bottom fading extensions (BarTender roll look)
            var rollTailH = Math.Min(32.0, Math.Max(14.0, paperOriginY - 12.0));
            var topTailBrush = new LinearGradientBrush(
                Color.FromArgb(0, 232, 238, 245),
                Color.FromArgb(225, 232, 238, 245),
                new Point(0, 0),
                new Point(0, 1));
            var bottomTailBrush = new LinearGradientBrush(
                Color.FromArgb(225, 232, 238, 245),
                Color.FromArgb(0, 232, 238, 245),
                new Point(0, 0),
                new Point(0, 1));

            var topTail = new Rectangle { Width = paperDrawW, Height = rollTailH, Fill = topTailBrush };
            Canvas.SetLeft(topTail, paperOriginX);
            Canvas.SetTop(topTail, paperOriginY - rollTailH);
            SchematicCanvas.Children.Add(topTail);

            var bottomTail = new Rectangle { Width = paperDrawW, Height = rollTailH, Fill = bottomTailBrush };
            Canvas.SetLeft(bottomTail, paperOriginX);
            Canvas.SetTop(bottomTail, paperOriginY + paperDrawH);
            SchematicCanvas.Children.Add(bottomTail);

            AddLine(paperOriginX, paperOriginY - rollTailH * 0.75, paperOriginX, paperOriginY + paperDrawH + rollTailH * 0.75, BrushRollEdge, 1.0);
            AddLine(paperOriginX + paperDrawW, paperOriginY - rollTailH * 0.75, paperOriginX + paperDrawW, paperOriginY + paperDrawH + rollTailH * 0.75, BrushRollEdge, 1.0);

            // Active page backing liner sheet
            var strip = new Rectangle
            {
                Width = paperDrawW,
                Height = paperDrawH,
                Fill = BrushLinerFill,
                Stroke = BrushRollEdge,
                StrokeThickness = 1
            };
            Canvas.SetLeft(strip, paperOriginX);
            Canvas.SetTop(strip, paperOriginY);
            SchematicCanvas.Children.Add(strip);

            var originX = paperOriginX + (page.MarginLeftMm * scale);
            var originY = paperOriginY + (page.MarginTopMm * scale);
            var labelW = Math.Max(6, page.LabelWidthMm * scale);
            var labelH = Math.Max(6, page.LabelHeightMm * scale);
            var gapXVisual = page.ColumnGapMm * scale;
            var gapYVisual = page.RowGapMm * scale;
            var rowGapGhostVisual = Math.Max(page.RowGapMm > 0 ? 4.0 : 0.0, Math.Min(18.0, gapYVisual));
            var nextGhostTop = originY + labelH + Math.Max(4.0, (page.MarginBottomMm + page.MarginTopMm) * scale + rowGapGhostVisual);

            // Single-row ghost outlines to show roll feed gap
            if (visibleRows == 1)
            {
                var ghostStroke = new SolidColorBrush(Color.FromArgb(120, 148, 163, 184));
                var ghostFill = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255));
                var ghostH = Math.Min(14.0, Math.Max(6.0, rollTailH - 4.0));
                var prevGhostBottom = originY - Math.Max(4.0, (page.MarginTopMm + page.MarginBottomMm) * scale + rowGapGhostVisual);

                for (var c = 0; c < visibleCols; c++)
                {
                    var colX = originX + (c * (labelW + gapXVisual));
                    if (prevGhostBottom - ghostH >= 2)
                    {
                        var prevGhost = new Rectangle { Width = labelW, Height = ghostH, RadiusX = 3, RadiusY = 3, Fill = ghostFill, Stroke = ghostStroke, StrokeThickness = 0.8 };
                        Canvas.SetLeft(prevGhost, colX);
                        Canvas.SetTop(prevGhost, prevGhostBottom - ghostH);
                        SchematicCanvas.Children.Add(prevGhost);
                    }
                    if (nextGhostTop + ghostH <= canvasH - 2)
                    {
                        var nextGhost = new Rectangle { Width = labelW, Height = ghostH, RadiusX = 3, RadiusY = 3, Fill = ghostFill, Stroke = ghostStroke, StrokeThickness = 0.8 };
                        Canvas.SetLeft(nextGhost, colX);
                        Canvas.SetTop(nextGhost, nextGhostTop);
                        SchematicCanvas.Children.Add(nextGhost);
                    }
                }
            }

            // Build order index lookup for visible cells using PageSetup.ComputeSlotGridPosition
            var orderGrid = new int[visibleRows, visibleCols];
            var totalSlots = page.SlotsPerPage;
            for (var s = 0; s < totalSlots; s++)
            {
                var (gr, gc) = page.ComputeSlotGridPosition(s);
                if (gr < visibleRows && gc < visibleCols)
                {
                    orderGrid[gr, gc] = s + 1;
                }
            }

            var dxVisual = Math.Max(-8, Math.Min(8, offset.OffsetXMm * scale));
            var dyVisual = Math.Max(-8, Math.Min(8, offset.OffsetYMm * scale));
            var highlightOffset = ActiveFocusTarget == PageSetupFocusTarget.OffsetX || ActiveFocusTarget == PageSetupFocusTarget.OffsetY;
            var showOrderNumbers = page.SlotsPerPage > 1;
            var cornerPx = page.LabelShape == LabelPageShape.RoundedRectangle
                ? Math.Min(Math.Min(labelW, labelH) / 2.0, page.CornerRadiusMm * scale)
                : Math.Min(3, Math.Min(labelW, labelH) * 0.06);

            for (var r = 0; r < visibleRows; r++)
            {
                var rowY = originY + (r * (labelH + gapYVisual));
                for (var c = 0; c < visibleCols; c++)
                {
                    var colX = originX + (c * (labelW + gapXVisual));

                    Shape labelShapeEl = page.LabelShape == LabelPageShape.Ellipse
                        ? new Ellipse
                        {
                            Width = labelW,
                            Height = labelH,
                            Fill = Brushes.White,
                            Stroke = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                            StrokeThickness = 1.1,
                            Tag = "SchematicLabelShape"
                        }
                        : new Rectangle
                        {
                            Width = labelW,
                            Height = labelH,
                            RadiusX = cornerPx,
                            RadiusY = cornerPx,
                            Fill = Brushes.White,
                            Stroke = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                            StrokeThickness = 1.1,
                            Tag = "SchematicLabelShape"
                        };
                    Canvas.SetLeft(labelShapeEl, colX);
                    Canvas.SetTop(labelShapeEl, rowY);
                    SchematicCanvas.Children.Add(labelShapeEl);

                    var innerInset = Math.Min(5, Math.Min(labelW, labelH) * 0.16);
                    var innerRect = new Rectangle
                    {
                        Width = Math.Max(2, labelW - innerInset * 2),
                        Height = Math.Max(2, labelH - innerInset * 2),
                        Stroke = new SolidColorBrush(Color.FromRgb(0, 102, 204)),
                        StrokeThickness = highlightOffset ? 1.6 : 0.9,
                        StrokeDashArray = new DoubleCollection { 3, 2 },
                        Fill = Brushes.Transparent
                    };
                    Canvas.SetLeft(innerRect, colX + innerInset + dxVisual);
                    Canvas.SetTop(innerRect, rowY + innerInset + dyVisual);
                    SchematicCanvas.Children.Add(innerRect);

                    if (showOrderNumbers && orderGrid[r, c] > 0 && labelW >= 16 && labelH >= 14)
                    {
                        var numText = new TextBlock
                        {
                            Text = orderGrid[r, c].ToString(CultureInfo.InvariantCulture),
                            FontSize = Math.Max(8.5, Math.Min(11, Math.Min(labelW, labelH) * 0.28)),
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Color.FromRgb(0, 102, 204)),
                            Tag = "PrintOrderNumber"
                        };
                        Canvas.SetLeft(numText, colX + 4);
                        Canvas.SetTop(numText, rowY + 2);
                        SchematicCanvas.Children.Add(numText);
                    }
                }
            }

            if (LastPrintableAreaRisk != null && LastPrintableAreaRisk.HasContentRisk)
            {
                DrawSchematicPrintableAreaRiskOverlay(
                    paperOriginX,
                    paperOriginY,
                    paperDrawW,
                    paperDrawH,
                    scale,
                    page.Orientation,
                    LastPrintableAreaRisk);
            }

            if (ActiveFocusTarget != PageSetupFocusTarget.None)
            {
                var rowGapTargetBottom = visibleRows > 1
                    ? originY + labelH + gapYVisual
                    : Math.Min(canvasH - 12, nextGhostTop);

                DrawFocusRuler(
                    ActiveFocusTarget,
                    ruler,
                    canvasW,
                    canvasH,
                    paperOriginX,
                    paperOriginY,
                    paperDrawW,
                    paperDrawH,
                    originX,
                    originY,
                    labelW,
                    labelH,
                    gapXVisual,
                    rowGapTargetBottom,
                    visibleRows,
                    visibleCols,
                    gapYVisual,
                    dxVisual,
                    dyVisual);
            }
        }

        private void DrawFocusRuler(
            PageSetupFocusTarget target,
            SchematicRulerDescriptor ruler,
            double canvasW,
            double canvasH,
            double paperX,
            double paperY,
            double paperW,
            double paperH,
            double labelX,
            double labelY,
            double labelW,
            double labelH,
            double gapXVisual,
            double rowGapTargetBottom,
            int visibleRows,
            int visibleCols,
            double gapYVisual,
            double dxVisual,
            double dyVisual)
        {
            var accent = ruler.IsEffective
                ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                : new SolidColorBrush(Color.FromRgb(100, 116, 139));
            var lastLabelRight = labelX + ((visibleCols - 1) * (labelW + gapXVisual)) + labelW;
            var lastLabelBottom = labelY + ((visibleRows - 1) * (labelH + gapYVisual)) + labelH;

            switch (target)
            {
                case PageSetupFocusTarget.MarginLeft:
                    DrawHorizontalDimension(paperX, labelX, Math.Max(24, paperY - 16), paperY, labelY, ruler.LabelText, accent, canvasW, canvasH, badgeAbove: true);
                    break;
                case PageSetupFocusTarget.MarginRight:
                    DrawHorizontalDimension(lastLabelRight, paperX + paperW, Math.Max(24, paperY - 16), labelY, paperY, ruler.LabelText, accent, canvasW, canvasH, badgeAbove: true);
                    break;
                case PageSetupFocusTarget.MarginTop:
                    DrawVerticalDimension(paperY, labelY, Math.Max(20, paperX - 18), paperX, labelX, ruler.LabelText, accent, canvasW, canvasH, badgeLeft: true);
                    break;
                case PageSetupFocusTarget.MarginBottom:
                    DrawVerticalDimension(lastLabelBottom, paperY + paperH, Math.Max(20, paperX - 18), labelX, paperX, ruler.LabelText, accent, canvasW, canvasH, badgeLeft: true);
                    break;
                case PageSetupFocusTarget.ColumnGap:
                    if (visibleCols > 1)
                    {
                        var col1Right = labelX + labelW;
                        DrawHorizontalDimension(col1Right, col1Right + gapXVisual, Math.Max(24, labelY - 18), labelY, labelY, ruler.LabelText, accent, canvasW, canvasH, badgeAbove: true);
                    }
                    else
                    {
                        AddRulerBadge(ruler.LabelText, paperX + paperW / 2.0, Math.Max(14, paperY - 24), accent, canvasW, canvasH);
                    }
                    break;
                case PageSetupFocusTarget.RowGap:
                    DrawVerticalDimension(labelY + labelH, rowGapTargetBottom, Math.Min(canvasW - 22, paperX + paperW + 18), labelX + labelW, labelX + labelW, ruler.LabelText, accent, canvasW, canvasH, badgeLeft: false);
                    break;
                case PageSetupFocusTarget.LabelWidth:
                    DrawHorizontalDimension(labelX, labelX + labelW, Math.Max(24, labelY - 18), labelY, labelY, ruler.LabelText, accent, canvasW, canvasH, badgeAbove: true);
                    break;
                case PageSetupFocusTarget.LabelHeight:
                    DrawVerticalDimension(labelY, labelY + labelH, Math.Max(20, paperX - 18), labelX, labelX, ruler.LabelText, accent, canvasW, canvasH, badgeLeft: true);
                    break;
                case PageSetupFocusTarget.PaperWidth:
                    DrawHorizontalDimension(paperX, paperX + paperW, Math.Min(canvasH - 22, paperY + paperH + 18), paperY + paperH, paperY + paperH, ruler.LabelText, accent, canvasW, canvasH, badgeAbove: false);
                    break;
                case PageSetupFocusTarget.PaperHeight:
                    DrawVerticalDimension(paperY, paperY + paperH, Math.Min(canvasW - 22, paperX + paperW + 18), paperX + paperW, paperX + paperW, ruler.LabelText, accent, canvasW, canvasH, badgeLeft: false);
                    break;
                case PageSetupFocusTarget.OffsetX:
                case PageSetupFocusTarget.OffsetY:
                    var cx = labelX + labelW / 2.0;
                    var cy = labelY + labelH / 2.0;
                    var tx = target == PageSetupFocusTarget.OffsetX ? cx + (Math.Abs(dxVisual) < 1 ? 0 : dxVisual * 2.0) : cx;
                    var ty = target == PageSetupFocusTarget.OffsetY ? cy + (Math.Abs(dyVisual) < 1 ? 0 : dyVisual * 2.0) : cy;
                    AddLine(cx, cy, tx, ty, accent, 1.8, tag: "FocusRuler");
                    if (Math.Abs(tx - cx) >= 1.5 || Math.Abs(ty - cy) >= 1.5)
                    {
                        AddArrowHead(tx, ty, Math.Sign(tx - cx), Math.Sign(ty - cy), accent);
                    }
                    AddRulerBadge(ruler.LabelText, cx, Math.Max(14, labelY - 22), accent, canvasW, canvasH);
                    break;
            }
        }

        private void DrawHorizontalDimension(
            double x1,
            double x2,
            double yLine,
            double anchorY1,
            double anchorY2,
            string badgeText,
            Brush brush,
            double canvasW,
            double canvasH,
            bool badgeAbove)
        {
            var left = Math.Min(x1, x2);
            var right = Math.Max(x1, x2);
            var dash = new DoubleCollection { 2.5, 2 };

            // Extension lines from actual geometry edges to dimension line
            AddLine(left, anchorY1, left, yLine, brush, 1.0, dash, "FocusRuler");
            AddLine(right, anchorY2, right, yLine, brush, 1.0, dash, "FocusRuler");

            var span = right - left;
            if (span >= 18)
            {
                // Internal double-headed dimension line
                AddLine(left, yLine, right, yLine, brush, 1.3, tag: "FocusRuler");
                AddArrowHead(left, yLine, -1, 0, brush);
                AddArrowHead(right, yLine, 1, 0, brush);
            }
            else
            {
                // BarTender style external opposing arrows (->||<-) for narrow or 0 mm margins/gaps
                var arm = 13.0;
                AddLine(left - arm, yLine, left, yLine, brush, 1.3, tag: "FocusRuler");
                AddArrowHead(left, yLine, 1, 0, brush);
                AddLine(right, yLine, right + arm, yLine, brush, 1.3, tag: "FocusRuler");
                AddArrowHead(right, yLine, -1, 0, brush);
            }

            var midX = (left + right) / 2.0;
            var badgeY = badgeAbove ? yLine - 22 : yLine + 6;
            AddRulerBadge(badgeText, midX, badgeY, brush, canvasW, canvasH);
        }

        private void DrawVerticalDimension(
            double y1,
            double y2,
            double xLine,
            double anchorX1,
            double anchorX2,
            string badgeText,
            Brush brush,
            double canvasW,
            double canvasH,
            bool badgeLeft)
        {
            var top = Math.Min(y1, y2);
            var bottom = Math.Max(y1, y2);
            var dash = new DoubleCollection { 2.5, 2 };

            AddLine(anchorX1, top, xLine, top, brush, 1.0, dash, "FocusRuler");
            AddLine(anchorX2, bottom, xLine, bottom, brush, 1.0, dash, "FocusRuler");

            var span = bottom - top;
            if (span >= 18)
            {
                AddLine(xLine, top, xLine, bottom, brush, 1.3, tag: "FocusRuler");
                AddArrowHead(xLine, top, 0, -1, brush);
                AddArrowHead(xLine, bottom, 0, 1, brush);
            }
            else
            {
                var arm = 13.0;
                AddLine(xLine, top - arm, xLine, top, brush, 1.3, tag: "FocusRuler");
                AddArrowHead(xLine, top, 0, 1, brush);
                AddLine(xLine, bottom, xLine, bottom + arm, brush, 1.3, tag: "FocusRuler");
                AddArrowHead(xLine, bottom, 0, -1, brush);
            }

            var midY = (top + bottom) / 2.0;
            var badgeX = badgeLeft ? xLine - 6 : xLine + 36;
            AddRulerBadge(badgeText, badgeX, midY - 10, brush, canvasW, canvasH);
        }

        private void DrawSchematicPrintableAreaRiskOverlay(
            double paperX,
            double paperY,
            double paperW,
            double paperH,
            double scale,
            PageOrientation orientation,
            PrintableAreaRiskEvaluation risk)
        {
            var hatchBrush = CreatePrintableAreaRiskHatchBrush();
            var redDashBrush = CreateFrozenBrush(220, 38, 38, 220);
            var dash = new DoubleCollection { 4, 2.5 };

            // 示意图绘制在未旋转模板坐标系下：
            // Portrait (0°)：输出左边 = 模板左边，输出顶边 = 模板顶边。
            // Landscape (顺时针 90°)：输出左边 = 模板底边（MarginBottom），输出顶边 = 模板左边（MarginLeft）。
            if (orientation == PageOrientation.Landscape)
            {
                if (risk.IsLeftRisk && risk.UnprintableLeftMm > 0)
                {
                    var bandH = Math.Min(paperH, Math.Max(4.0, risk.UnprintableLeftMm * scale));
                    var bandTop = paperY + paperH - bandH;
                    var bandRect = new Rectangle
                    {
                        Width = paperW,
                        Height = bandH,
                        Fill = hatchBrush,
                        Tag = "PrintableAreaRiskBand"
                    };
                    Canvas.SetLeft(bandRect, paperX);
                    Canvas.SetTop(bandRect, bandTop);
                    SchematicCanvas.Children.Add(bandRect);
                    AddLine(paperX, bandTop, paperX + paperW, bandTop, redDashBrush, 1.1, dash, "PrintableAreaRiskLine");
                }

                if (risk.IsTopRisk && risk.UnprintableTopMm > 0)
                {
                    var bandW = Math.Min(paperW, Math.Max(4.0, risk.UnprintableTopMm * scale));
                    var bandRect = new Rectangle
                    {
                        Width = bandW,
                        Height = paperH,
                        Fill = hatchBrush,
                        Tag = "PrintableAreaRiskBand"
                    };
                    Canvas.SetLeft(bandRect, paperX);
                    Canvas.SetTop(bandRect, paperY);
                    SchematicCanvas.Children.Add(bandRect);
                    AddLine(paperX + bandW, paperY, paperX + bandW, paperY + paperH, redDashBrush, 1.1, dash, "PrintableAreaRiskLine");
                }
            }
            else
            {
                if (risk.IsLeftRisk && risk.UnprintableLeftMm > 0)
                {
                    var bandW = Math.Min(paperW, Math.Max(4.0, risk.UnprintableLeftMm * scale));
                    var bandRect = new Rectangle
                    {
                        Width = bandW,
                        Height = paperH,
                        Fill = hatchBrush,
                        Tag = "PrintableAreaRiskBand"
                    };
                    Canvas.SetLeft(bandRect, paperX);
                    Canvas.SetTop(bandRect, paperY);
                    SchematicCanvas.Children.Add(bandRect);
                    AddLine(paperX + bandW, paperY, paperX + bandW, paperY + paperH, redDashBrush, 1.1, dash, "PrintableAreaRiskLine");
                }

                if (risk.IsTopRisk && risk.UnprintableTopMm > 0)
                {
                    var bandH = Math.Min(paperH, Math.Max(4.0, risk.UnprintableTopMm * scale));
                    var bandRect = new Rectangle
                    {
                        Width = paperW,
                        Height = bandH,
                        Fill = hatchBrush,
                        Tag = "PrintableAreaRiskBand"
                    };
                    Canvas.SetLeft(bandRect, paperX);
                    Canvas.SetTop(bandRect, paperY);
                    SchematicCanvas.Children.Add(bandRect);
                    AddLine(paperX, paperY + bandH, paperX + paperW, paperY + bandH, redDashBrush, 1.1, dash, "PrintableAreaRiskLine");
                }
            }
        }

        private static DrawingBrush CreatePrintableAreaRiskHatchBrush()
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(
                CreateFrozenBrush(220, 38, 38, 40),
                null,
                new RectangleGeometry(new Rect(0, 0, 8, 8))));
            var pen = new Pen(CreateFrozenBrush(217, 119, 6, 130), 1.0);
            pen.Freeze();
            group.Children.Add(new GeometryDrawing(
                null,
                pen,
                new LineGeometry(new Point(0, 8), new Point(8, 0))));

            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 8, 8),
                ViewportUnits = BrushMappingMode.Absolute
            };
            brush.Freeze();
            return brush;
        }

        private void AddLine(
            double x1,
            double y1,
            double x2,
            double y2,
            Brush stroke,
            double thickness,
            DoubleCollection? dash = null,
            string? tag = null)
        {
            var line = new Line
            {
                X1 = x1,
                Y1 = y1,
                X2 = x2,
                Y2 = y2,
                Stroke = stroke,
                StrokeThickness = thickness,
                Tag = tag
            };
            if (dash != null)
            {
                line.StrokeDashArray = dash;
            }
            SchematicCanvas.Children.Add(line);
        }

        private void AddArrowHead(double tipX, double tipY, double dirX, double dirY, Brush fill)
        {
            const double len = 6.0;
            const double halfW = 3.0;
            var baseX = tipX - dirX * len;
            var baseY = tipY - dirY * len;
            var perpX = -dirY * halfW;
            var perpY = dirX * halfW;

            var poly = new Polygon
            {
                Fill = fill,
                Tag = "FocusRuler",
                Points = new PointCollection
                {
                    new Point(tipX, tipY),
                    new Point(baseX + perpX, baseY + perpY),
                    new Point(baseX - perpX, baseY - perpY)
                }
            };
            SchematicCanvas.Children.Add(poly);
        }

        private void AddRulerBadge(string text, double centerX, double topY, Brush background, double canvasW, double canvasH)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var tb = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold
            };
            var border = new Border
            {
                Background = background,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 2, 7, 2),
                Child = tb,
                Tag = "FocusRuler"
            };
            border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bw = border.DesiredSize.Width;
            var bh = border.DesiredSize.Height;

            var left = Math.Max(4, Math.Min(canvasW - bw - 4, centerX - bw / 2.0));
            var top = Math.Max(2, Math.Min(canvasH - bh - 2, topY));
            Canvas.SetLeft(border, left);
            Canvas.SetTop(border, top);
            SchematicCanvas.Children.Add(border);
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
            var validation = ValidateCurrentInputs();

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
