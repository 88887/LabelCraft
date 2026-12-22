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
using AutoLabel.Core.Batch;
using AutoLabel.Core.Models;
using AutoLabel.Desktop.Services;
using AutoLabel.Desktop.Views;
using SkiaSharp;

namespace AutoLabel.Desktop
{
    /// <summary>
    /// REQ-DES-12 / T2.23-b: Left 3-section collapsible dock, BarTender-style layer cards with debounced thumbnails,
    /// layer CRUD/reorder/properties, Move-to-Layer context menus, and single-step undo/redo integration.
    /// </summary>
    public partial class MainWindow
    {
        private string? _activeLayerId;
        private bool _isSyncingLayersList;
        private bool _isDataSourcesCollapsed;
        private bool _isLayersCollapsed;
        private bool _isElementsCollapsed;
        private GridLength _savedDataSourcesHeight = new GridLength(0.9, GridUnitType.Star);
        private GridLength _savedLayersHeight = new GridLength(1.05, GridUnitType.Star);
        private GridLength _savedElementsHeight = new GridLength(1.15, GridUnitType.Star);
        private CancellationTokenSource? _layerThumbDebounceCts;
        private readonly Dictionary<string, Image> _layerThumbImageControls = new Dictionary<string, Image>(StringComparer.Ordinal);

        internal string? ActiveLayerIdForTest => _activeLayerId;
        internal bool IsDataSourcesSectionCollapsedForTest => _isDataSourcesCollapsed;
        internal bool IsLayersSectionCollapsedForTest => _isLayersCollapsed;
        internal bool IsElementsSectionCollapsedForTest => _isElementsCollapsed;

        internal void ToggleDataSourcesSectionForTest() => OnToggleDataSourcesSectionClick(this, new RoutedEventArgs());
        internal void ToggleLayersSectionForTest() => OnToggleLayersSectionClick(this, new RoutedEventArgs());
        internal void ToggleElementsSectionForTest() => OnToggleElementsSectionClick(this, new RoutedEventArgs());
        internal void AddLayerForTest() => OnAddLayerClick(this, new RoutedEventArgs());
        internal void DuplicateActiveLayerForTest() => OnDuplicateLayerClick(this, new RoutedEventArgs());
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

        private void OnToggleDataSourcesSectionClick(object sender, RoutedEventArgs e)
        {
            _isDataSourcesCollapsed = !_isDataSourcesCollapsed;
            ApplyLeftDockSectionCollapseState();
        }

        private void OnToggleLayersSectionClick(object sender, RoutedEventArgs e)
        {
            _isLayersCollapsed = !_isLayersCollapsed;
            ApplyLeftDockSectionCollapseState();
        }

        private void OnToggleElementsSectionClick(object sender, RoutedEventArgs e)
        {
            _isElementsCollapsed = !_isElementsCollapsed;
            ApplyLeftDockSectionCollapseState();
        }

        private void ApplyLeftDockSectionCollapseState()
        {
            if (DataSourcesSectionRow == null || LayersSectionRow == null || ElementsTreeSectionRow == null) return;

            if (_isDataSourcesCollapsed)
            {
                if (DataSourcesSectionRow.Height.IsStar) _savedDataSourcesHeight = DataSourcesSectionRow.Height;
                DataSourcesSectionRow.Height = GridLength.Auto;
                DataSourcesList.Visibility = Visibility.Collapsed;
                DataSourcesChevronText.Text = "▸";
            }
            else
            {
                DataSourcesSectionRow.Height = _savedDataSourcesHeight;
                DataSourcesList.Visibility = Visibility.Visible;
                DataSourcesChevronText.Text = "▾";
            }

            if (_isLayersCollapsed)
            {
                if (LayersSectionRow.Height.IsStar) _savedLayersHeight = LayersSectionRow.Height;
                LayersSectionRow.Height = GridLength.Auto;
                LayersSectionContent.Visibility = Visibility.Collapsed;
                LayersChevronText.Text = "▸";
            }
            else
            {
                LayersSectionRow.Height = _savedLayersHeight;
                LayersSectionContent.Visibility = Visibility.Visible;
                LayersChevronText.Text = "▾";
            }

            if (_isElementsCollapsed)
            {
                if (ElementsTreeSectionRow.Height.IsStar) _savedElementsHeight = ElementsTreeSectionRow.Height;
                ElementsTreeSectionRow.Height = GridLength.Auto;
                ElementsTreeList.Visibility = Visibility.Collapsed;
                ElementsChevronText.Text = "▸";
            }
            else
            {
                ElementsTreeSectionRow.Height = _savedElementsHeight;
                ElementsTreeList.Visibility = Visibility.Visible;
                ElementsChevronText.Text = "▾";
            }

            if (LeftDockVerticalSplitter != null)
            {
                LeftDockVerticalSplitter.IsEnabled = !_isDataSourcesCollapsed && !_isLayersCollapsed;
            }
            if (LeftDockLayersSplitter != null)
            {
                LeftDockLayersSplitter.IsEnabled = !_isLayersCollapsed && !_isElementsCollapsed;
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
                LayersCountBadgeText.Text = $"{layers.Count} 层";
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
            ScheduleDebouncedLayerThumbnails();
        }

        private Border BuildLayerCardItem(LabelLayer layer, bool isActive)
        {
            var card = new Border
            {
                Background = isActive
                    ? new SolidColorBrush(Color.FromRgb(220, 235, 255))
                    : new SolidColorBrush(Color.FromRgb(255, 255, 255)),
                BorderBrush = isActive
                    ? new SolidColorBrush(Color.FromRgb(0, 102, 204))
                    : new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 3, 4, 3)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Mini thumbnail frame
            var thumbBorder = new Border
            {
                Width = 34,
                Height = 24,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 4, 0),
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

            // Name & Badges
            var infoStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 4, 0)
            };
            var nameText = new TextBlock
            {
                Text = layer.Name,
                FontSize = 11.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = layer.IsVisible
                    ? new SolidColorBrush(Color.FromRgb(15, 23, 42))
                    : new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            infoStack.Children.Add(nameText);

            var badgePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
            if (layer.PrintMode == LayerPrintMode.Never)
            {
                badgePanel.Children.Add(CreateLayerMiniBadge("预印", Color.FromRgb(254, 243, 199), Color.FromRgb(180, 83, 9)));
            }
            else if (layer.PrintMode == LayerPrintMode.Conditional)
            {
                badgePanel.Children.Add(CreateLayerMiniBadge("条件", Color.FromRgb(224, 242, 254), Color.FromRgb(3, 105, 161)));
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

            // Visibility & Lock quick toggle buttons
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var visBtn = new Button
            {
                Content = layer.IsVisible ? "👁" : "◌",
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 11,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = layer.IsVisible ? "点击在画布中隐藏该层（不影响打印）" : "点击在画布中显示该层",
                Opacity = layer.IsVisible ? 1.0 : 0.55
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
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 11,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = layer.IsLocked ? "点击解锁该层" : "点击锁定该层（禁止画布编辑）",
                Opacity = layer.IsLocked ? 1.0 : 0.45
            };
            lockBtn.Click += (_, e) =>
            {
                e.Handled = true;
                ToggleLayerLock(capturedLayerId);
            };

            actions.Children.Add(visBtn);
            actions.Children.Add(lockBtn);
            Grid.SetColumn(actions, 2);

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
            OpenActiveLayerPropertiesDialog();
            e.Handled = true;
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
            if (!_isDesignMode || _currentLoaded == null) return;
            EnsureValidActiveLayer();
            if (string.IsNullOrEmpty(_activeLayerId)) return;

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var copy = LayerManagementService.DuplicateLayer(_currentLoaded.Template, _activeLayerId!);
            _activeLayerId = copy.Id;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已复制层「{copy.Name}」";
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
                    Header = layer.Name + (layer.IsLocked ? " (已锁定)" : string.Empty),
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
