using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Models;
using AutoLabel.Desktop.Services;

namespace AutoLabel.Desktop.Views
{
    public partial class FieldManagementDialog : Window
    {
        private readonly LabelTemplate _template;
        private readonly TemplateRuntimeState? _runtimeState;
        private readonly IClock _clock;
        private readonly bool _suppressModalDialogs;
        private readonly List<TemplateField> _workingFields;
        private readonly Dictionary<string, string> _rawFixedLengthById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _workingDefaultValuesById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rawSerialDigitLengthById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rawSerialInitialStartById = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _isBindingSelection;

        public List<TemplateField> ResultFields { get; private set; } = new List<TemplateField>();
        public Dictionary<string, string> ResultManualValues { get; private set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        internal string? LastValidationMessage { get; private set; }
        internal int WorkingFieldsCountForTest => _workingFields.Count;

        public FieldManagementDialog(
            LabelTemplate template,
            IClock? clock = null,
            bool suppressModalDialogs = false,
            TemplateRuntimeState? runtimeState = null,
            string? initialFieldId = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            InitializeComponent();
            _template = template;
            _runtimeState = runtimeState;
            _clock = clock ?? SystemClock.Instance;
            _suppressModalDialogs = suppressModalDialogs;
            _workingFields = FieldConfigurationService.CloneFields(template.Fields);

            foreach (var f in _workingFields)
            {
                if (f.SourceType == FieldSourceType.ManualInput)
                {
                    _rawFixedLengthById[f.Id] = f.FixedLength.HasValue
                        ? f.FixedLength.Value.ToString(CultureInfo.InvariantCulture)
                        : string.Empty;
                    if (f.DefaultValue != null)
                    {
                        _workingDefaultValuesById[f.Id] = f.DefaultValue;
                    }
                    else if (_runtimeState != null && _runtimeState.LastManualValues.TryGetValue(f.Id, out var savedVal) && savedVal != null)
                    {
                        _workingDefaultValuesById[f.Id] = savedVal;
                    }
                    else
                    {
                        _workingDefaultValuesById[f.Id] = string.Empty;
                    }
                }
                else if (f.SourceType == FieldSourceType.SerialNumber)
                {
                    f.SerialRule ??= new SerialRule();
                    _rawSerialDigitLengthById[f.Id] = f.SerialRule.DigitLength.ToString(CultureInfo.InvariantCulture);
                    _rawSerialInitialStartById[f.Id] = f.SerialRule.InitialStart.ToString(CultureInfo.InvariantCulture);
                }
            }

            Title = string.IsNullOrWhiteSpace(template.Name)
                ? "数据源"
                : $"数据源 — {template.Name}";
            HeaderTitleText.Text = Title;

            var initialIdx = -1;
            if (!string.IsNullOrWhiteSpace(initialFieldId))
            {
                initialIdx = _workingFields.FindIndex(f => string.Equals(f.Id, initialFieldId, StringComparison.Ordinal));
            }
            if (initialIdx < 0 && _workingFields.Count > 0)
            {
                initialIdx = 0;
            }
            RefreshFieldList(selectedIndex: initialIdx);
        }

        private void RefreshFieldList(int selectedIndex)
        {
            _isBindingSelection = true;
            try
            {
                FieldCountBadgeText.Text = $"{_workingFields.Count} 个字段";
                FieldListBox.ItemsSource = null;
                FieldListBox.ItemsSource = _workingFields.Select(FormatFieldListItem).ToList();

                if (selectedIndex >= 0 && selectedIndex < _workingFields.Count)
                {
                    FieldListBox.SelectedIndex = selectedIndex;
                }
                else
                {
                    FieldListBox.SelectedIndex = -1;
                }
            }
            finally
            {
                _isBindingSelection = false;
            }

            BindSelectedFieldToEditor();
        }

        private string FormatFieldListItem(TemplateField field)
        {
            var name = string.IsNullOrWhiteSpace(field.DisplayName) ? "（未命名）" : field.DisplayName;
            return field.SourceType switch
            {
                FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => $"▸ {name}  [日期/时间]",
                FieldSourceType.SerialNumber => $"▸ {name}  [流水号]",
                _ => $"▸ {name}"
            };
        }

        private void OnNewFieldButtonClick(object sender, RoutedEventArgs e)
        {
            if (NewFieldMenu == null) return;
            NewFieldMenu.PlacementTarget = NewFieldBtn;
            NewFieldMenu.Placement = PlacementMode.Top;
            NewFieldMenu.IsOpen = true;
        }

        private void OnDuplicateFieldClick(object sender, RoutedEventArgs e) => InvokeDuplicateSelectedFieldForTest();

        internal void InvokeDuplicateSelectedFieldForTest()
        {
            var idx = FieldListBox.SelectedIndex;
            if (idx < 0 || idx >= _workingFields.Count) return;

            var src = _workingFields[idx];
            var copy = FieldConfigurationService.CloneFields(new[] { src })[0];
            copy.Id = $"f_copy_{Guid.NewGuid():N}".Substring(0, 15);
            copy.DisplayName = string.IsNullOrWhiteSpace(src.DisplayName) ? "新数据源" : $"{src.DisplayName}_副本";
            _workingFields.Insert(idx + 1, copy);

            if (copy.SourceType == FieldSourceType.ManualInput)
            {
                _rawFixedLengthById[copy.Id] = _rawFixedLengthById.TryGetValue(src.Id, out var rawLen)
                    ? rawLen
                    : (copy.FixedLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
                _workingDefaultValuesById[copy.Id] = _workingDefaultValuesById.TryGetValue(src.Id, out var defVal)
                    ? defVal
                    : string.Empty;
            }
            else if (copy.SourceType == FieldSourceType.SerialNumber)
            {
                copy.SerialRule ??= new SerialRule();
                _rawSerialDigitLengthById[copy.Id] = copy.SerialRule.DigitLength.ToString(CultureInfo.InvariantCulture);
                _rawSerialInitialStartById[copy.Id] = copy.SerialRule.InitialStart.ToString(CultureInfo.InvariantCulture);
            }

            RefreshFieldList(idx + 1);
        }

        private void OnMoveFieldUpClick(object sender, RoutedEventArgs e) => InvokeMoveSelectedFieldForTest(-1);

        private void OnMoveFieldDownClick(object sender, RoutedEventArgs e) => InvokeMoveSelectedFieldForTest(1);

        internal void InvokeMoveSelectedFieldForTest(int delta)
        {
            var idx = FieldListBox.SelectedIndex;
            var to = idx + delta;
            if (idx < 0 || idx >= _workingFields.Count || to < 0 || to >= _workingFields.Count) return;
            (_workingFields[idx], _workingFields[to]) = (_workingFields[to], _workingFields[idx]);
            RefreshFieldList(to);
        }

        private void BindSelectedFieldToEditor()
        {
            _isBindingSelection = true;
            try
            {
                var idx = FieldListBox.SelectedIndex;
                var hasSel = idx >= 0 && idx < _workingFields.Count;
                DeleteFieldBtn.IsEnabled = hasSel;
                DuplicateFieldBtn.IsEnabled = hasSel;
                MoveFieldUpBtn.IsEnabled = hasSel && idx > 0;
                MoveFieldDownBtn.IsEnabled = hasSel && idx < _workingFields.Count - 1;

                if (!hasSel)
                {
                    DetailRootPanel.Visibility = Visibility.Collapsed;
                    return;
                }

                DetailRootPanel.Visibility = Visibility.Visible;
                var field = _workingFields[idx];
                SelectedFieldHeaderText.Text = string.IsNullOrWhiteSpace(field.DisplayName) ? "数据源" : field.DisplayName;

                var refSummary = FieldConfigurationService.GetFieldReferenceSummary(_template, field.Id);
                ReferenceCountText.Text = refSummary.DisplayText;

                DisplayNameBox.Text = field.DisplayName ?? string.Empty;

                var isManual = field.SourceType == FieldSourceType.ManualInput;
                var isDateTime = field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime;
                var isSerial = field.SourceType == FieldSourceType.SerialNumber;

                CommonNamePanel.Visibility = Visibility.Visible;
                ManualConfigCard.Visibility = isManual ? Visibility.Visible : Visibility.Collapsed;
                DateTimeConfigCard.Visibility = isDateTime ? Visibility.Visible : Visibility.Collapsed;
                SerialConfigCard.Visibility = isSerial ? Visibility.Visible : Visibility.Collapsed;
                DeleteFieldBtn.IsEnabled = true;

                if (isManual)
                {
                    SourceTypeRow.Visibility = Visibility.Collapsed;
                    SourceTypeBadgeText.Text = "数据源";
                    SdkFieldNameBox.Text = field.SdkFieldName ?? string.Empty;
                    DefaultValueBox.Text = _workingDefaultValuesById.TryGetValue(field.Id, out var defVal) ? defVal : string.Empty;
                    FixedLengthBox.Text = _rawFixedLengthById.TryGetValue(field.Id, out var rawLen)
                        ? rawLen
                        : (field.FixedLength.HasValue ? field.FixedLength.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
                    IsRequiredCheck.IsChecked = field.IsRequired;
                }
                else if (isDateTime)
                {
                    SourceTypeRow.Visibility = Visibility.Visible;
                    SourceTypeBadgeText.Text = "日期 / 时间";
                    DateTimeSourceHintText.Text = "日期 / 时间格式（通过格式区分日期、时间或完整时间戳）";
                    DateTimeFormatBox.Text = field.DateTimeFormat ?? string.Empty;
                }
                else if (isSerial)
                {
                    SourceTypeRow.Visibility = Visibility.Visible;
                    SourceTypeBadgeText.Text = "流水号";
                    field.SerialRule ??= new SerialRule();
                    SerialPrefixBox.Text = field.SerialRule.Prefix ?? string.Empty;
                    SerialSuffixBox.Text = field.SerialRule.Suffix ?? string.Empty;
                    SerialDigitLengthBox.Text = _rawSerialDigitLengthById.TryGetValue(field.Id, out var rawDigits)
                        ? rawDigits
                        : field.SerialRule.DigitLength.ToString(CultureInfo.InvariantCulture);
                    SerialInitialStartBox.Text = _rawSerialInitialStartById.TryGetValue(field.Id, out var rawInit)
                        ? rawInit
                        : field.SerialRule.InitialStart.ToString(CultureInfo.InvariantCulture);
                }
            }
            finally
            {
                _isBindingSelection = false;
            }

            UpdateSelectedFieldValidationPreview();
        }

        private void OnFieldSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isBindingSelection) return;
            BindSelectedFieldToEditor();
        }

        private void OnEditorFieldChanged(object sender, RoutedEventArgs e)
        {
            if (_isBindingSelection) return;
            var idx = FieldListBox.SelectedIndex;
            if (idx < 0 || idx >= _workingFields.Count) return;

            var field = _workingFields[idx];
            field.DisplayName = DisplayNameBox.Text ?? string.Empty;
            SelectedFieldHeaderText.Text = string.IsNullOrWhiteSpace(field.DisplayName) ? "数据源" : field.DisplayName;

            if (field.SourceType == FieldSourceType.ManualInput)
            {
                // Merge SDK field name with 名称: typing in DisplayNameBox auto-syncs SdkFieldNameBox;
                // explicit writes to SdkFieldNameBox (e.g. legacy tests) are still respected.
                if (ReferenceEquals(sender, DisplayNameBox))
                {
                    _isBindingSelection = true;
                    try
                    {
                        SdkFieldNameBox.Text = field.DisplayName.Trim();
                    }
                    finally
                    {
                        _isBindingSelection = false;
                    }
                }
                field.SdkFieldName = string.IsNullOrWhiteSpace(SdkFieldNameBox.Text) ? null : SdkFieldNameBox.Text.Trim();
                if (ReferenceEquals(sender, DefaultValueBox))
                {
                    var newDef = DefaultValueBox.Text ?? string.Empty;
                    field.DefaultValue = newDef;
                    _workingDefaultValuesById[field.Id] = newDef;
                }
                else
                {
                    _workingDefaultValuesById[field.Id] = DefaultValueBox.Text ?? string.Empty;
                }
                field.IsRequired = IsRequiredCheck.IsChecked == true;
                var rawLen = FixedLengthBox.Text ?? string.Empty;
                _rawFixedLengthById[field.Id] = rawLen;

                var check = FieldConfigurationService.ValidateManualFieldInput(
                    field.DisplayName,
                    field.SdkFieldName,
                    field.IsRequired,
                    rawLen);
                field.FixedLength = check.IsValid ? check.ParsedFixedLength : null;
            }
            else if (field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime)
            {
                field.DateTimeFormat = DateTimeFormatBox.Text ?? string.Empty;
            }
            else if (field.SourceType == FieldSourceType.SerialNumber)
            {
                field.SerialRule ??= new SerialRule();
                field.SerialRule.Prefix = SerialPrefixBox.Text ?? string.Empty;
                field.SerialRule.Suffix = SerialSuffixBox.Text ?? string.Empty;

                var rawDigits = SerialDigitLengthBox.Text ?? string.Empty;
                var rawInit = SerialInitialStartBox.Text ?? string.Empty;
                _rawSerialDigitLengthById[field.Id] = rawDigits;
                _rawSerialInitialStartById[field.Id] = rawInit;

                var existingProgress = _runtimeState != null && _runtimeState.SerialProgressMap.TryGetValue(field.Id, out var p)
                    ? p
                    : null;
                var check = FieldConfigurationService.ValidateSerialFieldInput(
                    field.DisplayName,
                    field.SerialRule.Prefix,
                    field.SerialRule.Suffix,
                    rawDigits,
                    rawInit,
                    existingProgress);
                if (check.IsValid)
                {
                    field.SerialRule.DigitLength = check.ParsedDigitLength!.Value;
                    field.SerialRule.InitialStart = check.ParsedInitialStart!.Value;
                }
            }

            UpdateSelectedFieldValidationPreview();
            UpdateListItemLabelInPlace(idx);
        }

        private void OnDateFormatPresetClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string fmt)
            {
                DateTimeFormatBox.Text = fmt;
            }
        }

        private void OnSerialDigitDecClick(object sender, RoutedEventArgs e)
        {
            if (int.TryParse((SerialDigitLengthBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var current))
            {
                SerialDigitLengthBox.Text = Math.Max(1, current - 1).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                SerialDigitLengthBox.Text = "1";
            }
        }

        private void OnSerialDigitIncClick(object sender, RoutedEventArgs e)
        {
            if (int.TryParse((SerialDigitLengthBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var current))
            {
                SerialDigitLengthBox.Text = Math.Min(18, current + 1).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                SerialDigitLengthBox.Text = "4";
            }
        }

        private void UpdateListItemLabelInPlace(int idx)
        {
            _isBindingSelection = true;
            try
            {
                FieldListBox.ItemsSource = null;
                FieldListBox.ItemsSource = _workingFields.Select(FormatFieldListItem).ToList();
                FieldListBox.SelectedIndex = idx;
            }
            finally
            {
                _isBindingSelection = false;
            }
        }

        private FieldValidationResult ValidateWorkingField(TemplateField field)
        {
            if (field.SourceType == FieldSourceType.ManualInput)
            {
                var rawLen = _rawFixedLengthById.TryGetValue(field.Id, out var r)
                    ? r
                    : (field.FixedLength.HasValue ? field.FixedLength.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
                return FieldConfigurationService.ValidateManualFieldInput(
                    field.DisplayName,
                    field.SdkFieldName,
                    field.IsRequired,
                    rawLen);
            }

            if (field.SourceType == FieldSourceType.SerialNumber)
            {
                var rule = field.SerialRule ?? new SerialRule();
                var rawDigits = _rawSerialDigitLengthById.TryGetValue(field.Id, out var d)
                    ? d
                    : rule.DigitLength.ToString(CultureInfo.InvariantCulture);
                var rawInit = _rawSerialInitialStartById.TryGetValue(field.Id, out var init)
                    ? init
                    : rule.InitialStart.ToString(CultureInfo.InvariantCulture);
                var existingProgress = _runtimeState != null && _runtimeState.SerialProgressMap.TryGetValue(field.Id, out var p)
                    ? p
                    : null;

                return FieldConfigurationService.ValidateSerialFieldInput(
                    field.DisplayName,
                    rule.Prefix,
                    rule.Suffix,
                    rawDigits,
                    rawInit,
                    existingProgress);
            }

            return FieldConfigurationService.ValidateField(field, _clock.Now, _runtimeState);
        }

        private void UpdateSelectedFieldValidationPreview()
        {
            var idx = FieldListBox.SelectedIndex;
            if (idx < 0 || idx >= _workingFields.Count) return;

            var field = _workingFields[idx];
            var validation = ValidateWorkingField(field);

            if (validation.IsValid)
            {
                RuleStatusBadge.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                RuleStatusBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(21, 128, 61));
                RuleStatusBadgeText.Text = "规则有效";
                LivePreviewValueText.Text = validation.PreviewText ?? "—";
                ValidationErrorBanner.Visibility = Visibility.Collapsed;
                ValidationErrorText.Text = string.Empty;
            }
            else
            {
                RuleStatusBadge.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226));
                RuleStatusBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                RuleStatusBadgeText.Text = "规则无效";
                LivePreviewValueText.Text = "无法预览（请修正无效规则）";
                ValidationErrorBanner.Visibility = Visibility.Visible;
                ValidationErrorText.Text = validation.ErrorMessage ?? "字段规则无效。";
            }
        }

        private void OnAddManualFieldClick(object sender, RoutedEventArgs e) => InvokeAddManualFieldForTest();
        private void OnAddSerialFieldClick(object sender, RoutedEventArgs e) => InvokeAddSerialFieldForTest();
        private void OnAddDateFieldClick(object sender, RoutedEventArgs e) => InvokeAddDateFieldForTest();
        private void OnAddTimeFieldClick(object sender, RoutedEventArgs e) => InvokeAddTimeFieldForTest();
        private void OnDeleteFieldClick(object sender, RoutedEventArgs e) => InvokeDeleteSelectedFieldForTest();
        private void OnApplyClick(object sender, RoutedEventArgs e)
        {
            if (TryApplyInternal())
            {
                DialogResult = true;
            }
        }

        internal void InvokeAddManualFieldForTest()
        {
            var num = _workingFields.Count(f => f.SourceType == FieldSourceType.ManualInput) + 1;
            var field = new TemplateField
            {
                Id = "f_manual_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = $"数据源{num}",
                SourceType = FieldSourceType.ManualInput,
                IsRequired = false,
                FixedLength = null,
                SdkFieldName = $"数据源{num}",
                DefaultValue = string.Empty
            };
            _workingFields.Add(field);
            _rawFixedLengthById[field.Id] = string.Empty;
            _workingDefaultValuesById[field.Id] = string.Empty;
            RefreshFieldList(_workingFields.Count - 1);
        }

        internal void InvokeAddSerialFieldForTest()
        {
            var num = _workingFields.Count(f => f.SourceType == FieldSourceType.SerialNumber) + 1;
            var field = new TemplateField
            {
                Id = "f_sn_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = num == 1 ? "SERIAL" : $"SERIAL{num}",
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule
                {
                    Prefix = string.Empty,
                    Suffix = string.Empty,
                    DigitLength = 4,
                    InitialStart = 1
                }
            };
            _workingFields.Add(field);
            _rawSerialDigitLengthById[field.Id] = "4";
            _rawSerialInitialStartById[field.Id] = "1";
            RefreshFieldList(_workingFields.Count - 1);
        }

        internal void InvokeAddDateFieldForTest()
        {
            var field = new TemplateField
            {
                Id = "f_date_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = "当前日期",
                SourceType = FieldSourceType.CurrentDate,
                DateTimeFormat = "yyyyMMdd"
            };
            _workingFields.Add(field);
            RefreshFieldList(_workingFields.Count - 1);
        }

        internal void InvokeAddTimeFieldForTest()
        {
            var field = new TemplateField
            {
                Id = "f_time_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = "当前时间",
                SourceType = FieldSourceType.CurrentTime,
                DateTimeFormat = "HH:mm:ss"
            };
            _workingFields.Add(field);
            RefreshFieldList(_workingFields.Count - 1);
        }

        internal void InvokeDeleteSelectedFieldForTest()
        {
            var idx = FieldListBox.SelectedIndex;
            if (idx < 0 || idx >= _workingFields.Count) return;

            var field = _workingFields[idx];
            var refSummary = FieldConfigurationService.GetFieldReferenceSummary(_template, field.Id);
            if (refSummary.TotalCount > 0)
            {
                ShowValidationError($"字段「{field.DisplayName}」{refSummary.DisplayText}，请先解除画布对象引用后再删除。");
                return;
            }

            _workingFields.RemoveAt(idx);
            _rawFixedLengthById.Remove(field.Id);
            _workingDefaultValuesById.Remove(field.Id);
            _rawSerialDigitLengthById.Remove(field.Id);
            _rawSerialInitialStartById.Remove(field.Id);
            RefreshFieldList(Math.Min(idx, _workingFields.Count - 1));
        }

        internal bool TryApplyForTest() => TryApplyInternal();

        private bool TryApplyInternal()
        {
            LastValidationMessage = null;

            for (var i = 0; i < _workingFields.Count; i++)
            {
                var field = _workingFields[i];
                var validation = ValidateWorkingField(field);
                if (!validation.IsValid)
                {
                    RefreshFieldList(i);
                    ShowValidationError($"字段「{(string.IsNullOrWhiteSpace(field.DisplayName) ? $"第 {i + 1} 项" : field.DisplayName)}」：{validation.ErrorMessage}");
                    return false;
                }

                if (field.SourceType == FieldSourceType.ManualInput)
                {
                    field.DisplayName = field.DisplayName.Trim();
                    field.SdkFieldName = validation.NormalizedSdkFieldName;
                    field.FixedLength = validation.ParsedFixedLength;
                }
                else if (field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime)
                {
                    field.DisplayName = field.DisplayName.Trim();
                    field.DateTimeFormat = string.IsNullOrWhiteSpace(field.DateTimeFormat)
                        ? null
                        : field.DateTimeFormat.Trim();
                }
                else if (field.SourceType == FieldSourceType.SerialNumber)
                {
                    field.DisplayName = field.DisplayName.Trim();
                    field.SerialRule ??= new SerialRule();
                    field.SerialRule.Prefix = field.SerialRule.Prefix ?? string.Empty;
                    field.SerialRule.Suffix = field.SerialRule.Suffix ?? string.Empty;
                    field.SerialRule.DigitLength = validation.ParsedDigitLength!.Value;
                    field.SerialRule.InitialStart = validation.ParsedInitialStart!.Value;
                }
            }

            ResultFields = FieldConfigurationService.CloneFields(_workingFields);
            ResultManualValues = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in ResultFields)
            {
                if (f.SourceType == FieldSourceType.ManualInput &&
                    _workingDefaultValuesById.TryGetValue(f.Id, out var defVal))
                {
                    ResultManualValues[f.Id] = defVal ?? string.Empty;
                }
            }
            return true;
        }

        private void ShowValidationError(string message)
        {
            LastValidationMessage = message;
            ValidationErrorBanner.Visibility = Visibility.Visible;
            ValidationErrorText.Text = message;
            if (!_suppressModalDialogs)
            {
                MessageBox.Show(this, message, "字段规则无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
