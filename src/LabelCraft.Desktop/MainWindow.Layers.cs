using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using SkiaSharp;

namespace LabelCraft.Desktop
{
    /// <summary>
    /// REQ-DES-12 / T2.23-b: Left 3-section collapsible dock, BarTender-style layer cards with debounced thumbnails,
    /// layer CRUD/reorder/properties, Move-to-Layer context menus, and single-step undo/redo integration.
    /// </summary>
    public partial class MainWindow
    {
        private enum LeftToolboxTab
        {
            DataSources = 0,
            Layers = 1,
            Elements = 2
        }

        private const string LayerDragDataFormat = "LabelCraft.LayerId";

        private string? _activeLayerId;
        private string? _copiedLayerId;
        private string? _copiedLayerScopeKey;
        private bool _isSyncingLayersList;
        private Point? _layerDragStartPoint;
        private string? _layerDragSourceId;
        private Border? _layerDragIndicatorBorder;
        private Thickness _layerDragIndicatorOriginalThickness;
        private Brush? _layerDragIndicatorOriginalBrush;
        private LeftToolboxTab _activeLeftToolboxTab = LeftToolboxTab.Elements;
        private CancellationTokenSource? _layerThumbDebounceCts;
        private readonly Dictionary<string, Image> _layerThumbImageControls = new Dictionary<string, Image>(StringComparer.Ordinal);

        internal string? ActiveLayerIdForTest => _activeLayerId;
        internal bool IsDataSourcesSectionCollapsedForTest => _activeLeftToolboxTab != LeftToolboxTab.DataSources;
        internal bool IsLayersSectionCollapsedForTest => _activeLeftToolboxTab != LeftToolboxTab.Layers;
        internal bool IsElementsSectionCollapsedForTest => _activeLeftToolboxTab != LeftToolboxTab.Elements;

        internal void ToggleDataSourcesSectionForTest() => SelectLeftToolboxTab(LeftToolboxTab.DataSources);
        internal void ToggleLayersSectionForTest() => SelectLeftToolboxTab(LeftToolboxTab.Layers);
        internal void ToggleElementsSectionForTest() => SelectLeftToolboxTab(LeftToolboxTab.Elements);
        internal void AddLayerForTest() => OnAddLayerClick(this, new RoutedEventArgs());
        internal void DuplicateActiveLayerForTest() => OnDuplicateLayerClick(this, new RoutedEventArgs());
        internal bool DuplicateLayerByIdForTest(string layerId) => DuplicateLayerById(layerId);
        internal bool DispatchLayerListShortcutForTest(Key key, ModifierKeys mods = ModifierKeys.None)
            => HandleWindowKeyShortcut(this, new RoutedEventArgs(), key, Key.None, mods, textFocused: false, layersListFocused: true);
        internal bool ReorderLayerByDragForTest(string sourceLayerId, string targetLayerId, bool insertBefore)
            => ExecuteDragReorderLayer(sourceLayerId, targetLayerId, insertBefore);
        internal void RefreshLayersContextMenuForTest() => OnLayersContextMenuOpened(this, new RoutedEventArgs());
        internal void RefreshElementsTreeForTest() => RefreshElementsTree();
        internal bool IsLayerContextDuplicateEnabledForTest => LayerCtxDuplicateItem?.IsEnabled == true;
        internal bool IsDuplicateLayerToolbarBtnEnabledForTest => DuplicateLayerBtn?.IsEnabled == true;
        internal bool AreAllLayerCardDuplicateButtonsEnabledForTest()
        {
            if (LayersListBox == null || LayersListBox.Items.Count == 0) return false;
            foreach (var obj in LayersListBox.Items)
            {
                if (obj is ListBoxItem item && item.Content is Border card && card.Child is Grid grid)
                {
                    var actions = grid.Children.OfType<StackPanel>().LastOrDefault();
                    var dupBtn = actions?.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Content, "❐"));
                    if (dupBtn == null || !dupBtn.IsEnabled) return false;
                }
            }
            return true;
        }
        internal void MoveActiveLayerUpForTest() => OnMoveLayerUpClick(this, new RoutedEventArgs());
        internal void MoveActiveLayerDownForTest() => OnMoveLayerDownClick(this, new RoutedEventArgs());

        internal bool DeleteLayerForTest(string layerId, DeleteLayerObjectsStrategy strategy, string? targetLayerId = null)
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            if (!LayerManagementService.CanDeleteLayer(_currentLoaded.Template)) return false;

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var ok = LayerManagementService.DeleteLayer(_currentLoaded.Template, layerId, strategy, targetLayerId);
            if (!ok) return false;
            EnsureValidActiveLayer();
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            return true;
        }

        internal bool ToggleLayerVisibilityForTest(string layerId)
            => ToggleLayerVisibility(layerId);

        internal bool ToggleLayerLockForTest(string layerId)
            => ToggleLayerLock(layerId);

        internal bool MoveElementsToLayerForTest(IEnumerable<string> elementIds, string targetLayerId)
            => ExecuteMoveElementsToLayer(elementIds, targetLayerId) > 0;

        internal void SetActiveLayerForTest(string layerId)
        {
            _activeLayerId = layerId;
            RefreshLayersPanel();
        }

        internal LayerPropertiesDialog? CreateLayerPropertiesDialogForTest(string? layerId = null)
        {
            if (!_isDesignMode || _currentLoaded == null) return null;
            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            var targetId = layerId ?? _activeLayerId ?? layers.FirstOrDefault()?.Id;
            var target = layers.FirstOrDefault(l => string.Equals(l.Id, targetId, StringComparison.Ordinal)) ?? layers.FirstOrDefault();
            if (target == null) return null;
            return new LayerPropertiesDialog(_currentLoaded.Template, target);
        }

        private void OnLeftTabDataSourcesClick(object sender, RoutedEventArgs e)
            => SelectLeftToolboxTab(LeftToolboxTab.DataSources);

        private void OnLeftTabLayersClick(object sender, RoutedEventArgs e)
            => SelectLeftToolboxTab(LeftToolboxTab.Layers);

        private void OnLeftTabElementsClick(object sender, RoutedEventArgs e)
            => SelectLeftToolboxTab(LeftToolboxTab.Elements);

        private void SelectLeftToolboxTab(LeftToolboxTab tab)
        {
            _activeLeftToolboxTab = tab;
            if (DataSourcesTabPanel == null || LayersTabPanel == null || ElementsTabPanel == null) return;

            DataSourcesTabPanel.Visibility = tab == LeftToolboxTab.DataSources ? Visibility.Visible : Visibility.Collapsed;
            LayersTabPanel.Visibility = tab == LeftToolboxTab.Layers ? Visibility.Visible : Visibility.Collapsed;
            ElementsTabPanel.Visibility = tab == LeftToolboxTab.Elements ? Visibility.Visible : Visibility.Collapsed;

            ApplyLeftTabButtonStyle(LeftTabDataSourcesBtn, LeftTabDataSourcesLabel, LeftTabDataSourcesCountText, tab == LeftToolboxTab.DataSources);
            ApplyLeftTabButtonStyle(LeftTabLayersBtn, LeftTabLayersLabel, LeftTabLayersCountText, tab == LeftToolboxTab.Layers);
            ApplyLeftTabButtonStyle(LeftTabElementsBtn, LeftTabElementsLabel, LeftTabElementsCountText, tab == LeftToolboxTab.Elements);
        }

        private static void ApplyLeftTabButtonStyle(Button? btn, TextBlock? label, TextBlock? countText, bool isActive)
        {
            if (btn == null) return;
            btn.Background = isActive
                ? new SolidColorBrush(Color.FromRgb(255, 255, 255))
                : Brushes.Transparent;
            btn.BorderBrush = isActive
                ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                : Brushes.Transparent;
            var fg = isActive
                ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                : new SolidColorBrush(Color.FromRgb(51, 65, 85));
            if (label != null)
            {
                label.Foreground = fg;
                label.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
            }
            if (countText != null)
            {
                countText.Foreground = isActive
                    ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                    : new SolidColorBrush(Color.FromRgb(100, 116, 139));
            }
        }

        private void UpdateLeftToolboxTabBadges()
        {
            if (LeftTabDataSourcesCountText != null)
            {
                var dsCount = _dataSourceListEntries.Count;
                LeftTabDataSourcesCountText.Text = dsCount > 0 ? $"({dsCount})" : string.Empty;
            }
            if (LeftTabLayersCountText != null)
            {
                var layerCount = _currentLoaded == null
                    ? 1
                    : TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template).Count;
                LeftTabLayersCountText.Text = $"({layerCount})";
            }
            if (LeftTabElementsCountText != null)
            {
                var elCount = _currentLoaded?.Template?.Elements?.Count ?? 0;
                LeftTabElementsCountText.Text = elCount > 0 ? $"({elCount})" : string.Empty;
            }
        }

        private void EnsureValidActiveLayer()
        {
            if (_currentLoaded == null)
            {
                _activeLayerId = null;
                return;
            }

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            if (layers.Count == 0)
            {
                _activeLayerId = null;
                return;
            }

            if (string.IsNullOrEmpty(_activeLayerId) ||
                !layers.Any(l => string.Equals(l.Id, _activeLayerId, StringComparison.Ordinal)))
            {
                // Default active layer is topmost layer
                _activeLayerId = layers[layers.Count - 1].Id;
            }
        }

        private void AssignActiveLayerIfExplicit(LabelElement element)
        {
            if (element == null || _currentLoaded == null) return;
            EnsureValidActiveLayer();

            // Keep LayerId null when template has not enabled multi-layer / explicit layers so default single-layer templates stay v1-v10 compatible.
            var explicitLayers = _currentLoaded.Template.Layers;
            if (explicitLayers != null && explicitLayers.Count > 0 && !string.IsNullOrEmpty(_activeLayerId))
            {
                if (explicitLayers.Count > 1 || TemplateLayerResolver.UsesLayerFeatures(_currentLoaded.Template))
                {
                    element.LayerId = _activeLayerId;
                }
            }
        }

        private void RefreshLayersPanel()
        {
            if (LayersListBox == null || _currentLoaded == null) return;

            EnsureValidActiveLayer();
            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);

            if (LayersCountBadgeText != null)
            {
                LayersCountBadgeText.Text = LocalizationService.TranslateRuntimeText($"{layers.Count} 层");
            }

            _isSyncingLayersList = true;
            _layerThumbImageControls.Clear();
            try
            {
                LayersListBox.Items.Clear();

                // Reverse order in UI: topmost layer (highest index) at top of the list (BarTender / PS convention)
                int selectedUiIndex = -1;
                for (int i = layers.Count - 1; i >= 0; i--)
                {
                    var layer = layers[i];
                    var isActive = string.Equals(layer.Id, _activeLayerId, StringComparison.Ordinal);
                    var card = BuildLayerCardItem(layer, isActive);
                    var item = new ListBoxItem
                    {
                        Tag = layer.Id,
                        Content = card,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 1, 0, 1),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    var uiIdx = LayersListBox.Items.Add(item);
                    if (isActive)
                    {
                        selectedUiIndex = uiIdx;
                    }
                }

                LayersListBox.SelectedIndex = selectedUiIndex;
            }
            finally
            {
                _isSyncingLayersList = false;
            }

            UpdateLayerToolbarButtonStates();
            UpdateLeftToolboxTabBadges();
            ScheduleDebouncedLayerThumbnails();
        }

        private Border BuildLayerCardItem(LabelLayer layer, bool isActive)
        {
            var card = new Border
            {
                Background = isActive
                    ? new SolidColorBrush(Color.FromRgb(232, 242, 255))
                    : new SolidColorBrush(Color.FromRgb(255, 255, 255)),
                BorderBrush = isActive
                    ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                    : new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(isActive ? 1.5 : 1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 6, 6, 5)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // BarTender-style larger thumbnail frame spanning both rows
            var thumbBorder = new Border
            {
                Width = 56,
                Height = 38,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(184, 195, 208)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var thumbImg = new Image
            {
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true
            };
            thumbBorder.Child = thumbImg;
            _layerThumbImageControls[layer.Id] = thumbImg;
            Grid.SetColumn(thumbBorder, 0);
            Grid.SetRow(thumbBorder, 0);
            Grid.SetRowSpan(thumbBorder, 2);

            // Top-right: Layer Name & Badges
            var infoStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top
            };
            var nameText = new TextBlock
            {
                Text = LocalizationService.TranslateRuntimeText(layer.Name),
                FontSize = 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = layer.IsVisible
                    ? new SolidColorBrush(Color.FromRgb(15, 23, 42))
                    : new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            infoStack.Children.Add(nameText);

            var badgePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            if (layer.PrintMode == LayerPrintMode.Never)
            {
                badgePanel.Children.Add(CreateLayerMiniBadge(LocalizationService.TranslateRuntimeText("预印"), Color.FromRgb(254, 243, 199), Color.FromRgb(180, 83, 9)));
            }
            else if (layer.PrintMode == LayerPrintMode.Conditional)
            {
                badgePanel.Children.Add(CreateLayerMiniBadge(LocalizationService.TranslateRuntimeText("条件"), Color.FromRgb(224, 242, 254), Color.FromRgb(3, 105, 161)));
            }
            if (layer.DesignOpacity < 0.999)
            {
                badgePanel.Children.Add(CreateLayerMiniBadge($"{Math.Round(layer.DesignOpacity * 100):0}%", Color.FromRgb(241, 245, 249), Color.FromRgb(71, 85, 105)));
            }
            if (badgePanel.Children.Count > 0)
            {
                infoStack.Children.Add(badgePanel);
            }
            Grid.SetColumn(infoStack, 1);
            Grid.SetRow(infoStack, 0);

            // Bottom-right: BarTender-style Visibility & Lock quick toggle buttons
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 4, 0, 0)
            };

            var visBtn = new Button
            {
                Content = layer.IsVisible ? "👁" : "◌",
                Width = 24,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 12,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = LocalizationService.TranslateRuntimeText(layer.IsVisible ? "点击在画布中隐藏该层（不影响打印）" : "点击在画布中显示该层"),
                Opacity = layer.IsVisible ? 1.0 : 0.5
            };
            var capturedLayerId = layer.Id;
            visBtn.Click += (_, e) =>
            {
                e.Handled = true;
                ToggleLayerVisibility(capturedLayerId);
            };

            var lockBtn = new Button
            {
                Content = layer.IsLocked ? "🔒" : "🔓",
                Width = 24,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 12,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = LocalizationService.TranslateRuntimeText(layer.IsLocked ? "点击解锁该层" : "点击锁定该层（禁止画布编辑）"),
                Opacity = layer.IsLocked ? 1.0 : 0.45
            };
            lockBtn.Click += (_, e) =>
            {
                e.Handled = true;
                ToggleLayerLock(capturedLayerId);
            };

            var dupBtn = new Button
            {
                Content = "❐",
                Width = 24,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 11.5,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                IsEnabled = _isDesignMode,
                ToolTip = LocalizationService.TranslateRuntimeText("复制该层 (Ctrl+J)"),
                Opacity = _isDesignMode ? 0.72 : 0.35
            };
            dupBtn.Click += (_, e) =>
            {
                e.Handled = true;
                DuplicateLayerById(capturedLayerId);
            };

            actions.Children.Add(dupBtn);
            actions.Children.Add(visBtn);
            actions.Children.Add(lockBtn);
            Grid.SetColumn(actions, 1);
            Grid.SetRow(actions, 1);

            grid.Children.Add(thumbBorder);
            grid.Children.Add(infoStack);
            grid.Children.Add(actions);
            card.Child = grid;
            return card;
        }

        private static Border CreateLayerMiniBadge(string text, Color bg, Color fg)
        {
            return new Border
            {
                Background = new SolidColorBrush(bg),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(0, 0, 3, 0),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(fg)
                }
            };
        }

        private void ScheduleDebouncedLayerThumbnails()
        {
            if (_currentLoaded == null || _layerThumbImageControls.Count == 0) return;

            _layerThumbDebounceCts?.Cancel();
            var cts = new CancellationTokenSource();
            _layerThumbDebounceCts = cts;

            var templateSnapshot = _currentLoaded.Template;
            var assetsSnapshot = _currentLoaded.Assets;
            var layers = TemplateLayerResolver.GetEffectiveLayers(templateSnapshot).ToList();
            var labelData = LastPreviewLabelDataForTest ?? new ExpandedLabelData();

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(80, cts.Token).ConfigureAwait(false);
                    var rendered = new List<(string LayerId, byte[] PngBytes)>(layers.Count);
                    foreach (var layer in layers)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        using var skBmp = _renderer.RenderSingleLayerThumbnail(templateSnapshot, layer.Id, labelData, assetsSnapshot, 44, 32);
                        using var img = SKImage.FromBitmap(skBmp);
                        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
                        if (data != null)
                        {
                            rendered.Add((layer.Id, data.ToArray()));
                        }
                    }

                    if (cts.IsCancellationRequested) return;

                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (cts.IsCancellationRequested) return;
                        foreach (var (layerId, pngBytes) in rendered)
                        {
                            if (!_layerThumbImageControls.TryGetValue(layerId, out var imgCtrl)) continue;
                            using var ms = new MemoryStream(pngBytes);
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();
                            imgCtrl.Source = bmp;
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    // Debounced
                }
                catch
                {
                    // Best-effort thumbnail generation
                }
            }, cts.Token);
        }

        private void UpdateLayerToolbarButtonStates()
        {
            if (AddLayerBtn == null) return;
            bool editable = _isDesignMode && _currentLoaded != null;
            var layers = _currentLoaded != null
                ? TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template)
                : Array.Empty<LabelLayer>();

            int activeIdx = -1;
            for (int i = 0; i < layers.Count; i++)
            {
                if (string.Equals(layers[i].Id, _activeLayerId, StringComparison.Ordinal))
                {
                    activeIdx = i;
                    break;
                }
            }

            AddLayerBtn.IsEnabled = editable;
            DuplicateLayerBtn.IsEnabled = editable && activeIdx >= 0;
            DeleteLayerBtn.IsEnabled = editable && layers.Count > 1 && activeIdx >= 0;
            MoveLayerUpBtn.IsEnabled = editable && activeIdx >= 0 && activeIdx < layers.Count - 1;
            MoveLayerDownBtn.IsEnabled = editable && activeIdx > 0;
            LayerPropsBtn.IsEnabled = editable && activeIdx >= 0;
        }

        private void OnLayersListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingLayersList || _currentLoaded == null) return;
            if (LayersListBox.SelectedItem is ListBoxItem item && item.Tag is string layerId)
            {
                _activeLayerId = layerId;
                RefreshLayersPanel();
            }
        }

        private void OnLayersListMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (LayersListBox != null && IsInsideButton(e.OriginalSource as DependencyObject, LayersListBox)) return;
            OpenActiveLayerPropertiesDialog();
            e.Handled = true;
        }

        private static ListBoxItem? FindAncestorListBoxItem(DependencyObject? source, DependencyObject stopAt)
        {
            var current = source;
            while (current != null && !ReferenceEquals(current, stopAt))
            {
                if (current is ListBoxItem item) return item;
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private static bool IsInsideButton(DependencyObject? source, DependencyObject stopAt)
        {
            var current = source;
            while (current != null && !ReferenceEquals(current, stopAt))
            {
                if (current is Button) return true;
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private void OnLayersListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _layerDragStartPoint = null;
            _layerDragSourceId = null;

            if (!_isDesignMode || _currentLoaded == null || LayersListBox == null) return;
            if (IsInsideButton(e.OriginalSource as DependencyObject, LayersListBox)) return;

            var item = FindAncestorListBoxItem(e.OriginalSource as DependencyObject, LayersListBox);
            if (item?.Tag is string layerId)
            {
                _layerDragStartPoint = e.GetPosition(LayersListBox);
                _layerDragSourceId = layerId;
            }
        }

        private void OnLayersListPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _layerDragStartPoint = null;
            _layerDragSourceId = null;
        }

        private void OnLayersListPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed ||
                !_layerDragStartPoint.HasValue ||
                string.IsNullOrEmpty(_layerDragSourceId) ||
                !_isDesignMode ||
                _currentLoaded == null ||
                LayersListBox == null)
            {
                return;
            }

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            if (layers.Count <= 1) return;

            var currentPos = e.GetPosition(LayersListBox);
            var dx = Math.Abs(currentPos.X - _layerDragStartPoint.Value.X);
            var dy = Math.Abs(currentPos.Y - _layerDragStartPoint.Value.Y);
            if (dx < SystemParameters.MinimumHorizontalDragDistance &&
                dy < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            var dragSourceId = _layerDragSourceId!;
            _layerDragStartPoint = null;
            _layerDragSourceId = null;

            try
            {
                var data = new DataObject(LayerDragDataFormat, dragSourceId);
                DragDrop.DoDragDrop(LayersListBox, data, DragDropEffects.Move);
            }
            finally
            {
                ClearLayerDragIndicator();
            }
        }

        private void OnLayersListDragOver(object sender, DragEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null || !e.Data.GetDataPresent(LayerDragDataFormat))
            {
                e.Effects = DragDropEffects.None;
                ClearLayerDragIndicator();
                e.Handled = true;
                return;
            }

            e.Effects = DragDropEffects.Move;
            e.Handled = true;

            if (LayersListBox == null) return;
            var targetItem = FindAncestorListBoxItem(e.OriginalSource as DependencyObject, LayersListBox);
            if (targetItem != null && targetItem.Content is Border cardBorder)
            {
                var pt = e.GetPosition(targetItem);
                bool insertBefore = pt.Y < targetItem.ActualHeight / 2.0;
                ShowLayerDragIndicator(cardBorder, insertBefore);
            }
            else if (LayersListBox.Items.Count > 0 &&
                     LayersListBox.Items[LayersListBox.Items.Count - 1] is ListBoxItem lastItem &&
                     lastItem.Content is Border lastBorder)
            {
                ShowLayerDragIndicator(lastBorder, insertBefore: false);
            }
            else
            {
                ClearLayerDragIndicator();
            }
        }

        private void OnLayersListDragLeave(object sender, DragEventArgs e)
        {
            ClearLayerDragIndicator();
        }

        private void OnLayersListDrop(object sender, DragEventArgs e)
        {
            ClearLayerDragIndicator();
            if (!_isDesignMode || _currentLoaded == null || LayersListBox == null) return;
            if (!e.Data.GetDataPresent(LayerDragDataFormat)) return;

            var sourceLayerId = e.Data.GetData(LayerDragDataFormat) as string;
            if (string.IsNullOrEmpty(sourceLayerId)) return;

            string? targetLayerId = null;
            bool insertBefore = false;

            var targetItem = FindAncestorListBoxItem(e.OriginalSource as DependencyObject, LayersListBox);
            if (targetItem?.Tag is string hitLayerId)
            {
                targetLayerId = hitLayerId;
                var pt = e.GetPosition(targetItem);
                insertBefore = pt.Y < targetItem.ActualHeight / 2.0;
            }
            else if (LayersListBox.Items.Count > 0 &&
                     LayersListBox.Items[LayersListBox.Items.Count - 1] is ListBoxItem lastItem &&
                     lastItem.Tag is string lastLayerId)
            {
                // Dropped on empty space below cards -> move to bottommost
                targetLayerId = lastLayerId;
                insertBefore = false;
            }

            if (!string.IsNullOrEmpty(targetLayerId))
            {
                ExecuteDragReorderLayer(sourceLayerId!, targetLayerId!, insertBefore);
            }
            e.Handled = true;
        }

        private void ShowLayerDragIndicator(Border border, bool insertBefore)
        {
            if (!ReferenceEquals(_layerDragIndicatorBorder, border))
            {
                ClearLayerDragIndicator();
                _layerDragIndicatorBorder = border;
                _layerDragIndicatorOriginalThickness = border.BorderThickness;
                _layerDragIndicatorOriginalBrush = border.BorderBrush;
            }

            border.BorderBrush = new SolidColorBrush(Color.FromRgb(0, 102, 204));
            border.BorderThickness = insertBefore
                ? new Thickness(1, 3, 1, 1)
                : new Thickness(1, 1, 1, 3);
        }

        private void ClearLayerDragIndicator()
        {
            if (_layerDragIndicatorBorder != null)
            {
                _layerDragIndicatorBorder.BorderThickness = _layerDragIndicatorOriginalThickness;
                _layerDragIndicatorBorder.BorderBrush = _layerDragIndicatorOriginalBrush;
                _layerDragIndicatorBorder = null;
                _layerDragIndicatorOriginalBrush = null;
            }
        }

        internal static int ComputeTargetModelIndexForUiDrop(int layerCount, int sourceUiIndex, int targetUiIndex, bool insertBefore)
        {
            if (layerCount <= 1 || sourceUiIndex < 0 || sourceUiIndex >= layerCount || targetUiIndex < 0 || targetUiIndex >= layerCount)
            {
                return -1;
            }

            int slot = insertBefore ? targetUiIndex : targetUiIndex + 1;
            int destUiIndex = slot > sourceUiIndex ? slot - 1 : slot;
            destUiIndex = Math.Max(0, Math.Min(layerCount - 1, destUiIndex));
            if (destUiIndex == sourceUiIndex)
            {
                return -1;
            }

            return (layerCount - 1) - destUiIndex;
        }

        private bool ExecuteDragReorderLayer(string sourceLayerId, string targetLayerId, bool insertBefore)
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || _isDragDrawing) return false;
            if (string.IsNullOrEmpty(sourceLayerId) || string.IsNullOrEmpty(targetLayerId)) return false;

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            if (layers.Count <= 1) return false;

            int sourceModelIndex = -1;
            int targetModelIndexRaw = -1;
            for (int i = 0; i < layers.Count; i++)
            {
                if (string.Equals(layers[i].Id, sourceLayerId, StringComparison.Ordinal)) sourceModelIndex = i;
                if (string.Equals(layers[i].Id, targetLayerId, StringComparison.Ordinal)) targetModelIndexRaw = i;
            }
            if (sourceModelIndex < 0 || targetModelIndexRaw < 0) return false;

            int sourceUiIndex = (layers.Count - 1) - sourceModelIndex;
            int targetUiIndex = (layers.Count - 1) - targetModelIndexRaw;
            int destModelIndex = ComputeTargetModelIndexForUiDrop(layers.Count, sourceUiIndex, targetUiIndex, insertBefore);
            if (destModelIndex < 0 || destModelIndex == sourceModelIndex) return false;

            var movedName = layers[sourceModelIndex].Name;
            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (!LayerManagementService.MoveLayerToIndex(_currentLoaded.Template, sourceLayerId, destModelIndex))
            {
                return false;
            }

            _activeLayerId = sourceLayerId;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已调整层「{movedName}」顺序";
            return true;
        }

        private void OnLayersListPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_currentLoaded == null || LayersListBox == null) return;
            var current = e.OriginalSource as DependencyObject;
            while (current != null && current != LayersListBox)
            {
                if (current is ListBoxItem item && item.Tag is string layerId)
                {
                    if (!string.Equals(_activeLayerId, layerId, StringComparison.Ordinal))
                    {
                        _activeLayerId = layerId;
                        RefreshLayersPanel();
                        (LayersListBox.SelectedItem as ListBoxItem)?.Focus();
                    }
                    else
                    {
                        item.Focus();
                    }
                    break;
                }
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
        }

        private void OnLayersContextMenuOpened(object sender, RoutedEventArgs e)
        {
            bool editable = _isDesignMode && _currentLoaded != null;
            var layers = _currentLoaded != null
                ? TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template)
                : Array.Empty<LabelLayer>();

            int activeIdx = -1;
            for (int i = 0; i < layers.Count; i++)
            {
                if (string.Equals(layers[i].Id, _activeLayerId, StringComparison.Ordinal))
                {
                    activeIdx = i;
                    break;
                }
            }

            if (LayerCtxDuplicateItem != null) LayerCtxDuplicateItem.IsEnabled = editable && activeIdx >= 0;
            if (LayerCtxAddItem != null) LayerCtxAddItem.IsEnabled = editable;
            if (LayerCtxMoveUpItem != null) LayerCtxMoveUpItem.IsEnabled = editable && activeIdx >= 0 && activeIdx < layers.Count - 1;
            if (LayerCtxMoveDownItem != null) LayerCtxMoveDownItem.IsEnabled = editable && activeIdx > 0;
            if (LayerCtxPropsItem != null) LayerCtxPropsItem.IsEnabled = editable && activeIdx >= 0;
            if (LayerCtxDeleteItem != null) LayerCtxDeleteItem.IsEnabled = editable && layers.Count > 1 && activeIdx >= 0;
        }

        private bool IsLayersListFocused()
        {
            if (LayersListBox == null || !LayersListBox.IsVisible) return false;
            var current = Keyboard.FocusedElement as DependencyObject;
            while (current != null)
            {
                if (ReferenceEquals(current, LayersListBox)) return true;
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private bool TryHandleDuplicateActiveLayerShortcut()
        {
            return DuplicateLayerById(_activeLayerId);
        }

        private string? GetCurrentLayerClipboardScopeKey()
        {
            if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
            {
                return "tab:" + _openTabs[_activeTabIndex].TabId.ToString("N");
            }
            if (_currentLoaded?.Template != null)
            {
                return "tpl:" + _currentLoaded.Template.TemplateId.ToString("N");
            }
            return null;
        }

        private bool TryCopyActiveLayerToClipboard()
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || _isDragDrawing) return false;
            EnsureValidActiveLayer();
            if (string.IsNullOrEmpty(_activeLayerId)) return false;

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            var active = layers.FirstOrDefault(l => string.Equals(l.Id, _activeLayerId, StringComparison.Ordinal));
            if (active == null) return false;

            _copiedLayerId = active.Id;
            _copiedLayerScopeKey = GetCurrentLayerClipboardScopeKey();
            StatusBarText.Text = $"已复制层「{active.Name}」，按 Ctrl+V 粘贴";
            return true;
        }

        private bool TryPasteCopiedLayer()
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || _isDragDrawing) return false;
            var currentScope = GetCurrentLayerClipboardScopeKey();
            if (string.IsNullOrEmpty(_copiedLayerId) ||
                string.IsNullOrEmpty(_copiedLayerScopeKey) ||
                !string.Equals(_copiedLayerScopeKey, currentScope, StringComparison.Ordinal))
            {
                _copiedLayerId = null;
                _copiedLayerScopeKey = null;
                return false;
            }

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            if (!layers.Any(l => string.Equals(l.Id, _copiedLayerId, StringComparison.Ordinal)))
            {
                _copiedLayerId = null;
                _copiedLayerScopeKey = null;
                return false;
            }

            return DuplicateLayerById(_copiedLayerId);
        }

        internal bool DuplicateLayerById(string? layerId)
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || _isDragDrawing) return false;
            EnsureValidActiveLayer();
            var targetId = string.IsNullOrEmpty(layerId) ? _activeLayerId : layerId;
            if (string.IsNullOrEmpty(targetId)) return false;

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            if (!layers.Any(l => string.Equals(l.Id, targetId, StringComparison.Ordinal)))
            {
                return false;
            }

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var copy = LayerManagementService.DuplicateLayer(_currentLoaded.Template, targetId!);
            _activeLayerId = copy.Id;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已复制层「{copy.Name}」";
            return true;
        }

        private void OnAddLayerClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var added = LayerManagementService.AddLayer(_currentLoaded.Template);
            _activeLayerId = added.Id;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已新建层「{added.Name}」";
        }

        private void OnDuplicateLayerClick(object sender, RoutedEventArgs e)
        {
            DuplicateLayerById(_activeLayerId);
        }

        private void OnDeleteLayerClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            EnsureValidActiveLayer();
            if (string.IsNullOrEmpty(_activeLayerId)) return;

            if (!LayerManagementService.CanDeleteLayer(_currentLoaded.Template))
            {
                StatusBarText.Text = "至少需要保留 1 个层，无法删除最后一层。";
                return;
            }

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            var targetLayer = layers.FirstOrDefault(l => string.Equals(l.Id, _activeLayerId, StringComparison.Ordinal));
            if (targetLayer == null) return;

            var count = LayerManagementService.CountElementsOnLayer(_currentLoaded.Template, targetLayer.Id);
            var strategy = DeleteLayerObjectsStrategy.DeleteObjects;
            string? migrateTargetId = null;

            if (count > 0 && !_suppressModalDialogs)
            {
                var otherLayer = layers.First(l => !string.Equals(l.Id, targetLayer.Id, StringComparison.Ordinal));
                var prompt = MessageBox.Show(
                    this,
                    $"层「{targetLayer.Name}」包含 {count} 个画布对象。\n\n" +
                    $"• 点击「是」：连同层内对象一并删除\n" +
                    $"• 点击「否」：将对象迁移至「{otherLayer.Name}」后删除该层\n" +
                    $"• 点击「取消」：取消删除",
                    "删除非空层",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (prompt == MessageBoxResult.Cancel) return;
                if (prompt == MessageBoxResult.No)
                {
                    strategy = DeleteLayerObjectsStrategy.MoveToTargetLayer;
                    migrateTargetId = otherLayer.Id;
                }
            }

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (LayerManagementService.DeleteLayer(_currentLoaded.Template, targetLayer.Id, strategy, migrateTargetId))
            {
                EnsureValidActiveLayer();
                RefreshElementsTree();
                RefreshLivePreview();
                UpdateUndoRedoButtonStates();
                RefreshTemplateTabsBar();
                StatusBarText.Text = $"已删除层「{targetLayer.Name}」";
            }
        }

        private void OnMoveLayerUpClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            EnsureValidActiveLayer();
            if (string.IsNullOrEmpty(_activeLayerId)) return;

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (LayerManagementService.MoveLayerUp(_currentLoaded.Template, _activeLayerId!))
            {
                RefreshElementsTree();
                RefreshLivePreview();
                UpdateUndoRedoButtonStates();
                RefreshTemplateTabsBar();
            }
        }

        private void OnMoveLayerDownClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            EnsureValidActiveLayer();
            if (string.IsNullOrEmpty(_activeLayerId)) return;

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (LayerManagementService.MoveLayerDown(_currentLoaded.Template, _activeLayerId!))
            {
                RefreshElementsTree();
                RefreshLivePreview();
                UpdateUndoRedoButtonStates();
                RefreshTemplateTabsBar();
            }
        }

        private void OnOpenLayerPropertiesClick(object sender, RoutedEventArgs e)
        {
            OpenActiveLayerPropertiesDialog();
        }

        private void OpenActiveLayerPropertiesDialog()
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            EnsureValidActiveLayer();
            var dlg = CreateLayerPropertiesDialogForTest(_activeLayerId);
            if (dlg == null) return;

            if (!_suppressModalDialogs)
            {
                dlg.Owner = this;
                if (dlg.ShowDialog() == true)
                {
                    ApplyLayerPropertiesEdit(dlg.ResultLayer);
                }
            }
        }

        internal bool ApplyLayerPropertiesEdit(LabelLayer updatedLayer)
        {
            if (!_isDesignMode || _currentLoaded == null || updatedLayer == null) return false;
            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var layers = LayerManagementService.EnsureExplicitLayers(_currentLoaded.Template);
            var idx = layers.FindIndex(l => string.Equals(l.Id, updatedLayer.Id, StringComparison.Ordinal));
            if (idx < 0) return false;

            layers[idx] = updatedLayer.Clone();
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已更新层「{updatedLayer.Name}」属性";
            return true;
        }

        private bool ToggleLayerVisibility(string layerId)
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (!LayerManagementService.ToggleVisibility(_currentLoaded.Template, layerId)) return false;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            return true;
        }

        private bool ToggleLayerLock(string layerId)
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (!LayerManagementService.ToggleLock(_currentLoaded.Template, layerId)) return false;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            return true;
        }

        private int ExecuteMoveElementsToLayer(IEnumerable<string> elementIds, string targetLayerId)
        {
            if (!_isDesignMode || _currentLoaded == null) return 0;
            var ids = elementIds.ToList();
            if (ids.Count == 0) return 0;

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            var targetLayer = layers.FirstOrDefault(l => string.Equals(l.Id, targetLayerId, StringComparison.Ordinal));
            if (targetLayer == null) return 0;
            if (targetLayer.IsLocked)
            {
                StatusBarText.Text = $"目标层「{targetLayer.Name}」已锁定，无法移入对象";
                return 0;
            }

            var layerById = layers.ToDictionary(l => l.Id, StringComparer.Ordinal);
            var bottomLayerId = layers[0].Id;
            var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
            int movableUnlockedCount = 0;
            bool blockedBySourceLock = false;
            foreach (var el in _currentLoaded.Template.Elements)
            {
                if (el == null || !idSet.Contains(el.Id)) continue;
                var effectiveSourceId = string.IsNullOrEmpty(el.LayerId) ? bottomLayerId : el.LayerId!;
                if (layerById.TryGetValue(effectiveSourceId, out var srcLayer) && srcLayer.IsLocked)
                {
                    blockedBySourceLock = true;
                    continue;
                }
                if (!string.Equals(effectiveSourceId, targetLayerId, StringComparison.Ordinal))
                {
                    movableUnlockedCount++;
                }
            }

            if (movableUnlockedCount == 0)
            {
                if (blockedBySourceLock)
                {
                    StatusBarText.Text = "所选对象所在层已锁定，无法跨层移动";
                }
                return 0;
            }

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            if (!LayerManagementService.MoveElementsToLayer(_currentLoaded.Template, ids, targetLayerId))
            {
                return 0;
            }

            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            return movableUnlockedCount;
        }

        private void PopulateMoveToLayerContextMenus()
        {
            var hasSelection = _isDesignMode && _currentLoaded != null && GetSelectedElementIndices().Count > 0;
            PopulateSingleMoveToLayerMenu(TreeMoveToLayerMenuItem, hasSelection);
            PopulateSingleMoveToLayerMenu(CanvasMoveToLayerMenuItem, hasSelection);
        }

        private void PopulateSingleMoveToLayerMenu(MenuItem? parentMenu, bool hasSelection)
        {
            if (parentMenu == null) return;
            parentMenu.Items.Clear();
            parentMenu.IsEnabled = false;
            if (!hasSelection || _currentLoaded == null) return;

            var layers = TemplateLayerResolver.GetEffectiveLayers(_currentLoaded.Template);
            var layerById = layers.ToDictionary(l => l.Id, StringComparer.Ordinal);
            var bottomLayerId = layers[0].Id;

            var selectedElements = GetSelectedElementIndices()
                .Where(i => i >= 0 && i < _currentLoaded.Template.Elements.Count)
                .Select(i => _currentLoaded.Template.Elements[i])
                .ToList();
            var hasUnlockedSelected = selectedElements.Any(el =>
            {
                var srcId = string.IsNullOrEmpty(el.LayerId) ? bottomLayerId : el.LayerId!;
                return !layerById.TryGetValue(srcId, out var srcLayer) || !srcLayer.IsLocked;
            });
            if (!hasUnlockedSelected)
            {
                return;
            }

            parentMenu.IsEnabled = true;
            var selectedIds = selectedElements.Select(e => e.Id).ToList();

            // Display topmost layer first to match the Layers panel
            for (int i = layers.Count - 1; i >= 0; i--)
            {
                var layer = layers[i];
                var capturedLayerId = layer.Id;
                var mi = new MenuItem
                {
                    Header = LocalizationService.TranslateRuntimeText(layer.Name) + (layer.IsLocked ? LocalizationService.TranslateRuntimeText(" (已锁定)") : string.Empty),
                    IsEnabled = !layer.IsLocked
                };
                mi.Click += (_, __) =>
                {
                    var movedCount = ExecuteMoveElementsToLayer(selectedIds, capturedLayerId);
                    if (movedCount > 0)
                    {
                        StatusBarText.Text = $"已将 {movedCount} 个元素移动到层「{layer.Name}」";
                    }
                };
                parentMenu.Items.Add(mi);
            }
        }
    }
}
