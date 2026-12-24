using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;

namespace LabelCraft.Desktop.Views
{
    public partial class LayerPropertiesDialog : Window
    {
        private readonly LabelTemplate _template;
        private readonly LabelLayer _workingLayer;
        private readonly List<string> _availableSourceNames;
        private readonly List<RuleRowControls> _ruleRows = new List<RuleRowControls>();

        public LabelLayer ResultLayer { get; private set; }

        private sealed class RuleRowControls
        {
            public Border Container { get; set; } = null!;
            public ComboBox SourceCombo { get; set; } = null!;
            public ComboBox OperatorCombo { get; set; } = null!;
            public TextBox ValueBox { get; set; } = null!;
            public CheckBox IgnoreCaseCheck { get; set; } = null!;
        }

        private static readonly (LayerConditionOperator Op, string Label)[] OperatorItems =
        {
            (LayerConditionOperator.Equals, "等于 (=)"),
            (LayerConditionOperator.NotEquals, "不等于 (≠)"),
            (LayerConditionOperator.Contains, "包含"),
            (LayerConditionOperator.NotContains, "不包含"),
            (LayerConditionOperator.IsEmpty, "为空"),
            (LayerConditionOperator.IsNotEmpty, "不为空"),
            (LayerConditionOperator.GreaterThan, "大于 (>)"),
            (LayerConditionOperator.GreaterThanOrEqual, "大于等于 (≥)"),
            (LayerConditionOperator.LessThan, "小于 (<)"),
            (LayerConditionOperator.LessThanOrEqual, "小于等于 (≤)")
        };

        public LayerPropertiesDialog(LabelTemplate template, LabelLayer layer)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _workingLayer = (layer ?? throw new ArgumentNullException(nameof(layer))).Clone();
            ResultLayer = _workingLayer;

            _availableSourceNames = BuildAvailableSourceNames(template);
            NoFieldsHintText.Visibility = _availableSourceNames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            LoadFromWorkingLayer();
        }

        private static List<string> BuildAvailableSourceNames(LabelTemplate template)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (template.Fields != null)
            {
                foreach (var f in template.Fields)
                {
                    if (f == null) continue;
                    var name = !string.IsNullOrWhiteSpace(f.DisplayName)
                        ? f.DisplayName.Trim()
                        : (!string.IsNullOrWhiteSpace(f.SdkFieldName) ? f.SdkFieldName!.Trim() : f.Id);
                    if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                    {
                        names.Add(name);
                    }
                }
            }
            return names;
        }

        private void LoadFromWorkingLayer()
        {
            var isImplicitDefaultLayer =
                (_template.Layers == null || _template.Layers.Count == 0) &&
                string.Equals(_workingLayer.Id, LabelLayer.DefaultLayerId, StringComparison.Ordinal);
            LayerNameBox.Text = isImplicitDefaultLayer
                ? LocalizationService.TranslateRuntimeText(_workingLayer.Name ?? string.Empty)
                : (_workingLayer.Name ?? string.Empty);
            LayerNotesBox.Text = _workingLayer.Notes ?? string.Empty;
            LayerVisibleCheck.IsChecked = _workingLayer.IsVisible;
            LayerLockedCheck.IsChecked = _workingLayer.IsLocked;

            var opacityPct = Math.Round(Math.Max(0.1, Math.Min(1.0, _workingLayer.DesignOpacity)) * 100.0);
            LayerOpacitySlider.Value = opacityPct;
            LayerOpacityValueText.Text = $"{opacityPct:0}%";

            switch (_workingLayer.PrintMode)
            {
                case LayerPrintMode.Never:
                    PrintNeverRadio.IsChecked = true;
                    break;
                case LayerPrintMode.Conditional:
                    PrintConditionalRadio.IsChecked = true;
                    break;
                default:
                    PrintAlwaysRadio.IsChecked = true;
                    break;
            }

            var group = _workingLayer.PrintWhen;
            LogicalOpCombo.SelectedIndex = group?.LogicalOperator == LayerConditionLogicalOperator.Or ? 1 : 0;

            ConditionRulesPanel.Children.Clear();
            _ruleRows.Clear();

            if (group?.Rules != null && group.Rules.Count > 0)
            {
                foreach (var rule in group.Rules)
                {
                    if (rule != null)
                    {
                        AddRuleRow(rule);
                    }
                }
            }
            else if (_workingLayer.PrintMode == LayerPrintMode.Conditional)
            {
                AddRuleRow(new LayerConditionRule
                {
                    SourceName = _availableSourceNames.FirstOrDefault() ?? string.Empty,
                    Operator = LayerConditionOperator.Equals,
                    CompareValue = string.Empty
                });
            }

            UpdateConditionalPanelState();
        }

        private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LayerOpacityValueText != null)
            {
                LayerOpacityValueText.Text = $"{Math.Round(e.NewValue):0}%";
            }
        }

        private void OnPrintModeRadioChanged(object sender, RoutedEventArgs e)
        {
            if (ConditionalRulesCard == null) return;
            if (PrintConditionalRadio.IsChecked == true && _ruleRows.Count == 0)
            {
                AddRuleRow(new LayerConditionRule
                {
                    SourceName = _availableSourceNames.FirstOrDefault() ?? string.Empty,
                    Operator = LayerConditionOperator.Equals,
                    CompareValue = string.Empty
                });
            }
            UpdateConditionalPanelState();
        }

        private void UpdateConditionalPanelState()
        {
            if (ConditionalRulesCard == null) return;
            bool isConditional = PrintConditionalRadio.IsChecked == true;
            ConditionalRulesCard.IsEnabled = isConditional;
            ConditionalRulesCard.Opacity = isConditional ? 1.0 : 0.55;
        }

        private void OnAddConditionRuleClick(object sender, RoutedEventArgs e)
        {
            AddRuleRow(new LayerConditionRule
            {
                SourceName = _availableSourceNames.FirstOrDefault() ?? string.Empty,
                Operator = LayerConditionOperator.Equals,
                CompareValue = string.Empty
            });
        }

        private static bool OperatorNeedsCompareValue(LayerConditionOperator op)
        {
            return op != LayerConditionOperator.IsEmpty && op != LayerConditionOperator.IsNotEmpty;
        }

        private static bool IsEmptyConditionRow(RuleRowControls row)
        {
            var op = GetSelectedOperator(row.OperatorCombo);
            return OperatorNeedsCompareValue(op) && string.IsNullOrWhiteSpace(row.ValueBox.Text);
        }

        private static bool IsDescendantOf(DependencyObject? child, DependencyObject ancestor)
        {
            var current = child;
            int guard = 0;
            while (current != null && guard++ < 64)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }

                var visualParent = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : null;
                var next = visualParent ?? LogicalTreeHelper.GetParent(current);
                if (next == null)
                {
                    if (current is ContextMenu contextMenu)
                    {
                        next = contextMenu.PlacementTarget;
                    }
                    else if (current is System.Windows.Controls.Primitives.Popup popup)
                    {
                        next = popup.PlacementTarget;
                    }
                }

                current = next;
            }

            return false;
        }

        private void RemoveRuleRow(RuleRowControls row)
        {
            if (_ruleRows.Remove(row))
            {
                ConditionRulesPanel.Children.Remove(row.Container);
            }
        }

        private void RemoveEmptyRuleRows()
        {
            for (int i = _ruleRows.Count - 1; i >= 0; i--)
            {
                if (IsEmptyConditionRow(_ruleRows[i]))
                {
                    RemoveRuleRow(_ruleRows[i]);
                }
            }
        }

        private void AddRuleRow(LayerConditionRule rule)
        {
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sourceCombo = new ComboBox
            {
                IsEditable = false,
                Height = 26,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            int selectedSourceIdx = -1;
            var initialSource = (rule.SourceName ?? string.Empty).Trim();
            for (int i = 0; i < _availableSourceNames.Count; i++)
            {
                var name = _availableSourceNames[i];
                sourceCombo.Items.Add(name);
                if (selectedSourceIdx < 0 && !string.IsNullOrEmpty(initialSource) &&
                    string.Equals(name, initialSource, StringComparison.OrdinalIgnoreCase))
                {
                    selectedSourceIdx = i;
                }
            }
            if (selectedSourceIdx < 0 && !string.IsNullOrEmpty(initialSource))
            {
                sourceCombo.Items.Add(initialSource);
                selectedSourceIdx = sourceCombo.Items.Count - 1;
            }
            else if (selectedSourceIdx < 0 && sourceCombo.Items.Count > 0)
            {
                selectedSourceIdx = 0;
            }
            if (selectedSourceIdx >= 0)
            {
                sourceCombo.SelectedIndex = selectedSourceIdx;
            }
            Grid.SetColumn(sourceCombo, 0);

            var opCombo = new ComboBox
            {
                Height = 26,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            int selectedOpIdx = 0;
            for (int i = 0; i < OperatorItems.Length; i++)
            {
                opCombo.Items.Add(new ComboBoxItem { Content = LocalizationService.TranslateRuntimeText(OperatorItems[i].Label), Tag = OperatorItems[i].Op });
                if (OperatorItems[i].Op == rule.Operator)
                {
                    selectedOpIdx = i;
                }
            }
            opCombo.SelectedIndex = selectedOpIdx;
            Grid.SetColumn(opCombo, 1);

            var valBox = new TextBox
            {
                Height = 26,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(5, 2, 5, 2),
                Text = rule.CompareValue ?? string.Empty
            };
            Grid.SetColumn(valBox, 2);

            var ignoreCaseCheck = new CheckBox
            {
                Content = LocalizationService.TranslateRuntimeText("忽略大小写"),
                IsChecked = rule.IgnoreCase,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11
            };
            Grid.SetColumn(ignoreCaseCheck, 3);

            var removeBtn = new Button
            {
                Content = "✕",
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                ToolTip = LocalizationService.TranslateRuntimeText("删除此规则"),
                Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38)),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            Grid.SetColumn(removeBtn, 4);

            var rowControls = new RuleRowControls
            {
                Container = border,
                SourceCombo = sourceCombo,
                OperatorCombo = opCombo,
                ValueBox = valBox,
                IgnoreCaseCheck = ignoreCaseCheck
            };

            void SyncValueBoxEnabled()
            {
                var op = GetSelectedOperator(opCombo);
                bool needsValue = OperatorNeedsCompareValue(op);
                valBox.IsEnabled = needsValue;
                ignoreCaseCheck.IsEnabled = needsValue && !TemplateLayerResolver.IsNumericOperator(op);
            }

            void TryAutoRemoveIfEmpty(DependencyObject? newFocus = null)
            {
                if (IsVisible && !IsActive)
                {
                    return;
                }

                if (sourceCombo.IsDropDownOpen || opCombo.IsDropDownOpen)
                {
                    return;
                }

                var targetFocus = newFocus ?? (Keyboard.FocusedElement as DependencyObject);
                if (targetFocus != null && IsDescendantOf(targetFocus, border))
                {
                    return;
                }

                if ((targetFocus == null || ReferenceEquals(targetFocus, this)) &&
                    IsDescendantOf(System.Windows.Input.FocusManager.GetFocusedElement(this) as DependencyObject, border))
                {
                    return;
                }

                if (IsEmptyConditionRow(rowControls))
                {
                    RemoveRuleRow(rowControls);
                }
            }

            opCombo.SelectionChanged += (_, __) => SyncValueBoxEnabled();
            SyncValueBoxEnabled();

            border.LostKeyboardFocus += (_, e) => TryAutoRemoveIfEmpty(e.NewFocus as DependencyObject);
            border.IsKeyboardFocusWithinChanged += (_, e) =>
            {
                if (e.NewValue is false)
                {
                    TryAutoRemoveIfEmpty();
                }
            };
            valBox.ContextMenuClosing += (_, __) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!border.IsKeyboardFocusWithin)
                    {
                        TryAutoRemoveIfEmpty();
                    }
                }), System.Windows.Threading.DispatcherPriority.Input);
            };
            sourceCombo.DropDownClosed += (_, __) =>
            {
                if (!border.IsKeyboardFocusWithin)
                {
                    TryAutoRemoveIfEmpty();
                }
            };
            opCombo.DropDownClosed += (_, __) =>
            {
                if (!border.IsKeyboardFocusWithin)
                {
                    TryAutoRemoveIfEmpty();
                }
            };

            removeBtn.Click += (_, __) => RemoveRuleRow(rowControls);

            grid.Children.Add(sourceCombo);
            grid.Children.Add(opCombo);
            grid.Children.Add(valBox);
            grid.Children.Add(ignoreCaseCheck);
            grid.Children.Add(removeBtn);

            border.Child = grid;
            _ruleRows.Add(rowControls);
            ConditionRulesPanel.Children.Add(border);
        }

        private static LayerConditionOperator GetSelectedOperator(ComboBox opCombo)
        {
            if (opCombo.SelectedItem is ComboBoxItem item && item.Tag is LayerConditionOperator op)
            {
                return op;
            }
            return LayerConditionOperator.Equals;
        }

        public bool TryBuildAndValidateResult(out string? errorMessage)
        {
            errorMessage = null;
            var name = (LayerNameBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                errorMessage = "层名称不能为空。";
                return false;
            }

            var printMode = LayerPrintMode.Always;
            if (PrintNeverRadio.IsChecked == true) printMode = LayerPrintMode.Never;
            else if (PrintConditionalRadio.IsChecked == true) printMode = LayerPrintMode.Conditional;

            LayerConditionGroup? printWhen = null;
            if (printMode == LayerPrintMode.Conditional)
            {
                RemoveEmptyRuleRows();

                if (_ruleRows.Count == 0)
                {
                    errorMessage = "条件打印模式至少需要一条有效规则。";
                    return false;
                }

                printWhen = new LayerConditionGroup
                {
                    LogicalOperator = LogicalOpCombo.SelectedIndex == 1
                        ? LayerConditionLogicalOperator.Or
                        : LayerConditionLogicalOperator.And,
                    Rules = new List<LayerConditionRule>()
                };

                for (int i = 0; i < _ruleRows.Count; i++)
                {
                    var row = _ruleRows[i];
                    var srcName = (row.SourceCombo.SelectedItem as string ?? row.SourceCombo.Text ?? string.Empty).Trim();
                    var op = GetSelectedOperator(row.OperatorCombo);
                    var cmpVal = row.ValueBox.Text ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(srcName))
                    {
                        errorMessage = $"第 {i + 1} 条规则缺少数据源名称。";
                        return false;
                    }

                    if (TemplateLayerResolver.FindMatchingField(_template.Fields, srcName) == null)
                    {
                        errorMessage = $"第 {i + 1} 条规则引用的数据源「{srcName}」不存在。";
                        return false;
                    }

                    if (TemplateLayerResolver.IsNumericOperator(op) && !TemplateLayerResolver.TryParseFiniteNumber(cmpVal, out _))
                    {
                        errorMessage = $"第 {i + 1} 条规则使用数值比较，比较值必须为有效数字。";
                        return false;
                    }

                    printWhen.Rules.Add(new LayerConditionRule
                    {
                        SourceName = srcName,
                        Operator = op,
                        CompareValue = (op == LayerConditionOperator.IsEmpty || op == LayerConditionOperator.IsNotEmpty) ? null : cmpVal,
                        IgnoreCase = row.IgnoreCaseCheck.IsChecked == true
                    });
                }
            }

            _workingLayer.Name = name;
            _workingLayer.Notes = string.IsNullOrWhiteSpace(LayerNotesBox.Text) ? null : LayerNotesBox.Text.Trim();
            _workingLayer.IsVisible = LayerVisibleCheck.IsChecked == true;
            _workingLayer.IsLocked = LayerLockedCheck.IsChecked == true;
            _workingLayer.DesignOpacity = Math.Round(Math.Max(10.0, Math.Min(100.0, LayerOpacitySlider.Value)) / 100.0, 2);
            _workingLayer.PrintMode = printMode;
            _workingLayer.PrintWhen = printWhen;

            ResultLayer = _workingLayer.Clone();
            return true;
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            if (!TryBuildAndValidateResult(out var error))
            {
                ValidationErrorText.Text = error;
                ValidationErrorText.Visibility = Visibility.Visible;
                return;
            }

            ValidationErrorText.Visibility = Visibility.Collapsed;
            DialogResult = true;
            Close();
        }
    }
}
