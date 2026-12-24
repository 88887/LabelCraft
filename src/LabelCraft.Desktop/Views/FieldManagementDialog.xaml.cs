using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using Microsoft.Win32;

namespace LabelCraft.Desktop.Views
{
    internal sealed class DataSourceDisplayItem
    {
        public DataSourceDisplayItem(string displayText, string? toolTipText)
        {
            DisplayText = displayText ?? string.Empty;
            ToolTipText = TemplateField.NormalizeDescription(toolTipText);
        }

        public string DisplayText { get; }
        public string? ToolTipText { get; }

        public override string ToString() => DisplayText;
    }

    public partial class FieldManagementDialog : Window
    {
        private readonly LabelTemplate? _template;
        private readonly TemplateRuntimeState? _runtimeState;
        private readonly IClock _clock;
        private readonly bool _suppressModalDialogs;
        private readonly IGlobalDataSourceStore _globalStore;
        private readonly string? _globalStorePath;

        private readonly List<TemplateField> _workingFields;
        private readonly List<TemplateField> _workingGlobalFields;
        private TemplateRuntimeState _workingGlobalRuntime;

        private readonly Dictionary<string, string> _rawFixedLengthById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _workingDefaultValuesById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rawSerialDigitLengthById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rawSerialInitialStartById = new Dictionary<string, string>(StringComparer.Ordinal);

        // Track scope-conversion rewrites (localFieldId -> globalId, or globalId -> localFieldId) to apply on Confirm
        private readonly List<(bool ToGlobal, string FromId, string ToId, string SnapshotName)> _pendingSegmentRewrites =
            new List<(bool, string, string, string)>();

        private bool _isBindingSelection;
        private bool _activeScopeIsGlobal;

        public List<TemplateField> ResultFields { get; private set; } = new List<TemplateField>();
        public Dictionary<string, string> ResultManualValues { get; private set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public GlobalDataSourceDocument? ResultGlobalDocument { get; private set; }
        public IReadOnlyList<(bool ToGlobal, string FromId, string ToId, string SnapshotName)> PendingSegmentRewrites => _pendingSegmentRewrites;

        internal string? LastValidationMessage { get; private set; }
        internal int WorkingFieldsCountForTest => _workingFields.Count;
        internal int WorkingGlobalFieldsCountForTest => _workingGlobalFields.Count;

        public FieldManagementDialog(
            LabelTemplate? template,
            IClock? clock = null,
            bool suppressModalDialogs = false,
            TemplateRuntimeState? runtimeState = null,
            string? initialFieldId = null,
            IGlobalDataSourceStore? globalStore = null,
            string? globalStorePath = null,
            bool initialSelectGlobal = false)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            LocalizationService.AttachAutoTranslateTextBlock(HeaderTitleText);
            LocalizationService.AttachAutoTranslateTextBlock(SelectedFieldHeaderText);
            LocalizationService.AttachAutoTranslateTextBlock(ReferenceCountText);
            LocalizationService.AttachAutoTranslateTextBlock(SourceTypeBadgeText);
            LocalizationService.AttachAutoTranslateTextBlock(DateTimeSourceHintText);
            LocalizationService.AttachAutoTranslateTextBlock(GlobalSerialProgressText);
            LocalizationService.AttachAutoTranslateTextBlock(RuleStatusBadgeText);
            LocalizationService.AttachAutoTranslateTextBlock(LivePreviewValueText);
            LocalizationService.AttachAutoTranslateTextBlock(ValidationErrorText);
            _template = template;
            _runtimeState = runtimeState;
            _clock = clock ?? SystemClock.Instance;
            _suppressModalDialogs = suppressModalDialogs;
            _globalStorePath = string.IsNullOrWhiteSpace(globalStorePath) ? null : globalStorePath!.Trim();
            _globalStore = globalStore ?? new FileGlobalDataSourceStore(_globalStorePath);

            _workingFields = _template != null
                ? FieldConfigurationService.CloneFields(_template.Fields)
                : new List<TemplateField>();

            GlobalDataSourceDocument loadedGlobal;
            try
            {
                loadedGlobal = _globalStore.LoadAsync(_globalStorePath).GetAwaiter().GetResult();
            }
            catch (LabelCraftException ex)
            {
                loadedGlobal = new GlobalDataSourceDocument();
                LastValidationMessage = ex.Message;
            }

            _workingGlobalFields = FieldConfigurationService.CloneFields(loadedGlobal.DataSources);
            _workingGlobalRuntime = GlobalDataSourceDocument.CloneRuntimeState(loadedGlobal.RuntimeState);

            InitializeFieldCaches(_workingFields, _runtimeState);
            InitializeFieldCaches(_workingGlobalFields, _workingGlobalRuntime);

            if (_template == null)
            {
                Title = LocalizationService.TranslateRuntimeText("全局数据源管理");
                NoTemplateHintText.Visibility = Visibility.Visible;
                FieldListBox.IsEnabled = false;
                LocalTabBtn.IsEnabled = false;
                LocalTabBtn.Opacity = 0.45;
            }
            else
            {
                Title = LocalizationService.TranslateRuntimeText(string.IsNullOrWhiteSpace(_template.Name)
                    ? "数据源"
                    : $"数据源 — {_template.Name}");
            }
            HeaderTitleText.Text = Title;

            var selectGlobal = initialSelectGlobal || _template == null;
            var initialIdx = -1;
            if (!string.IsNullOrWhiteSpace(initialFieldId))
            {
                if (selectGlobal)
                {
                    initialIdx = _workingGlobalFields.FindIndex(f => string.Equals(f.Id, initialFieldId, StringComparison.Ordinal));
                }
                else
                {
                    initialIdx = _workingFields.FindIndex(f => string.Equals(f.Id, initialFieldId, StringComparison.Ordinal));
                    if (initialIdx < 0)
                    {
                        var globalIdx = _workingGlobalFields.FindIndex(f => string.Equals(f.Id, initialFieldId, StringComparison.Ordinal));
                        if (globalIdx >= 0)
                        {
                            selectGlobal = true;
                            initialIdx = globalIdx;
                        }
                    }
                }
            }

            if (initialIdx < 0)
            {
                if (selectGlobal && _workingGlobalFields.Count > 0)
                {
                    initialIdx = 0;
                }
                else if (!selectGlobal && _workingFields.Count > 0)
                {
                    initialIdx = 0;
                }
                else if (_workingGlobalFields.Count > 0)
                {
                    selectGlobal = true;
                    initialIdx = 0;
                }
            }

            _activeScopeIsGlobal = selectGlobal;
            RefreshLists(selectGlobal, initialIdx);
        }

        private void InitializeFieldCaches(List<TemplateField> fields, TemplateRuntimeState? runtime)
        {
            foreach (var f in fields)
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
                    else if (runtime != null && runtime.LastManualValues.TryGetValue(f.Id, out var savedVal) && savedVal != null)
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
        }

        private List<TemplateField> ActiveList => _activeScopeIsGlobal ? _workingGlobalFields : _workingFields;
        private ListBox ActiveListBox => _activeScopeIsGlobal ? GlobalFieldListBox : FieldListBox;

        private void RefreshLists(bool selectGlobal, int selectedIndex)
        {
            _isBindingSelection = true;
            try
            {
                _activeScopeIsGlobal = selectGlobal || _template == null;

                GlobalFieldCountBadgeText.Text = $"({_workingGlobalFields.Count})";
                FieldCountBadgeText.Text = $"({_workingFields.Count})";

                // Sync Tab visual states & full-height panel visibility
                GlobalGroupPanel.Visibility = _activeScopeIsGlobal ? Visibility.Visible : Visibility.Collapsed;
                LocalGroupPanel.Visibility = _activeScopeIsGlobal ? Visibility.Collapsed : Visibility.Visible;

                if (_activeScopeIsGlobal)
                {
                    GlobalTabBtn.Background = new SolidColorBrush(Colors.White);
                    GlobalTabBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(147, 197, 253));
                    GlobalTabTitleText.FontWeight = FontWeights.SemiBold;
                    GlobalTabTitleText.Foreground = new SolidColorBrush(Color.FromRgb(0, 102, 204));

                    LocalTabBtn.Background = Brushes.Transparent;
                    LocalTabBtn.BorderBrush = Brushes.Transparent;
                    LocalTabTitleText.FontWeight = FontWeights.Medium;
                    LocalTabTitleText.Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                }
                else
                {
                    LocalTabBtn.Background = new SolidColorBrush(Colors.White);
                    LocalTabBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225));
                    LocalTabTitleText.FontWeight = FontWeights.SemiBold;
                    LocalTabTitleText.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));

                    GlobalTabBtn.Background = Brushes.Transparent;
                    GlobalTabBtn.BorderBrush = Brushes.Transparent;
                    GlobalTabTitleText.FontWeight = FontWeights.Medium;
                    GlobalTabTitleText.Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                }

                GlobalFieldListBox.ItemsSource = null;
                GlobalFieldListBox.ItemsSource = _workingGlobalFields.Select(f => FormatFieldListItem(f, isGlobal: true)).ToList();

                FieldListBox.ItemsSource = null;
                FieldListBox.ItemsSource = _workingFields.Select(f => FormatFieldListItem(f, isGlobal: false)).ToList();

                if (_activeScopeIsGlobal)
                {
                    FieldListBox.SelectedIndex = -1;
                    GlobalFieldListBox.SelectedIndex = (selectedIndex >= 0 && selectedIndex < _workingGlobalFields.Count) ? selectedIndex : -1;
                }
                else
                {
                    GlobalFieldListBox.SelectedIndex = -1;
                    FieldListBox.SelectedIndex = (selectedIndex >= 0 && selectedIndex < _workingFields.Count) ? selectedIndex : -1;
                }
            }
            finally
            {
                _isBindingSelection = false;
            }

            BindSelectedFieldToEditor();
        }

        private DataSourceDisplayItem FormatFieldListItem(TemplateField field, bool isGlobal)
        {
            var name = string.IsNullOrWhiteSpace(field.DisplayName) ? "（未命名）" : field.DisplayName;
            var prefix = isGlobal ? "🌐 " : "▸ ";
            string display;
            if (field.SourceType == FieldSourceType.SerialNumber && isGlobal &&
                _workingGlobalRuntime.SerialProgressMap.TryGetValue(field.Id, out var progress))
            {
                display = $"{prefix}{name}  [流水号 · {progress.LastUsedNumber}]";
            }
            else
            {
                display = field.SourceType switch
                {
                    FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => $"{prefix}{name}  [日期/时间]",
                    FieldSourceType.SerialNumber => $"{prefix}{name}  [流水号]",
                    _ => $"{prefix}{name}"
                };
            }

            return new DataSourceDisplayItem(display, field.Description);
        }

        private void OnGlobalGroupHeaderClick(object sender, MouseButtonEventArgs e)
        {
            _activeScopeIsGlobal = true;
            if (GlobalFieldListBox.SelectedIndex < 0 && _workingGlobalFields.Count > 0)
            {
                RefreshLists(selectGlobal: true, selectedIndex: 0);
            }
            else
            {
                RefreshLists(selectGlobal: true, selectedIndex: GlobalFieldListBox.SelectedIndex);
            }
        }

        private void OnLocalGroupHeaderClick(object sender, MouseButtonEventArgs e)
        {
            if (_template == null) return;
            _activeScopeIsGlobal = false;
            if (FieldListBox.SelectedIndex < 0 && _workingFields.Count > 0)
            {
                RefreshLists(selectGlobal: false, selectedIndex: 0);
            }
            else
            {
                RefreshLists(selectGlobal: false, selectedIndex: FieldListBox.SelectedIndex);
            }
        }

        private void OnGlobalFieldSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isBindingSelection) return;
            if (GlobalFieldListBox.SelectedIndex >= 0)
            {
                _isBindingSelection = true;
                try
                {
                    _activeScopeIsGlobal = true;
                    FieldListBox.SelectedIndex = -1;
                }
                finally
                {
                    _isBindingSelection = false;
                }
            }
            BindSelectedFieldToEditor();
        }

        private void OnFieldSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isBindingSelection) return;
            if (FieldListBox.SelectedIndex >= 0)
            {
                _isBindingSelection = true;
                try
                {
                    _activeScopeIsGlobal = false;
                    GlobalFieldListBox.SelectedIndex = -1;
                }
                finally
                {
                    _isBindingSelection = false;
                }
            }
            BindSelectedFieldToEditor();
        }

        private void OnNewFieldButtonClick(object sender, RoutedEventArgs e)
        {
            if (_activeScopeIsGlobal)
            {
                InvokeAddGlobalManualFieldForTest();
            }
            else
            {
                InvokeAddManualFieldForTest();
            }
        }

        private void OnNewGlobalButtonClick(object sender, RoutedEventArgs e)
        {
            _activeScopeIsGlobal = true;
            InvokeAddGlobalManualFieldForTest();
        }

        private void OnDuplicateFieldClick(object sender, RoutedEventArgs e) => InvokeDuplicateSelectedFieldForTest();

        internal void InvokeDuplicateSelectedFieldForTest()
        {
            var list = ActiveList;
            var idx = ActiveListBox.SelectedIndex;
            if (idx < 0 || idx >= list.Count) return;

            var src = list[idx];
            var copy = src.Clone();
            copy.Id = (_activeScopeIsGlobal ? "g_copy_" : "f_copy_") + Guid.NewGuid().ToString("N").Substring(0, 8);
            copy.DisplayName = string.IsNullOrWhiteSpace(src.DisplayName) ? "新数据源" : $"{src.DisplayName}_副本";
            if (copy.SourceType == FieldSourceType.ManualInput)
            {
                copy.SdkFieldName = copy.DisplayName;
            }
            list.Insert(idx + 1, copy);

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

            RefreshLists(_activeScopeIsGlobal, idx + 1);
        }

        private void OnMoveFieldUpClick(object sender, RoutedEventArgs e) => InvokeMoveSelectedFieldForTest(-1);
        private void OnMoveFieldDownClick(object sender, RoutedEventArgs e) => InvokeMoveSelectedFieldForTest(1);

        internal void InvokeMoveSelectedFieldForTest(int delta)
        {
            var list = ActiveList;
            var idx = ActiveListBox.SelectedIndex;
            var to = idx + delta;
            if (idx < 0 || idx >= list.Count || to < 0 || to >= list.Count) return;
            (list[idx], list[to]) = (list[to], list[idx]);
            RefreshLists(_activeScopeIsGlobal, to);
        }

        private void OnSwitchScopeClick(object sender, RoutedEventArgs e) => InvokeSwitchScopeForTest();

        internal bool InvokeSwitchScopeForTest()
        {
            if (_template == null) return false;
            var idx = ActiveListBox.SelectedIndex;
            var list = ActiveList;
            if (idx < 0 || idx >= list.Count) return false;

            var field = list[idx];
            var validation = ValidateWorkingField(field, _activeScopeIsGlobal);
            if (!validation.IsValid)
            {
                ShowValidationError($"切换作用域前请先修正当前字段规则：{validation.ErrorMessage}");
                return false;
            }

            if (!_activeScopeIsGlobal)
            {
                // Promote local field -> global data source
                var promoted = field.Clone();
                promoted.Id = "g_" + Guid.NewGuid().ToString("N").Substring(0, 10);
                promoted.DisplayName = EnsureUniqueName(_workingGlobalFields, promoted.DisplayName);
                if (promoted.SourceType == FieldSourceType.ManualInput)
                {
                    promoted.SdkFieldName = promoted.DisplayName;
                }

                _workingGlobalFields.Add(promoted);
                CopyEditorCaches(field.Id, promoted.Id);
                if (_runtimeState != null && _runtimeState.SerialProgressMap.TryGetValue(field.Id, out var localSerial))
                {
                    _workingGlobalRuntime.SerialProgressMap[promoted.Id] = localSerial.Clone();
                }

                _pendingSegmentRewrites.Add((ToGlobal: true, FromId: field.Id, ToId: promoted.Id, SnapshotName: promoted.DisplayName));
                _workingFields.RemoveAt(idx);
                RefreshLists(selectGlobal: true, selectedIndex: _workingGlobalFields.Count - 1);
                return true;
            }
            else
            {
                // Convert global data source -> current label local field
                var localCopy = field.Clone();
                localCopy.Id = "f_" + Guid.NewGuid().ToString("N").Substring(0, 10);
                localCopy.DisplayName = EnsureUniqueName(_workingFields, localCopy.DisplayName);
                if (localCopy.SourceType == FieldSourceType.ManualInput)
                {
                    localCopy.SdkFieldName = localCopy.DisplayName;
                }

                _workingFields.Add(localCopy);
                CopyEditorCaches(field.Id, localCopy.Id);
                _pendingSegmentRewrites.Add((ToGlobal: false, FromId: field.Id, ToId: localCopy.Id, SnapshotName: localCopy.DisplayName));
                RefreshLists(selectGlobal: false, selectedIndex: _workingFields.Count - 1);
                return true;
            }
        }

        private void CopyEditorCaches(string fromId, string toId)
        {
            if (_rawFixedLengthById.TryGetValue(fromId, out var rawLen)) _rawFixedLengthById[toId] = rawLen;
            if (_workingDefaultValuesById.TryGetValue(fromId, out var defVal)) _workingDefaultValuesById[toId] = defVal;
            if (_rawSerialDigitLengthById.TryGetValue(fromId, out var rawDigits)) _rawSerialDigitLengthById[toId] = rawDigits;
            if (_rawSerialInitialStartById.TryGetValue(fromId, out var rawInit)) _rawSerialInitialStartById[toId] = rawInit;
        }

        private static string EnsureUniqueName(List<TemplateField> targetList, string baseName)
        {
            var candidate = string.IsNullOrWhiteSpace(baseName) ? "数据源" : baseName.Trim();
            if (!targetList.Any(f => string.Equals((f.DisplayName ?? string.Empty).Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }

            for (var n = 2; n < 9999; n++)
            {
                var next = $"{candidate}_{n}";
                if (!targetList.Any(f => string.Equals((f.DisplayName ?? string.Empty).Trim(), next, StringComparison.OrdinalIgnoreCase)))
                {
                    return next;
                }
            }

            return candidate + "_" + Guid.NewGuid().ToString("N").Substring(0, 4);
        }

        private void OnExportGlobalClick(object sender, RoutedEventArgs e)
        {
            if (_workingGlobalFields.Count == 0)
            {
                ShowValidationError("当前没有可导出的全局数据源。");
                return;
            }

            var includeRuntime = false;
            if (!_suppressModalDialogs)
            {
                var ask = MessageBox.Show(
                    this,
                    "是否在导出文件中包含运行态（流水号当前进度与上次输入值）？\n\n选择「否」（推荐）：仅导出数据源定义，避免跨机分发导致重号。\n选择「是」：同时导出当前流水号进度与上次输入值。",
                    "导出全局数据源",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);
                if (ask == MessageBoxResult.Cancel) return;
                includeRuntime = ask == MessageBoxResult.Yes;
            }

            var sfd = new SaveFileDialog
            {
                Title = "导出全局数据源",
                Filter = "LabelCraft 全局数据源 (*.json)|*.json|所有文件 (*.*)|*.*",
                FileName = "labelcraft-global-data-sources.json"
            };
            if (sfd.ShowDialog(this) != true) return;

            try
            {
                if (!SaveWorkingGlobalToStore(out var err))
                {
                    ShowValidationError(err ?? "保存当前全局数据源失败，无法导出。");
                    return;
                }

                _globalStore.ExportToFileAsync(sfd.FileName, includeRuntimeState: includeRuntime, storePath: _globalStorePath)
                    .GetAwaiter().GetResult();

                if (!_suppressModalDialogs)
                {
                    MessageBox.Show(this, $"已成功导出 {_workingGlobalFields.Count} 项全局数据源。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (LabelCraftException ex)
            {
                ShowValidationError(ex.Message);
            }
            catch (Exception)
            {
                ShowValidationError("导出全局数据源失败，请检查目标路径权限。");
            }
        }

        private void OnImportGlobalClick(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "导入全局数据源",
                Filter = "LabelCraft 全局数据源 (*.json)|*.json|所有文件 (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != true) return;

            var options = new GlobalDataSourceImportOptions();
            if (!_suppressModalDialogs)
            {
                var conflictChoice = MessageBox.Show(
                    this,
                    "遇到同 ID 或同名的已有全局数据源时如何处理？\n\n选择「是」：覆盖已有项（默认保留本机流水号进度）。\n选择「否」：跳过已有项（仅导入新增项，推荐）。",
                    "导入冲突策略",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);
                if (conflictChoice == MessageBoxResult.Cancel) return;

                if (conflictChoice == MessageBoxResult.Yes)
                {
                    options.ConflictPolicy = GlobalDataSourceImportConflictPolicy.OverwriteExisting;
                    var progressChoice = MessageBox.Show(
                        this,
                        "若导入文件包含流水号进度，是否同时覆盖本机已有流水号进度？\n\n选择「否」（默认安全）：保护本机当前进度不变。\n选择「是」：使用导入包中的流水号进度覆盖。",
                        "流水号进度保护",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    options.OverwriteSerialProgress = progressChoice == MessageBoxResult.Yes;
                }
            }

            try
            {
                var res = ImportGlobalFromFileForTest(ofd.FileName, options);
                if (res != null && !_suppressModalDialogs)
                {
                    MessageBox.Show(
                        this,
                        $"导入完成：新增 {res.AddedCount} 项，更新 {res.UpdatedCount} 项，跳过 {res.SkippedCount} 项（流水号进度更新 {res.SerialProgressUpdatedCount} 项）。",
                        "导入成功",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (LabelCraftException ex)
            {
                ShowValidationError(ex.Message);
            }
        }

        internal GlobalDataSourceImportResult? ImportGlobalFromFileForTest(string filePath, GlobalDataSourceImportOptions? options = null)
        {
            if (!SaveWorkingGlobalToStore(out var err))
            {
                ShowValidationError(err ?? "当前全局数据源存在无效规则，请先修正后再导入。");
                return null;
            }

            var res = _globalStore.ImportFromFileAsync(filePath, options, _globalStorePath).GetAwaiter().GetResult();
            _workingGlobalFields.Clear();
            _workingGlobalFields.AddRange(FieldConfigurationService.CloneFields(res.Document.DataSources));
            _workingGlobalRuntime = GlobalDataSourceDocument.CloneRuntimeState(res.Document.RuntimeState);
            InitializeFieldCaches(_workingGlobalFields, _workingGlobalRuntime);
            RefreshLists(selectGlobal: true, selectedIndex: _workingGlobalFields.Count > 0 ? 0 : -1);
            return res;
        }

        private void BindSelectedFieldToEditor()
        {
            _isBindingSelection = true;
            try
            {
                var list = ActiveList;
                var idx = ActiveListBox.SelectedIndex;
                var hasSel = idx >= 0 && idx < list.Count;

                DeleteFieldBtn.IsEnabled = hasSel;
                DuplicateFieldBtn.IsEnabled = hasSel;
                MoveFieldUpBtn.IsEnabled = hasSel && idx > 0;
                MoveFieldDownBtn.IsEnabled = hasSel && idx < list.Count - 1;

                if (!hasSel)
                {
                    DetailRootPanel.Visibility = Visibility.Collapsed;
                    return;
                }

                DetailRootPanel.Visibility = Visibility.Visible;
                var field = list[idx];
                SelectedFieldHeaderText.Text = string.IsNullOrWhiteSpace(field.DisplayName) ? "数据源" : field.DisplayName;
                GlobalScopeBadge.Visibility = _activeScopeIsGlobal ? Visibility.Visible : Visibility.Collapsed;

                if (_template != null)
                {
                    SwitchScopeBtn.Visibility = Visibility.Visible;
                    SwitchScopeBtn.Content = LocalizationService.TranslateRuntimeText(_activeScopeIsGlobal ? "转为当前标签" : "提升为全局");
                }
                else
                {
                    SwitchScopeBtn.Visibility = Visibility.Collapsed;
                }

                if (_activeScopeIsGlobal)
                {
                    var globalRefCount = CountGlobalReferencesInTemplate(_template, field.Id);
                    ReferenceCountText.Text = globalRefCount > 0 ? $"当前标签引用 {globalRefCount} 处" : "当前标签未引用";
                }
                else if (_template != null)
                {
                    var refSummary = FieldConfigurationService.GetFieldReferenceSummary(_template, field.Id);
                    ReferenceCountText.Text = refSummary.DisplayText;
                }
                else
                {
                    ReferenceCountText.Text = "未被引用";
                }

                DisplayNameBox.Text = field.DisplayName ?? string.Empty;
                DescriptionBox.Text = field.Description ?? string.Empty;

                var isManual = field.SourceType == FieldSourceType.ManualInput;
                var isDateTime = field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime;
                var isSerial = field.SourceType == FieldSourceType.SerialNumber;

                CommonNamePanel.Visibility = Visibility.Visible;
                ManualConfigCard.Visibility = isManual ? Visibility.Visible : Visibility.Collapsed;
                DateTimeConfigCard.Visibility = isDateTime ? Visibility.Visible : Visibility.Collapsed;
                SerialConfigCard.Visibility = isSerial ? Visibility.Visible : Visibility.Collapsed;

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

                    GlobalSerialInfoBanner.Visibility = _activeScopeIsGlobal ? Visibility.Visible : Visibility.Collapsed;
                    if (_activeScopeIsGlobal)
                    {
                        if (_workingGlobalRuntime.SerialProgressMap.TryGetValue(field.Id, out var prog))
                        {
                            GlobalSerialProgressText.Text = $"全局流水号进度在本机跨标签共享（当前已占用末号：{prog.LastUsedNumber}），打印前原子落盘，队列失败不自动回退。";
                        }
                        else
                        {
                            GlobalSerialProgressText.Text = "全局流水号进度在本机跨标签共享（尚未打印使用），打印前原子落盘，队列失败不自动回退。";
                        }
                    }
                }
            }
            finally
            {
                _isBindingSelection = false;
            }

            UpdateLivePreviewAndValidation();
        }

        private static int CountGlobalReferencesInTemplate(LabelTemplate? template, string globalId)
        {
            if (template?.Elements == null || string.IsNullOrWhiteSpace(globalId)) return 0;
            var count = 0;
            foreach (var el in template.Elements)
            {
                var segments = SegmentValueResolver.GetSegments(el);
                if (segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg != null && seg.IsGlobalDataSourceReference &&
                        string.Equals(seg.Value, globalId, StringComparison.Ordinal))
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        private void OnEditorFieldChanged(object sender, RoutedEventArgs e)
        {
            if (_isBindingSelection) return;
            var list = ActiveList;
            var idx = ActiveListBox.SelectedIndex;
            if (idx < 0 || idx >= list.Count) return;

            var field = list[idx];
            if (ReferenceEquals(sender, DisplayNameBox))
            {
                var rawName = DisplayNameBox.Text ?? string.Empty;
                var upperName = rawName.ToUpperInvariant();
                if (!string.Equals(rawName, upperName, StringComparison.Ordinal))
                {
                    var caret = DisplayNameBox.CaretIndex;
                    _isBindingSelection = true;
                    try
                    {
                        DisplayNameBox.Text = upperName;
                        DisplayNameBox.CaretIndex = Math.Min(caret, upperName.Length);
                    }
                    finally { _isBindingSelection = false; }
                }

                field.DisplayName = upperName;
                SelectedFieldHeaderText.Text = string.IsNullOrWhiteSpace(field.DisplayName) ? "数据源" : field.DisplayName;
            }
            else if (ReferenceEquals(sender, DescriptionBox))
            {
                field.Description = DescriptionBox.Text;
            }

            if (field.SourceType == FieldSourceType.ManualInput)
            {
                if (ReferenceEquals(sender, DisplayNameBox))
                {
                    field.SdkFieldName = field.DisplayName.Trim();
                    _isBindingSelection = true;
                    try { SdkFieldNameBox.Text = field.SdkFieldName; }
                    finally { _isBindingSelection = false; }
                }
                else if (ReferenceEquals(sender, SdkFieldNameBox))
                {
                    field.SdkFieldName = (SdkFieldNameBox.Text ?? string.Empty).Trim();
                }

                var defVal = DefaultValueBox.Text ?? string.Empty;
                field.DefaultValue = defVal;
                _workingDefaultValuesById[field.Id] = defVal;
                _rawFixedLengthById[field.Id] = FixedLengthBox.Text ?? string.Empty;
                field.IsRequired = IsRequiredCheck.IsChecked == true;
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
                _rawSerialDigitLengthById[field.Id] = SerialDigitLengthBox.Text ?? string.Empty;
                _rawSerialInitialStartById[field.Id] = SerialInitialStartBox.Text ?? string.Empty;
            }

            if (ReferenceEquals(sender, DisplayNameBox) || ReferenceEquals(sender, DescriptionBox))
            {
                _isBindingSelection = true;
                try
                {
                    ActiveListBox.ItemsSource = null;
                    ActiveListBox.ItemsSource = list.Select(f => FormatFieldListItem(f, _activeScopeIsGlobal)).ToList();
                    ActiveListBox.SelectedIndex = idx;
                }
                finally
                {
                    _isBindingSelection = false;
                }
            }

            UpdateLivePreviewAndValidation();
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
            if (int.TryParse(SerialDigitLengthBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                SerialDigitLengthBox.Text = Math.Max(1, n - 1).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                SerialDigitLengthBox.Text = "4";
            }
        }

        private void OnSerialDigitIncClick(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(SerialDigitLengthBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                SerialDigitLengthBox.Text = Math.Min(18, n + 1).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                SerialDigitLengthBox.Text = "4";
            }
        }

        private FieldValidationResult ValidateWorkingField(TemplateField field, bool isGlobal)
        {
            FieldValidationResult result;
            if (field.SourceType == FieldSourceType.ManualInput)
            {
                var rawFixedLen = _rawFixedLengthById.TryGetValue(field.Id, out var fl) ? fl : string.Empty;
                result = FieldConfigurationService.ValidateManualFieldInput(
                    field.DisplayName,
                    field.SdkFieldName,
                    field.IsRequired,
                    rawFixedLen);
            }
            else if (field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime)
            {
                result = FieldConfigurationService.ValidateDateTimeFieldInput(
                    field.DisplayName,
                    field.SourceType,
                    field.DateTimeFormat,
                    _clock.Now);
            }
            else if (field.SourceType == FieldSourceType.SerialNumber)
            {
                var rawDigits = _rawSerialDigitLengthById.TryGetValue(field.Id, out var dl) ? dl : "4";
                var rawInit = _rawSerialInitialStartById.TryGetValue(field.Id, out var init) ? init : "1";
                var runtime = isGlobal ? _workingGlobalRuntime : _runtimeState;
                SerialProgress? progress = null;
                runtime?.SerialProgressMap?.TryGetValue(field.Id, out progress);
                result = FieldConfigurationService.ValidateSerialFieldInput(
                    field.DisplayName,
                    field.SerialRule?.Prefix,
                    field.SerialRule?.Suffix,
                    rawDigits,
                    rawInit,
                    progress,
                    field.SerialRule);
            }
            else
            {
                result = new FieldValidationResult(false, "未知的数据源类型。");
            }

            if (result.IsValid && isGlobal)
            {
                var trimmed = (field.DisplayName ?? string.Empty).Trim();
                var dup = _workingGlobalFields.Any(other =>
                    !string.Equals(other.Id, field.Id, StringComparison.Ordinal) &&
                    string.Equals((other.DisplayName ?? string.Empty).Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
                if (dup)
                {
                    return new FieldValidationResult(false, $"全局数据源名称「{trimmed}」重复（不区分大小写）。");
                }
            }

            return result;
        }

        private void UpdateLivePreviewAndValidation()
        {
            var list = ActiveList;
            var idx = ActiveListBox.SelectedIndex;
            if (idx < 0 || idx >= list.Count) return;

            var field = list[idx];
            var validation = ValidateWorkingField(field, _activeScopeIsGlobal);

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

        private void OnAddManualFieldClick(object sender, RoutedEventArgs e)
        {
            if (_activeScopeIsGlobal) InvokeAddGlobalManualFieldForTest();
            else InvokeAddManualFieldForTest();
        }

        private void OnAddSerialFieldClick(object sender, RoutedEventArgs e)
        {
            if (_activeScopeIsGlobal) InvokeAddGlobalSerialFieldForTest();
            else InvokeAddSerialFieldForTest();
        }

        private void OnAddDateFieldClick(object sender, RoutedEventArgs e)
        {
            if (_activeScopeIsGlobal) InvokeAddGlobalDateFieldForTest();
            else InvokeAddDateFieldForTest();
        }

        private void OnAddTimeFieldClick(object sender, RoutedEventArgs e)
        {
            if (_activeScopeIsGlobal) InvokeAddGlobalTimeFieldForTest();
            else InvokeAddTimeFieldForTest();
        }

        private void OnDeleteFieldClick(object sender, RoutedEventArgs e) => InvokeDeleteSelectedFieldForTest();

        private void OnApplyClick(object sender, RoutedEventArgs e)
        {
            if (TryApplyInternal())
            {
                DialogResult = true;
            }
        }

        internal void InvokeAddGlobalManualFieldForTest(string? name = null, string? defaultValue = null)
        {
            var num = _workingGlobalFields.Count(f => f.SourceType == FieldSourceType.ManualInput) + 1;
            var displayName = string.IsNullOrWhiteSpace(name) ? EnsureUniqueName(_workingGlobalFields, $"全局数据源{num}") : name!.Trim();
            var field = new TemplateField
            {
                Id = "g_manual_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = displayName,
                SourceType = FieldSourceType.ManualInput,
                IsRequired = false,
                FixedLength = null,
                SdkFieldName = displayName,
                DefaultValue = defaultValue ?? string.Empty
            };
            _workingGlobalFields.Add(field);
            _rawFixedLengthById[field.Id] = string.Empty;
            _workingDefaultValuesById[field.Id] = defaultValue ?? string.Empty;
            RefreshLists(selectGlobal: true, selectedIndex: _workingGlobalFields.Count - 1);
        }

        internal void InvokeAddGlobalDateFieldForTest(string? name = null, string? format = null)
        {
            var displayName = string.IsNullOrWhiteSpace(name) ? EnsureUniqueName(_workingGlobalFields, "全局日期") : name!.Trim();
            var field = new TemplateField
            {
                Id = "g_date_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = displayName,
                SourceType = FieldSourceType.CurrentDate,
                DateTimeFormat = format ?? "yyyyMMdd"
            };
            _workingGlobalFields.Add(field);
            RefreshLists(selectGlobal: true, selectedIndex: _workingGlobalFields.Count - 1);
        }

        internal void InvokeAddGlobalTimeFieldForTest(string? name = null, string? format = null)
        {
            var displayName = string.IsNullOrWhiteSpace(name) ? EnsureUniqueName(_workingGlobalFields, "全局时间") : name!.Trim();
            var field = new TemplateField
            {
                Id = "g_time_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = displayName,
                SourceType = FieldSourceType.CurrentTime,
                DateTimeFormat = format ?? "HH:mm:ss"
            };
            _workingGlobalFields.Add(field);
            RefreshLists(selectGlobal: true, selectedIndex: _workingGlobalFields.Count - 1);
        }

        internal void InvokeAddGlobalSerialFieldForTest(string? name = null)
        {
            var num = _workingGlobalFields.Count(f => f.SourceType == FieldSourceType.SerialNumber) + 1;
            var displayName = string.IsNullOrWhiteSpace(name)
                ? EnsureUniqueName(_workingGlobalFields, num == 1 ? "GLOBAL_SN" : $"GLOBAL_SN{num}")
                : name!.Trim();
            var field = new TemplateField
            {
                Id = "g_sn_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = displayName,
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule
                {
                    Prefix = string.Empty,
                    Suffix = string.Empty,
                    DigitLength = 4,
                    InitialStart = 1
                }
            };
            _workingGlobalFields.Add(field);
            _rawSerialDigitLengthById[field.Id] = "4";
            _rawSerialInitialStartById[field.Id] = "1";
            RefreshLists(selectGlobal: true, selectedIndex: _workingGlobalFields.Count - 1);
        }

        internal void InvokeAddManualFieldForTest()
        {
            if (_template == null)
            {
                InvokeAddGlobalManualFieldForTest();
                return;
            }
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
            RefreshLists(selectGlobal: false, selectedIndex: _workingFields.Count - 1);
        }

        internal void InvokeAddSerialFieldForTest()
        {
            if (_template == null)
            {
                InvokeAddGlobalSerialFieldForTest();
                return;
            }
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
            RefreshLists(selectGlobal: false, selectedIndex: _workingFields.Count - 1);
        }

        internal void InvokeAddDateFieldForTest()
        {
            if (_template == null)
            {
                InvokeAddGlobalDateFieldForTest();
                return;
            }
            var field = new TemplateField
            {
                Id = "f_date_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = "当前日期",
                SourceType = FieldSourceType.CurrentDate,
                DateTimeFormat = "yyyyMMdd"
            };
            _workingFields.Add(field);
            RefreshLists(selectGlobal: false, selectedIndex: _workingFields.Count - 1);
        }

        internal void InvokeAddTimeFieldForTest()
        {
            if (_template == null)
            {
                InvokeAddGlobalTimeFieldForTest();
                return;
            }
            var field = new TemplateField
            {
                Id = "f_time_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                DisplayName = "当前时间",
                SourceType = FieldSourceType.CurrentTime,
                DateTimeFormat = "HH:mm:ss"
            };
            _workingFields.Add(field);
            RefreshLists(selectGlobal: false, selectedIndex: _workingFields.Count - 1);
        }

        internal void InvokeDeleteSelectedFieldForTest()
        {
            var list = ActiveList;
            var idx = ActiveListBox.SelectedIndex;
            if (idx < 0 || idx >= list.Count) return;

            var field = list[idx];
            if (!_activeScopeIsGlobal && _template != null)
            {
                var refSummary = FieldConfigurationService.GetFieldReferenceSummary(_template, field.Id);
                if (refSummary.TotalCount > 0)
                {
                    ShowValidationError($"字段「{field.DisplayName}」{refSummary.DisplayText}，请先解除画布对象引用后再删除。");
                    return;
                }
            }
            else if (_activeScopeIsGlobal && _template != null)
            {
                var globalRefCount = CountGlobalReferencesInTemplate(_template, field.Id);
                if (globalRefCount > 0 && !_suppressModalDialogs)
                {
                    var confirm = MessageBox.Show(
                        this,
                        $"全局数据源「{field.DisplayName}」正被当前标签引用 {globalRefCount} 处（其他标签也可能引用它）。删除后引用它的标签将在打印前报错拦截，确定删除？",
                        "确认删除全局数据源",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (confirm != MessageBoxResult.Yes) return;
                }
            }

            list.RemoveAt(idx);
            _rawFixedLengthById.Remove(field.Id);
            _workingDefaultValuesById.Remove(field.Id);
            _rawSerialDigitLengthById.Remove(field.Id);
            _rawSerialInitialStartById.Remove(field.Id);
            RefreshLists(_activeScopeIsGlobal, Math.Min(idx, list.Count - 1));
        }

        internal bool TryApplyForTest() => TryApplyInternal();

        private bool NormalizeAndValidateList(List<TemplateField> list, bool isGlobal, out string? errorMessage)
        {
            errorMessage = null;
            for (var i = 0; i < list.Count; i++)
            {
                var field = list[i];
                var validation = ValidateWorkingField(field, isGlobal);
                if (!validation.IsValid)
                {
                    RefreshLists(isGlobal, i);
                    errorMessage = $"{(isGlobal ? "全局数据源" : "字段")}「{(string.IsNullOrWhiteSpace(field.DisplayName) ? $"第 {i + 1} 项" : field.DisplayName)}」：{validation.ErrorMessage}";
                    return false;
                }

                if (field.SourceType == FieldSourceType.ManualInput)
                {
                    field.DisplayName = field.DisplayName.Trim();
                    field.SdkFieldName = validation.NormalizedSdkFieldName;
                    field.FixedLength = validation.ParsedFixedLength;
                    if (_workingDefaultValuesById.TryGetValue(field.Id, out var defVal))
                    {
                        field.DefaultValue = defVal ?? string.Empty;
                    }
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

            return true;
        }

        private bool SaveWorkingGlobalToStore(out string? errorMessage)
        {
            if (!NormalizeAndValidateList(_workingGlobalFields, isGlobal: true, out errorMessage))
            {
                return false;
            }

            try
            {
                // Merge latest disk runtime state inside lock so concurrent prints do not lose global serial progress
                var saved = _globalStore.UpdateAsync(diskDoc =>
                {
                    var nextDoc = new GlobalDataSourceDocument
                    {
                        SchemaVersion = GlobalDataSourceDocument.CurrentSchemaVersion,
                        UpdatedAtUtc = DateTime.UtcNow,
                        DataSources = FieldConfigurationService.CloneFields(_workingGlobalFields),
                        RuntimeState = GlobalDataSourceDocument.CloneRuntimeState(diskDoc.RuntimeState)
                    };

                    // Preserve any newly promoted serial progress if disk has no entry yet
                    foreach (var kv in _workingGlobalRuntime.SerialProgressMap)
                    {
                        if (!nextDoc.RuntimeState.SerialProgressMap.ContainsKey(kv.Key))
                        {
                            nextDoc.RuntimeState.SerialProgressMap[kv.Key] = kv.Value.Clone();
                        }
                    }

                    return nextDoc;
                }, _globalStorePath).GetAwaiter().GetResult();

                ResultGlobalDocument = saved;
                _workingGlobalRuntime = GlobalDataSourceDocument.CloneRuntimeState(saved.RuntimeState);
                return true;
            }
            catch (LabelCraftException ex)
            {
                errorMessage = ex.Message;
                return false;
            }
            catch (Exception)
            {
                errorMessage = "保存全局数据源库失败，请检查文件访问权限。";
                return false;
            }
        }

        private bool TryApplyInternal()
        {
            LastValidationMessage = null;

            // Validate BOTH global and local lists BEFORE persisting global store to disk (R5 fix: no partial write on local validation failure)
            if (!NormalizeAndValidateList(_workingGlobalFields, isGlobal: true, out var globalValidateErr))
            {
                ShowValidationError(globalValidateErr ?? "全局数据源规则无效。");
                return false;
            }

            if (!NormalizeAndValidateList(_workingFields, isGlobal: false, out var localErr))
            {
                ShowValidationError(localErr ?? "字段规则无效。");
                return false;
            }

            if (!SaveWorkingGlobalToStore(out var globalErr))
            {
                ShowValidationError(globalErr ?? "全局数据源保存失败。");
                return false;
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
                MessageBox.Show(this, message, "数据源规则无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
