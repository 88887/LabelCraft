using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoLabel.Ai.Attachments;
using AutoLabel.Ai.Client;
using AutoLabel.Ai.Models;
using AutoLabel.Ai.Security;
using AutoLabel.Ai.Services;
using AutoLabel.Core.Configuration;
using AutoLabel.Core.Editing;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using AutoLabel.Desktop.Views;
using AutoLabel.Rendering;
using Microsoft.Win32;
using SkiaSharp;

namespace AutoLabel.Desktop
{
    public partial class MainWindow
    {
        private const double DefaultAiPanelWidth = 360.0;
        private const double MinAiPanelWidth = 280.0;
        private const double MaxAiPanelWidth = 480.0;

        private IAiChatClient _aiChatClient = null!;
        private AiLabelAssistantService _aiAssistantService = null!;
        private AiAttachmentProcessor _aiAttachmentProcessor = null!;
        private AiAssistantSettings _aiSettings = new AiAssistantSettings();

        private readonly List<AiAttachmentItem> _pendingAiAttachments = new List<AiAttachmentItem>();
        private readonly List<AiConversationTurn> _aiConversationHistory = new List<AiConversationTurn>();
        private readonly ConditionalWeakTable<AiEditProposal, AiProposalTargetBinding> _aiProposalBindings = new ConditionalWeakTable<AiEditProposal, AiProposalTargetBinding>();
        private bool _isAiPanelExpanded;
        private double _lastAiPanelWidth = DefaultAiPanelWidth;
        private bool _isAiRequestInFlight;
        private CancellationTokenSource? _aiRequestCts;

        private sealed class AiProposalTargetBinding
        {
            public object? LoadedDocumentRef { get; set; }
            public Guid? TemplateId { get; set; }
            public string? ContentFingerprint { get; set; }
            public bool IsApplied { get; set; }
        }

        internal bool IsAiPanelExpandedForTest => _isAiPanelExpanded;
        internal AiAssistantSettings AiSettingsForTest => _aiSettings;
        internal IReadOnlyList<AiAttachmentItem> PendingAiAttachmentsForTest => _pendingAiAttachments;
        internal AiEditProposal? LastAiProposalForTest { get; private set; }
        internal IReadOnlyDictionary<string, byte[]>? CurrentAssetsForTest => _currentLoaded?.Assets;
        internal void TriggerUndoForTest() => OnUndoClick(this, new RoutedEventArgs());
        internal void TriggerNewTemplateForTest() => OnNewTemplateClick(this, new RoutedEventArgs());

        private void InitializeAiAssistant()
        {
            _aiChatClient = new OpenAiCompatibleClient(logger: _logger);
            _aiAssistantService = new AiLabelAssistantService(_aiChatClient, fontChecker: _fontChecker, logger: _logger);
            _aiAttachmentProcessor = new AiAttachmentProcessor(_repository, LocalBarTender2016SdkProbe.Instance, _renderer);

            try
            {
                var cfg = _configService.Load();
                _aiSettings = cfg.Ai?.Clone() ?? new AiAssistantSettings();
            }
            catch
            {
                _aiSettings = new AiAssistantSettings();
            }

            if (AiIncludeSnapshotCheck != null)
            {
                AiIncludeSnapshotCheck.IsChecked = _aiSettings.IncludeCanvasSnapshotDefault;
            }

            RenderAiWelcomeCard();
            RefreshAiContextSummary();
            UpdateAiPanelVisibilityForCurrentMode();
        }

        internal void SetAiServicesForTest(
            IAiChatClient chatClient,
            IBarTenderSdkProbe? barTenderSdkProbe = null,
            AiAssistantSettings? settings = null)
        {
            if (_aiChatClient is IDisposable disposable)
            {
                disposable.Dispose();
            }

            _aiChatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
            _aiAssistantService = new AiLabelAssistantService(_aiChatClient, fontChecker: _fontChecker, logger: _logger);
            _aiAttachmentProcessor = new AiAttachmentProcessor(_repository, barTenderSdkProbe ?? LocalBarTender2016SdkProbe.Instance, _renderer);
            if (settings != null)
            {
                _aiSettings = settings.Clone();
                if (AiIncludeSnapshotCheck != null)
                {
                    AiIncludeSnapshotCheck.IsChecked = _aiSettings.IncludeCanvasSnapshotDefault;
                }
            }
        }

        private void DisposeAiAssistant()
        {
            try
            {
                _aiRequestCts?.Cancel();
                _aiRequestCts?.Dispose();
                _aiRequestCts = null;
            }
            catch
            {
            }

            if (_aiChatClient is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        private void UpdateAiPanelVisibilityForCurrentMode()
        {
            if (AiAssistantToggleBtn == null || AiAssistantPanel == null || AiAssistantSplitter == null ||
                AiAssistantSplitterCol == null || AiAssistantPanelCol == null)
            {
                return;
            }

            if (!_isDesignMode)
            {
                // Daily print mode is strictly read-only: hide AI toggle and right panel.
                AiAssistantToggleBtn.Visibility = Visibility.Collapsed;
                AiAssistantPanel.Visibility = Visibility.Collapsed;
                AiAssistantSplitter.Visibility = Visibility.Collapsed;
                AiAssistantSplitterCol.Width = new GridLength(0);
                AiAssistantPanelCol.MinWidth = 0;
                AiAssistantPanelCol.Width = new GridLength(0);
                return;
            }

            AiAssistantToggleBtn.Visibility = Visibility.Visible;
            ApplyAiPanelExpandedVisualState();
        }

        internal void SetAiAssistantPanelExpanded(bool expanded)
        {
            if (!_isDesignMode)
            {
                _isAiPanelExpanded = false;
                UpdateAiPanelVisibilityForCurrentMode();
                return;
            }

            if (_isAiPanelExpanded && !expanded && AiAssistantPanelCol != null)
            {
                var actual = AiAssistantPanelCol.ActualWidth;
                if (actual >= MinAiPanelWidth && actual <= MaxAiPanelWidth)
                {
                    _lastAiPanelWidth = actual;
                }
            }

            _isAiPanelExpanded = expanded;
            ApplyAiPanelExpandedVisualState();
            RefreshDesignerCanvasZoomLayout();
        }

        internal void SetAiPanelWidthForTest(double width)
        {
            var clamped = Math.Max(MinAiPanelWidth, Math.Min(MaxAiPanelWidth, width));
            _lastAiPanelWidth = clamped;
            if (_isDesignMode && _isAiPanelExpanded && AiAssistantPanelCol != null)
            {
                AiAssistantPanelCol.Width = new GridLength(clamped);
            }
        }

        private void ApplyAiPanelExpandedVisualState()
        {
            if (AiAssistantPanel == null || AiAssistantSplitter == null ||
                AiAssistantSplitterCol == null || AiAssistantPanelCol == null ||
                AiAssistantToggleBtn == null)
            {
                return;
            }

            if (_isAiPanelExpanded)
            {
                AiAssistantSplitter.Visibility = Visibility.Visible;
                AiAssistantPanel.Visibility = Visibility.Visible;
                AiAssistantSplitterCol.Width = new GridLength(5);
                AiAssistantPanelCol.MinWidth = MinAiPanelWidth;
                AiAssistantPanelCol.MaxWidth = MaxAiPanelWidth;
                AiAssistantPanelCol.Width = new GridLength(Math.Max(MinAiPanelWidth, Math.Min(MaxAiPanelWidth, _lastAiPanelWidth)));

                AiAssistantToggleBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DBEAFE"));
                AiAssistantToggleBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0066CC"));
            }
            else
            {
                AiAssistantSplitter.Visibility = Visibility.Collapsed;
                AiAssistantPanel.Visibility = Visibility.Collapsed;
                AiAssistantSplitterCol.Width = new GridLength(0);
                AiAssistantPanelCol.MinWidth = 0;
                AiAssistantPanelCol.Width = new GridLength(0);

                AiAssistantToggleBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"));
                AiAssistantToggleBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1"));
            }

            RefreshAiContextSummary();
        }

        private void RefreshAiContextSummary()
        {
            if (AiContextTemplateText == null || AiContextSelectionBorder == null || AiContextSelectionText == null)
            {
                return;
            }

            if (_currentLoaded?.Template == null)
            {
                AiContextTemplateText.Text = "当前模板：空白新建";
                AiContextSelectionBorder.Visibility = Visibility.Collapsed;
                return;
            }

            var tpl = _currentLoaded.Template;
            var name = string.IsNullOrWhiteSpace(tpl.Name) ? "未命名模板" : tpl.Name;
            AiContextTemplateText.Text = $"当前模板：{name}（{tpl.Page.LabelWidthMm:0.##}×{tpl.Page.LabelHeightMm:0.##} mm）";

            var selectedSummaries = GetSelectedElementSummaries();
            if (selectedSummaries.Count == 0)
            {
                AiContextSelectionBorder.Visibility = Visibility.Collapsed;
            }
            else if (selectedSummaries.Count == 1)
            {
                var first = selectedSummaries[0];
                AiContextSelectionText.Text = $"已选中：{first.Name}（{first.ElementType}）";
                AiContextSelectionBorder.Visibility = Visibility.Visible;
            }
            else
            {
                AiContextSelectionText.Text = $"已选中：{selectedSummaries.Count} 个元素";
                AiContextSelectionBorder.Visibility = Visibility.Visible;
            }
        }

        private List<SelectedElementSummary> GetSelectedElementSummaries()
        {
            var result = new List<SelectedElementSummary>();
            if (_currentLoaded?.Template == null || ElementsTreeList == null)
            {
                return result;
            }

            var indices = GetSelectedElementIndices();
            foreach (var idx in indices)
            {
                if (idx >= 0 && idx < _currentLoaded.Template.Elements.Count)
                {
                    var el = _currentLoaded.Template.Elements[idx];
                    result.Add(new SelectedElementSummary
                    {
                        Id = el.Id,
                        Name = string.IsNullOrWhiteSpace(el.Name) ? el.Id : el.Name,
                        ElementType = el switch
                        {
                            TextElement => "Text",
                            BarcodeElement bc => $"Barcode({bc.Symbology})",
                            ImageElement => "Image",
                            LineElement => "Line",
                            RectElement rect => $"Shape({rect.ShapeKind})",
                            _ => "Element"
                        }
                    });
                }
            }

            return result;
        }

        private void OnToggleAiAssistantClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode)
            {
                return;
            }
            SetAiAssistantPanelExpanded(!_isAiPanelExpanded);
        }

        private void OnAiNewChatClick(object sender, RoutedEventArgs e)
        {
            _aiConversationHistory.Clear();
            _pendingAiAttachments.Clear();
            LastAiProposalForTest = null;
            RefreshPendingAttachmentsUi();
            RenderAiWelcomeCard();
        }

        private void OnOpenAiSettingsClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _suppressModalDialogs)
            {
                return;
            }

            var dialog = new AiSettingsDialog(_aiSettings, _aiChatClient)
            {
                Owner = this
            };
            if (dialog.ShowDialog() == true && dialog.SavedSettings != null)
            {
                try
                {
                    _configService.SaveAiSettings(dialog.SavedSettings);
                    _aiSettings = dialog.SavedSettings.Clone();
                    if (AiIncludeSnapshotCheck != null)
                    {
                        AiIncludeSnapshotCheck.IsChecked = _aiSettings.IncludeCanvasSnapshotDefault;
                    }
                    StatusBarText.Text = "已保存 AI 模型与连接配置。";
                }
                catch (AutoLabelException ex)
                {
                    AppendAiSystemNotice(AiDiagnosticSanitizer.SanitizeText(ex.Message, "保存 AI 配置失败。"), isError: true);
                }
            }
        }

        private async void OnAiAttachRefImageClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _suppressModalDialogs) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择视觉参考图（用于版面仿制或对照修改）",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp"
            };
            if (dlg.ShowDialog(this) == true)
            {
                await AddAttachmentFileAsync(dlg.FileName, AiAttachmentKind.ReferenceImage);
            }
        }

        private async void OnAiAttachLogoClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _suppressModalDialogs) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择内嵌图片 / Logo（将注册为本地模板资源）",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp"
            };
            if (dlg.ShowDialog(this) == true)
            {
                await AddAttachmentFileAsync(dlg.FileName, AiAttachmentKind.EmbeddedImageAsset);
            }
        }

        private async void OnAiAttachFileClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _suppressModalDialogs) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择数据样本或 BarTender 模板（只读解析）",
                Filter = "支持的文件 (*.btw;*.xml;*.csv;*.txt;*.json;*.albl)|*.btw;*.xml;*.csv;*.txt;*.json;*.albl|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true)
            {
                await AddAttachmentFileAsync(dlg.FileName, preferredImageKind: null);
            }
        }

        private void OnAiPanelDragOver(object sender, DragEventArgs e)
        {
            if (_isDesignMode && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }

        private async void OnAiPanelDrop(object sender, DragEventArgs e)
        {
            if (!_isDesignMode || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }

            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var file in files)
                {
                    await AddAttachmentFileAsync(file, AiAttachmentKind.ReferenceImage);
                }
            }
        }

        private async void OnAiPromptInputPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_isDesignMode)
            {
                return;
            }

            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                await SendAiPromptFromUiAsync();
                return;
            }

            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (Clipboard.ContainsFileDropList())
                {
                    e.Handled = true;
                    var list = Clipboard.GetFileDropList();
                    foreach (string? file in list)
                    {
                        if (!string.IsNullOrWhiteSpace(file))
                        {
                            await AddAttachmentFileAsync(file!, AiAttachmentKind.ReferenceImage);
                        }
                    }
                    return;
                }

                if (Clipboard.ContainsImage())
                {
                    e.Handled = true;
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var pngBytes = EncodeBitmapSourceToPng(img);
                        AddImageAttachmentBytes("clipboard.png", pngBytes, AiAttachmentKind.ReferenceImage);
                    }
                }
            }
        }

        internal async Task<bool> AddAttachmentFileAsync(string filePath, AiAttachmentKind? preferredImageKind = null)
        {
            if (!_isDesignMode)
            {
                return false;
            }

            try
            {
                var item = await _aiAttachmentProcessor.ProcessFileAsync(filePath, preferredImageKind);
                _pendingAiAttachments.Add(item);
                RefreshPendingAttachmentsUi();
                return true;
            }
            catch (AutoLabelException ex)
            {
                var codeStr = TemplateEditingHelper.ToErrorCodeString(ex.ErrorCode);
                AppendAiSystemNotice($"[{codeStr}] {AiDiagnosticSanitizer.SanitizeText(ex.Message, "附件读取失败。")}", isError: true);
                return false;
            }
            catch (Exception)
            {
                AppendAiSystemNotice("附件读取失败，请确认文件未损坏且在支持范围内。", isError: true);
                return false;
            }
        }

        internal bool AddImageAttachmentBytes(string fileName, byte[] rawBytes, AiAttachmentKind kind)
        {
            if (!_isDesignMode)
            {
                return false;
            }

            try
            {
                var item = _aiAttachmentProcessor.ProcessImageBytes(fileName, rawBytes, kind);
                _pendingAiAttachments.Add(item);
                RefreshPendingAttachmentsUi();
                return true;
            }
            catch (AutoLabelException ex)
            {
                var codeStr = TemplateEditingHelper.ToErrorCodeString(ex.ErrorCode);
                AppendAiSystemNotice($"[{codeStr}] {AiDiagnosticSanitizer.SanitizeText(ex.Message, "图片处理失败。")}", isError: true);
                return false;
            }
        }

        private void RefreshPendingAttachmentsUi()
        {
            if (AiPendingAttachmentsPanel == null)
            {
                return;
            }

            AiPendingAttachmentsPanel.Children.Clear();
            if (_pendingAiAttachments.Count == 0)
            {
                AiPendingAttachmentsPanel.Visibility = Visibility.Collapsed;
                return;
            }

            AiPendingAttachmentsPanel.Visibility = Visibility.Visible;
            foreach (var item in _pendingAiAttachments.ToList())
            {
                var chip = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF6FF")),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#93C5FD")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 3, 5, 3),
                    Margin = new Thickness(0, 0, 5, 4)
                };

                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new TextBlock
                {
                    Text = item.DisplayBadgeText,
                    FontSize = 11,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E3A8A")),
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 210,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                if (item.Kind == AiAttachmentKind.ReferenceImage || item.Kind == AiAttachmentKind.EmbeddedImageAsset)
                {
                    var switchBtn = new Button
                    {
                        Content = item.Kind == AiAttachmentKind.ReferenceImage ? "改插Logo" : "改参考图",
                        FontSize = 10,
                        Padding = new Thickness(4, 1, 4, 1),
                        Margin = new Thickness(5, 0, 0, 0),
                        Background = Brushes.White,
                        BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BFDBFE")),
                        BorderThickness = new Thickness(1),
                        Cursor = Cursors.Hand
                    };
                    switchBtn.Click += (_, _) => TogglePendingImageKind(item);
                    row.Children.Add(switchBtn);
                }

                var removeBtn = new Button
                {
                    Content = "×",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(4, 0, 0, 0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B")),
                    Cursor = Cursors.Hand
                };
                removeBtn.Click += (_, _) =>
                {
                    _pendingAiAttachments.Remove(item);
                    RefreshPendingAttachmentsUi();
                };
                row.Children.Add(removeBtn);

                chip.Child = row;
                AiPendingAttachmentsPanel.Children.Add(chip);
            }
        }

        private void TogglePendingImageKind(AiAttachmentItem item)
        {
            if (item.ImageBytes == null || item.ImageBytes.Length == 0)
            {
                return;
            }

            var targetKind = item.Kind == AiAttachmentKind.ReferenceImage
                ? AiAttachmentKind.EmbeddedImageAsset
                : AiAttachmentKind.ReferenceImage;

            try
            {
                var converted = _aiAttachmentProcessor.ProcessImageBytes(item.FileName, item.ImageBytes, targetKind);
                var idx = _pendingAiAttachments.IndexOf(item);
                if (idx >= 0)
                {
                    _pendingAiAttachments[idx] = converted;
                    RefreshPendingAttachmentsUi();
                }
            }
            catch (AutoLabelException ex)
            {
                AppendAiSystemNotice(AiDiagnosticSanitizer.SanitizeText(ex.Message, "切换图片用途失败。"), isError: true);
            }
        }

        private async void OnAiSendClick(object sender, RoutedEventArgs e)
        {
            await SendAiPromptFromUiAsync();
        }

        internal async Task<AiEditProposal?> SendAiPromptFromUiAsync(string? overridePrompt = null)
        {
            if (!_isDesignMode || _isAiRequestInFlight)
            {
                return null;
            }

            var prompt = overridePrompt ?? (AiPromptInputBox?.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(prompt) && _pendingAiAttachments.Count == 0)
            {
                AppendAiSystemNotice("请输入修改指令，或添加参考图 / 样本文件 / .btw 模板后再发送。", isError: false);
                return null;
            }

            var attachmentsSnapshot = _pendingAiAttachments.ToList();
            if (overridePrompt == null && AiPromptInputBox != null)
            {
                AiPromptInputBox.Text = string.Empty;
            }
            _pendingAiAttachments.Clear();
            RefreshPendingAttachmentsUi();

            AppendAiUserBubble(prompt, attachmentsSnapshot);

            var includeSnapshot = AiIncludeSnapshotCheck?.IsChecked == true;
            byte[]? canvasSnapshotPng = null;
            if (includeSnapshot && _currentLoaded?.Template != null)
            {
                canvasSnapshotPng = RenderCurrentCanvasSnapshotPng();
            }

            var installedFonts = Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var requestBinding = CaptureCurrentAiTargetBinding();

            var context = new AiEditContext
            {
                CurrentTemplate = _currentLoaded?.Template != null
                    ? TemplateEditingHelper.CloneTemplate(_currentLoaded.Template)
                    : null,
                CurrentAssets = _currentLoaded?.Assets != null
                    ? TemplateEditingHelper.CloneAssets(_currentLoaded.Assets)
                    : null,
                SelectedElements = GetSelectedElementSummaries(),
                InstalledFonts = installedFonts,
                IncludeCanvasSnapshot = includeSnapshot && canvasSnapshotPng != null,
                CanvasSnapshotPng = canvasSnapshotPng,
                Attachments = attachmentsSnapshot,
                RecentHistory = _aiConversationHistory.ToList()
            };

            _isAiRequestInFlight = true;
            if (AiSendBtn != null) AiSendBtn.IsEnabled = false;
            var loadingBanner = AppendAiSystemNotice("AI 正在生成方案并进行 LabelValidator 校验...", isError: false);

            _aiRequestCts?.Cancel();
            _aiRequestCts?.Dispose();
            _aiRequestCts = new CancellationTokenSource();

            try
            {
                var proposal = await _aiAssistantService.GenerateProposalAsync(
                    prompt,
                    context,
                    _aiSettings,
                    _aiRequestCts.Token);

                _aiProposalBindings.AddOrUpdate(proposal, requestBinding);
                LastAiProposalForTest = proposal;

                if (AiChatMessagesPanel != null && loadingBanner != null)
                {
                    AiChatMessagesPanel.Children.Remove(loadingBanner);
                }

                if (!string.IsNullOrWhiteSpace(prompt))
                {
                    _aiConversationHistory.Add(new AiConversationTurn { Role = "user", Content = prompt });
                }
                if (!string.IsNullOrWhiteSpace(proposal.AssistantMessage))
                {
                    _aiConversationHistory.Add(new AiConversationTurn { Role = "assistant", Content = proposal.AssistantMessage });
                }

                AppendAiProposalBubble(proposal);
                return proposal;
            }
            catch (OperationCanceledException)
            {
                if (AiChatMessagesPanel != null && loadingBanner != null)
                {
                    AiChatMessagesPanel.Children.Remove(loadingBanner);
                }
                AppendAiSystemNotice("已取消本次 AI 请求。", isError: false);
                return null;
            }
            finally
            {
                _isAiRequestInFlight = false;
                if (AiSendBtn != null) AiSendBtn.IsEnabled = true;
                AiChatScrollViewer?.ScrollToEnd();
            }
        }

        internal bool TryApplyAiProposal(AiEditProposal? proposal)
        {
            if (!_isDesignMode || _currentLoaded?.Template == null || proposal == null || !proposal.CanApply || proposal.CandidateTemplate == null)
            {
                return false;
            }

            if (!_aiProposalBindings.TryGetValue(proposal, out var binding))
            {
                const string unboundReason = "该 AI 方案缺少目标文档绑定信息，已拒绝应用，请重新生成。";
                StatusBarText.Text = unboundReason;
                AppendAiSystemNotice(unboundReason, isError: true);
                return false;
            }

            var currentFingerprint = ComputeLoadedContentFingerprint(_currentLoaded);
            var sameDoc = ReferenceEquals(binding.LoadedDocumentRef, _currentLoaded)
                          && binding.TemplateId == _currentLoaded.Template.TemplateId;
            var sameContent = string.Equals(binding.ContentFingerprint, currentFingerprint, StringComparison.Ordinal);

            if (binding.IsApplied || !sameDoc || !sameContent)
            {
                var reason = binding.IsApplied
                    ? "该 AI 方案已应用过，请勿重复应用旧方案。"
                    : (!sameDoc
                        ? "当前标签页已切换，无法将旧文档的 AI 方案应用到当前模板，请重新生成。"
                        : "当前画布在方案生成后已发生变化，为避免覆盖最新编辑，已拒绝应用旧方案，请重新生成。");
                StatusBarText.Text = reason;
                AppendAiSystemNotice(reason, isError: true);
                return false;
            }

            binding.IsApplied = true;

            CancelPendingPlacement(updateStatus: false);

            // Single-step undo snapshot capturing both Template and Assets (REQ-AI-02 / TC-AI-04).
            _undoRedo.PushSnapshot(_currentLoaded.Template, _currentLoaded.Assets);

            _currentLoaded.Template = TemplateEditingHelper.CloneTemplate(proposal.CandidateTemplate);
            _currentLoaded.Assets.Clear();
            foreach (var kv in proposal.CandidateAssets)
            {
                _currentLoaded.Assets[kv.Key] = (byte[])kv.Value.Clone();
            }

            BindLoadedTemplateToUi();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            RefreshAiContextSummary();

            StatusBarText.Text = "已将 AI 变更应用到画布（尚未写盘保存，按 Ctrl+Z 可一键回退）。";
            return true;
        }

        private AiProposalTargetBinding CaptureCurrentAiTargetBinding()
        {
            return new AiProposalTargetBinding
            {
                LoadedDocumentRef = _currentLoaded,
                TemplateId = _currentLoaded?.Template?.TemplateId,
                ContentFingerprint = ComputeLoadedContentFingerprint(_currentLoaded),
                IsApplied = false
            };
        }

        private static string ComputeLoadedContentFingerprint(Core.Storage.LoadedTemplate? loaded)
        {
            if (loaded?.Template == null)
            {
                return string.Empty;
            }

            return TemplateEditingHelper.ComputeDesignFingerprint(loaded.Template, loaded.Assets);
        }

        private byte[]? RenderCurrentCanvasSnapshotPng()
        {
            if (_currentLoaded?.Template == null)
            {
                return null;
            }

            try
            {
                var expanded = new Core.Batch.ExpandedLabelData();
                foreach (var field in _currentLoaded.Template.Fields)
                {
                    if (field != null && !string.IsNullOrEmpty(field.Id))
                    {
                        expanded.FieldValues[field.Id] = !string.IsNullOrWhiteSpace(field.DefaultValue)
                            ? field.DefaultValue
                            : field.DisplayName;
                    }
                }

                using var bmp = _renderer.RenderLabel(
                    _currentLoaded.Template,
                    expanded,
                    _currentLoaded.Assets,
                    new AutoLabel.Rendering.RenderOptions
                    {
                        Dpi = 150,
                        Mode = RenderMode.Preview,
                        ThrowOnTextOverflow = false,
                        ThrowOnMissingFont = false,
                        ThrowOnLowBarcodeClarity = false,
                        ThrowOnBarcodeDataInvalid = false,
                        AllowEmptyBarcodePlaceholder = true
                    });
                if (bmp == null) return null;
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Png, 95);
                return data.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private void RenderAiWelcomeCard()
        {
            if (AiChatMessagesPanel == null)
            {
                return;
            }

            AiChatMessagesPanel.Children.Clear();
            var card = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DDE2E8")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "用自然语言、参考图、数据样本或 .btw 模板辅助编辑标签",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5)
            });
            stack.Children.Add(new TextBlock
            {
                Text = "• 所有候选修改均先经 LabelValidator 校验并展示摘要卡片\n• 仅点击「应用到画布」后更新内存模板，Ctrl+Z 单步撤销\n• 绝不自动保存磁盘、触发打印或推进流水号",
                FontSize = 11.5,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569")),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
            });
            card.Child = stack;
            AiChatMessagesPanel.Children.Add(card);
        }

        private void AppendAiUserBubble(string prompt, IReadOnlyList<AiAttachmentItem> attachments)
        {
            if (AiChatMessagesPanel == null) return;

            var bubble = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF6FF")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BFDBFE")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(16, 0, 0, 8)
            };

            var stack = new StackPanel();
            foreach (var att in attachments)
            {
                var badge = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(0, 0, 0, 5),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                badge.Child = new TextBlock
                {
                    Text = att.DisplayBadgeText,
                    FontSize = 11,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E3A8A"))
                };
                stack.Children.Add(badge);
            }

            if (!string.IsNullOrWhiteSpace(prompt))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = prompt,
                    FontSize = 12,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            bubble.Child = stack;
            AiChatMessagesPanel.Children.Add(bubble);
            AiChatScrollViewer?.ScrollToEnd();
        }

        private Border? AppendAiSystemNotice(string message, bool isError)
        {
            if (AiChatMessagesPanel == null) return null;

            var banner = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isError ? "#FEF2F2" : "#F1F5F9")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isError ? "#FECACA" : "#CBD5E1")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 8)
            };
            banner.Child = new TextBlock
            {
                Text = message,
                FontSize = 11.5,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isError ? "#991B1B" : "#334155")),
                TextWrapping = TextWrapping.Wrap
            };
            AiChatMessagesPanel.Children.Add(banner);
            AiChatScrollViewer?.ScrollToEnd();
            return banner;
        }

        private void AppendAiProposalBubble(AiEditProposal proposal)
        {
            if (AiChatMessagesPanel == null) return;

            var bubble = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DDE2E8")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 8, 10)
            };

            var stack = new StackPanel();

            var introText = !string.IsNullOrWhiteSpace(proposal.AssistantMessage)
                ? proposal.AssistantMessage
                : (proposal.Succeeded ? "已生成候选标签方案。" : proposal.ErrorMessage);

            stack.Children.Add(new TextBlock
            {
                Text = introText,
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            // Change summary & validation card (when there is a template/patch attempt or validation failure)
            if (proposal.ActionKind != AiProposedActionKind.MessageOnly || !proposal.Succeeded)
            {
                var card = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC")),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8)
                };
                var cardStack = new StackPanel();

                var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var statusBadge = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(proposal.CanApply ? "#DCFCE7" : "#FEE2E2")),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(proposal.CanApply ? "#86EFAC" : "#FCA5A5")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(7, 2, 7, 2)
                };
                DockPanel.SetDock(statusBadge, Dock.Right);
                statusBadge.Child = new TextBlock
                {
                    Text = proposal.CanApply
                        ? $"✓ 校验通过 · 0 错误{(proposal.AutoCorrectionRoundsUsed > 0 ? $"（自纠 {proposal.AutoCorrectionRoundsUsed} 轮）" : string.Empty)}"
                        : $"✕ 校验未通过 · {Math.Max(1, proposal.Validation.Issues.Count)} 错误",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(proposal.CanApply ? "#166534" : "#991B1B"))
                };
                headerDock.Children.Add(statusBadge);
                headerDock.Children.Add(new TextBlock
                {
                    Text = "变更摘要",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                    VerticalAlignment = VerticalAlignment.Center
                });
                cardStack.Children.Add(headerDock);

                if (proposal.DiffSummary != null && proposal.DiffSummary.Items.Count > 0)
                {
                    foreach (var item in proposal.DiffSummary.Items.Take(8))
                    {
                        cardStack.Children.Add(new TextBlock
                        {
                            Text = "• " + item,
                            FontSize = 11.5,
                            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 0, 0, 2)
                        });
                    }
                }

                if (!proposal.CanApply && !string.IsNullOrWhiteSpace(proposal.ErrorMessage))
                {
                    cardStack.Children.Add(new TextBlock
                    {
                        Text = proposal.ErrorMessage,
                        FontSize = 11,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B")),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 4)
                    });
                }

                if (proposal.MigrationRisks.Count > 0)
                {
                    var riskBox = new Border
                    {
                        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFBEB")),
                        BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCD34D")),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(8, 6, 8, 6),
                        Margin = new Thickness(0, 5, 0, 5)
                    };
                    var riskStack = new StackPanel();
                    riskStack.Children.Add(new TextBlock
                    {
                        Text = $"BarTender 迁移风险提示（解析模式：{proposal.BarTenderParseMode ?? "unknown"} · 流水号须人工确认）",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E")),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 3)
                    });
                    foreach (var risk in proposal.MigrationRisks.Take(6))
                    {
                        riskStack.Children.Add(new TextBlock
                        {
                            Text = "• " + risk,
                            FontSize = 10.5,
                            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E")),
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                    riskBox.Child = riskStack;
                    cardStack.Children.Add(riskBox);
                }

                var detailBox = new TextBox
                {
                    Text = string.IsNullOrWhiteSpace(proposal.RawChangeJson) ? "（无结构化变更明细）" : proposal.RawChangeJson,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 140,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontFamily = new FontFamily("Consolas, Courier New"),
                    FontSize = 10.5,
                    Background = Brushes.White,
                    Margin = new Thickness(0, 6, 0, 0),
                    Visibility = Visibility.Collapsed
                };

                var btnRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var applyBtn = new Button
                {
                    Content = "应用到画布",
                    Height = 30,
                    IsEnabled = proposal.CanApply,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                if (TryFindResource("PrimaryButtonStyle") is Style primaryStyle)
                {
                    applyBtn.Style = primaryStyle;
                }
                applyBtn.Click += (_, _) =>
                {
                    if (TryApplyAiProposal(proposal))
                    {
                        applyBtn.Content = "已应用（Ctrl+Z 撤销）";
                        applyBtn.IsEnabled = false;
                    }
                };
                Grid.SetColumn(applyBtn, 0);
                btnRow.Children.Add(applyBtn);

                var detailBtn = new Button
                {
                    Content = "查看详情",
                    Height = 30,
                    Padding = new Thickness(10, 0, 10, 0)
                };
                detailBtn.Click += (_, _) =>
                {
                    detailBox.Visibility = detailBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                    detailBtn.Content = detailBox.Visibility == Visibility.Visible ? "收起详情" : "查看详情";
                };
                Grid.SetColumn(detailBtn, 1);
                btnRow.Children.Add(detailBtn);

                cardStack.Children.Add(btnRow);
                cardStack.Children.Add(detailBox);

                card.Child = cardStack;
                stack.Children.Add(card);
            }

            bubble.Child = stack;
            AiChatMessagesPanel.Children.Add(bubble);
            AiChatScrollViewer?.ScrollToEnd();
        }

        private static byte[] EncodeBitmapSourceToPng(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
    }
}
