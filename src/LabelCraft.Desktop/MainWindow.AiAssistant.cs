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
using LabelCraft.Ai.Attachments;
using LabelCraft.Ai.Client;
using LabelCraft.Ai.Models;
using LabelCraft.Ai.Security;
using LabelCraft.Ai.Services;
using LabelCraft.Ai.Storage;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Rendering;
using Microsoft.Win32;
using SkiaSharp;

namespace LabelCraft.Desktop
{
    public partial class MainWindow
    {
        private const double DefaultAiPanelWidth = 360.0;
        private const double MinAiPanelWidth = 280.0;
        private const double MaxAiPanelWidth = 1200.0;

        private IAiChatClient _aiChatClient = null!;
        private AiLabelAssistantService _aiAssistantService = null!;
        private AiAttachmentProcessor _aiAttachmentProcessor = null!;
        private AiChatHistoryStore _aiHistoryStore = new AiChatHistoryStore();
        private AiAssistantSettings _aiSettings = new AiAssistantSettings();
        private bool _aiHistoryFilterCurrentOnly = true;

        private sealed class AiTabSessionState
        {
            public string PersistedSessionId { get; set; } = Guid.NewGuid().ToString("N");
            public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
            public List<AiPersistedMessageRecord> PersistedMessages { get; } = new List<AiPersistedMessageRecord>();
            public List<AiAttachmentItem> PendingAttachments { get; } = new List<AiAttachmentItem>();
            public List<AiConversationTurn> ConversationHistory { get; } = new List<AiConversationTurn>();
            public List<UIElement> MessageVisuals { get; } = new List<UIElement>();
            public string DraftInputText { get; set; } = string.Empty;
            public AiEditProposal? LastProposal { get; set; }
            public bool HasInitializedWelcome { get; set; }
        }

        private readonly Dictionary<Guid, AiTabSessionState> _aiSessionsByTabId = new Dictionary<Guid, AiTabSessionState>();
        private Guid _activeAiSessionTabId = Guid.Empty;
        private AiTabSessionState _currentAiSession = new AiTabSessionState();

        private List<AiAttachmentItem> _pendingAiAttachments => _currentAiSession.PendingAttachments;
        private List<AiConversationTurn> _aiConversationHistory => _currentAiSession.ConversationHistory;
        private readonly ConditionalWeakTable<AiEditProposal, AiProposalTargetBinding> _aiProposalBindings = new ConditionalWeakTable<AiEditProposal, AiProposalTargetBinding>();
        private bool _isAiPanelExpanded;
        private double _lastAiPanelWidth = DefaultAiPanelWidth;
        private bool _isAiRequestInFlight;
        private CancellationTokenSource? _aiRequestCts;
        private bool _isAiConnectionProbing;
        private string? _lastAiProbeError;
        private CancellationTokenSource? _aiProbeCts;
        private int _clipboardImageSequence;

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
        internal AiEditProposal? LastAiProposalForTest
        {
            get => _currentAiSession.LastProposal;
            private set => _currentAiSession.LastProposal = value;
        }
        internal IReadOnlyDictionary<string, byte[]>? CurrentAssetsForTest => _currentLoaded?.Assets;
        internal int ActiveAiHistoryCountForTest => _aiConversationHistory.Count;
        internal int OpenTabsCountForTest => _openTabs.Count;
        internal void TriggerUndoForTest() => OnUndoClick(this, new RoutedEventArgs());
        internal void TriggerNewTemplateForTest() => OnNewTemplateClick(this, new RoutedEventArgs());

        private void InitializeAiAssistant(LocalAppConfig? preloadedConfig = null)
        {
            _aiChatClient = new OpenAiCompatibleClient(logger: _logger);
            _aiAssistantService = new AiLabelAssistantService(_aiChatClient, fontChecker: _fontChecker, logger: _logger, renderer: _renderer);
            _aiAttachmentProcessor = new AiAttachmentProcessor(_repository, LocalBarTender2016SdkProbe.Instance, _renderer);

            try
            {
                var cfg = preloadedConfig ?? _configService.Load();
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

            if (AiPromptInputBox != null)
            {
                DataObject.AddPastingHandler(AiPromptInputBox, OnAiPromptInputPasting);
            }

            SyncAiSessionToActiveTab();
            UpdateAiSendAvailabilityUi();
            UpdateAiPanelVisibilityForCurrentMode();
        }

        private Guid GetCurrentActiveTabId()
        {
            if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
            {
                return _openTabs[_activeTabIndex].TabId;
            }

            return Guid.Empty;
        }

        private AiTabSessionState GetOrCreateAiSession(Guid tabId)
        {
            if (tabId == Guid.Empty)
            {
                return _currentAiSession;
            }

            if (!_aiSessionsByTabId.TryGetValue(tabId, out var session))
            {
                session = new AiTabSessionState();
                _aiSessionsByTabId[tabId] = session;
            }

            return session;
        }

        internal void SyncAiSessionToActiveTab()
        {
            var tabId = GetCurrentActiveTabId();
            if (tabId == Guid.Empty)
            {
                if (!_currentAiSession.HasInitializedWelcome)
                {
                    RenderAiWelcomeCard();
                }
                RefreshAiContextSummary();
                return;
            }

            if (tabId == _activeAiSessionTabId && _aiSessionsByTabId.ContainsKey(tabId))
            {
                if (!_currentAiSession.HasInitializedWelcome)
                {
                    RenderAiWelcomeCard();
                }
                RefreshAiContextSummary();
                return;
            }

            if (_activeAiSessionTabId != Guid.Empty && _aiSessionsByTabId.TryGetValue(_activeAiSessionTabId, out var prevSession))
            {
                if (AiPromptInputBox != null)
                {
                    prevSession.DraftInputText = AiPromptInputBox.Text ?? string.Empty;
                }

                if (AiChatMessagesPanel != null)
                {
                    prevSession.MessageVisuals.Clear();
                    foreach (UIElement child in AiChatMessagesPanel.Children)
                    {
                        prevSession.MessageVisuals.Add(child);
                    }
                    AiChatMessagesPanel.Children.Clear();
                }
            }

            _activeAiSessionTabId = tabId;
            _currentAiSession = GetOrCreateAiSession(tabId);

            if (AiPromptInputBox != null)
            {
                AiPromptInputBox.Text = _currentAiSession.DraftInputText ?? string.Empty;
            }

            if (AiChatMessagesPanel != null)
            {
                AiChatMessagesPanel.Children.Clear();
                if (_currentAiSession.MessageVisuals.Count > 0)
                {
                    foreach (var visual in _currentAiSession.MessageVisuals)
                    {
                        AiChatMessagesPanel.Children.Add(visual);
                    }
                }
                else
                {
                    RenderAiWelcomeCard();
                }
            }

            RefreshPendingAttachmentsUi();
            RefreshAiContextSummary();
            AiChatScrollViewer?.ScrollToEnd();
        }

        private void RemoveAiSessionForTab(Guid tabId)
        {
            if (tabId == Guid.Empty) return;
            _aiSessionsByTabId.Remove(tabId);
            if (_activeAiSessionTabId == tabId)
            {
                _activeAiSessionTabId = Guid.Empty;
            }
        }

        internal void SetAiServicesForTest(
            IAiChatClient chatClient,
            IBarTenderSdkProbe? barTenderSdkProbe = null,
            AiAssistantSettings? settings = null,
            bool autoVerifyConfig = true)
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
                if (autoVerifyConfig && _aiSettings.IsConfigured && string.IsNullOrWhiteSpace(_aiSettings.VerifiedConfigFingerprint))
                {
                    _aiSettings.VerifiedConfigFingerprint = _aiSettings.ComputeConnectionFingerprint();
                }

                if (AiIncludeSnapshotCheck != null)
                {
                    AiIncludeSnapshotCheck.IsChecked = _aiSettings.IncludeCanvasSnapshotDefault;
                }
            }

            UpdateAiSendAvailabilityUi();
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

            if (expanded)
            {
                if (!_suppressModalDialogs && _aiSettings.IsConfigured)
                {
                    _ = ProbeAiConnectionOnPanelOpenAsync();
                }
                else
                {
                    UpdateAiSendAvailabilityUi();
                }
            }
            else
            {
                CancelAiConnectionProbe();
            }
        }

        private void CancelAiConnectionProbe()
        {
            _aiProbeCts?.Cancel();
            _aiProbeCts?.Dispose();
            _aiProbeCts = null;
            if (_isAiConnectionProbing)
            {
                _isAiConnectionProbing = false;
                UpdateAiSendAvailabilityUi();
            }
        }

        private async void OnRetryAiProbeClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await ProbeAiConnectionOnPanelOpenAsync();
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("连通性检测", ex);
            }
        }

        internal async Task<bool> ProbeAiConnectionOnPanelOpenAsync()
        {
            if (!_isDesignMode || !_aiSettings.IsConfigured)
            {
                UpdateAiSendAvailabilityUi();
                return false;
            }

            CancelAiConnectionProbe();
            var cts = new CancellationTokenSource();
            _aiProbeCts = cts;
            var snapshot = _aiSettings.Clone();
            var expectedFp = snapshot.ComputeConnectionFingerprint();

            _isAiConnectionProbing = true;
            _lastAiProbeError = null;
            UpdateAiSendAvailabilityUi();

            try
            {
                var result = await _aiChatClient.TestConnectionAsync(snapshot, cts.Token);
                if (cts.IsCancellationRequested)
                {
                    return false;
                }

                // Ignore stale probe if user modified settings while probing.
                if (!string.Equals(_aiSettings.ComputeConnectionFingerprint(), expectedFp, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (result.Succeeded)
                {
                    _lastAiProbeError = null;
                    if (!string.Equals(_aiSettings.VerifiedConfigFingerprint, expectedFp, StringComparison.OrdinalIgnoreCase))
                    {
                        _aiSettings.VerifiedConfigFingerprint = expectedFp;
                        try
                        {
                            _configService.SaveAiSettings(_aiSettings);
                        }
                        catch
                        {
                        }
                    }

                    return true;
                }
                else
                {
                    _aiSettings.VerifiedConfigFingerprint = string.Empty;
                    _lastAiProbeError = string.IsNullOrWhiteSpace(result.Message)
                        ? "AI 接口连通性检测失败，请检查网络或配置。"
                        : result.Message;
                    return false;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested &&
                    string.Equals(_aiSettings.ComputeConnectionFingerprint(), expectedFp, StringComparison.OrdinalIgnoreCase))
                {
                    _aiSettings.VerifiedConfigFingerprint = string.Empty;
                    _lastAiProbeError = AiDiagnosticSanitizer.SanitizeText(ex.Message, "AI 接口连通性检测失败，请检查网络或配置。");
                }
                return false;
            }
            finally
            {
                if (ReferenceEquals(_aiProbeCts, cts))
                {
                    _aiProbeCts = null;
                    _isAiConnectionProbing = false;
                }
                cts.Dispose();
                UpdateAiSendAvailabilityUi();
            }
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
            }
            else
            {
                AiAssistantSplitter.Visibility = Visibility.Collapsed;
                AiAssistantPanel.Visibility = Visibility.Collapsed;
                AiAssistantSplitterCol.Width = new GridLength(0);
                AiAssistantPanelCol.MinWidth = 0;
                AiAssistantPanelCol.Width = new GridLength(0);
            }

            UpdateAiAssistantToggleButtonVisualState();
            RefreshAiContextSummary();
        }

        private void UpdateAiAssistantToggleButtonVisualState()
        {
            if (AiAssistantToggleBtn == null)
            {
                return;
            }

            var probing = _isAiConnectionProbing;
            var verified = !probing && _aiSettings.IsConnectionVerified;
            var hasProbeError = !probing && !verified && !string.IsNullOrWhiteSpace(_lastAiProbeError);
            var expanded = _isAiPanelExpanded;

            string bgHex;
            string borderHex;
            string iconHex;
            string textHex;
            string tooltip;

            if (probing)
            {
                bgHex = expanded ? "#DBEAFE" : "#EFF6FF";
                borderHex = expanded ? "#2563EB" : "#93C5FD";
                iconHex = expanded ? "#1D4ED8" : "#2563EB";
                textHex = expanded ? "#1E40AF" : "#1D4ED8";
                tooltip = $"正在检测 AI 接口连通性（{_aiSettings.Model}）— 点击展开或折叠右侧面板";
            }
            else if (verified)
            {
                bgHex = expanded ? "#DBEAFE" : "#EFF6FF";
                borderHex = expanded ? "#0066CC" : "#93C5FD";
                iconHex = expanded ? "#0055AA" : "#0066CC";
                textHex = expanded ? "#0055AA" : "#0066CC";
                tooltip = $"AI 标签助手已就绪（{_aiSettings.Model}）— 点击展开或折叠右侧面板";
            }
            else if (hasProbeError)
            {
                bgHex = expanded ? "#FEE2E2" : "#FEF2F2";
                borderHex = expanded ? "#DC2626" : "#FCA5A5";
                iconHex = expanded ? "#B91C1C" : "#DC2626";
                textHex = "#991B1B";
                tooltip = "AI 标签助手不可用（连通检测失败）— 点击展开面板查看或重测";
            }
            else
            {
                bgHex = expanded ? "#E2E8F0" : "#F3F6FA";
                borderHex = expanded ? "#94A3B8" : "#CBD5E1";
                iconHex = expanded ? "#64748B" : "#94A3B8";
                textHex = expanded ? "#475569" : "#64748B";
                tooltip = _aiSettings.IsConfigured
                    ? "AI 标签助手不可用（尚未测试通过）— 点击展开面板完成连通测试"
                    : "AI 标签助手不可用（尚未配置接口）— 点击展开面板进行配置";
            }

            AiAssistantToggleBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
            AiAssistantToggleBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(borderHex));
            AiAssistantToggleBtn.ToolTip = tooltip;

            if (AiAssistantToggleIcon != null)
            {
                AiAssistantToggleIcon.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(iconHex));
            }

            if (AiAssistantToggleText != null)
            {
                AiAssistantToggleText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(textHex));
            }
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
            AiContextTemplateText.Text = $"当前会话：{name}（{tpl.Page.LabelWidthMm:0.##}×{tpl.Page.LabelHeightMm:0.##} mm）";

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

        internal void SetAiHistoryStoreForTest(string tempHistoryDir)
        {
            _aiHistoryStore = new AiChatHistoryStore(tempHistoryDir);
        }

        private void OnToggleAiHistoryClick(object sender, RoutedEventArgs e)
        {
            if (AiHistoryPanel == null) return;
            var willShow = AiHistoryPanel.Visibility != Visibility.Visible;
            AiHistoryPanel.Visibility = willShow ? Visibility.Visible : Visibility.Collapsed;
            if (willShow)
            {
                RefreshAiHistoryListUi();
            }
        }

        private void OnAiHistoryFilterCurrentClick(object sender, RoutedEventArgs e)
        {
            _aiHistoryFilterCurrentOnly = true;
            RefreshAiHistoryListUi();
        }

        private void OnAiHistoryFilterAllClick(object sender, RoutedEventArgs e)
        {
            _aiHistoryFilterCurrentOnly = false;
            RefreshAiHistoryListUi();
        }

        private void RefreshAiHistoryListUi()
        {
            if (AiHistoryListPanel == null) return;
            AiHistoryListPanel.Children.Clear();

            if (AiHistoryFilterCurrentBtn != null && AiHistoryFilterAllBtn != null)
            {
                AiHistoryFilterCurrentBtn.FontWeight = _aiHistoryFilterCurrentOnly ? FontWeights.SemiBold : FontWeights.Normal;
                AiHistoryFilterAllBtn.FontWeight = !_aiHistoryFilterCurrentOnly ? FontWeights.SemiBold : FontWeights.Normal;
            }

            var all = _aiHistoryStore.LoadAll();
            var currentTplId = _currentLoaded?.Template?.TemplateId.ToString("D") ?? string.Empty;
            var filtered = _aiHistoryFilterCurrentOnly && !string.IsNullOrWhiteSpace(currentTplId)
                ? all.Where(s => string.Equals(s.TemplateId, currentTplId, StringComparison.OrdinalIgnoreCase)).ToList()
                : all;

            if (filtered.Count == 0)
            {
                AiHistoryListPanel.Children.Add(new TextBlock
                {
                    Text = _aiHistoryFilterCurrentOnly ? "当前模板暂无历史对话（可切至「全部历史」查看）" : "暂无历史对话记录",
                    FontSize = 11,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B")),
                    Margin = new Thickness(4, 6, 4, 6)
                });
                return;
            }

            foreach (var rec in filtered.Take(25))
            {
                var captured = rec;
                var row = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 5, 6, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = Cursors.Hand
                };
                var dock = new DockPanel();

                var delBtn = new Button
                {
                    Content = "×",
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    FontSize = 12,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8")),
                    ToolTip = "删除该历史记录",
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                delBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    _aiHistoryStore.DeleteSession(captured.SessionId);
                    RefreshAiHistoryListUi();
                };
                DockPanel.SetDock(delBtn, Dock.Right);
                dock.Children.Add(delBtn);

                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = captured.Title,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var localTime = captured.UpdatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm");
                info.Children.Add(new TextBlock
                {
                    Text = $"{captured.TemplateName} · {captured.Messages.Count} 条 · {localTime}",
                    FontSize = 10,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B")),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                dock.Children.Add(info);
                row.Child = dock;

                row.MouseLeftButtonUp += (_, _) =>
                {
                    RestorePersistedAiSession(captured);
                    if (AiHistoryPanel != null) AiHistoryPanel.Visibility = Visibility.Collapsed;
                };
                AiHistoryListPanel.Children.Add(row);
            }
        }

        internal void RestorePersistedAiSession(AiPersistedSessionRecord record)
        {
            if (record == null) return;
            _currentAiSession.PersistedSessionId = record.SessionId;
            _currentAiSession.CreatedAtUtc = record.CreatedAtUtc;
            _currentAiSession.ConversationHistory.Clear();
            _currentAiSession.PersistedMessages.Clear();
            _currentAiSession.MessageVisuals.Clear();
            _currentAiSession.HasInitializedWelcome = true;

            if (AiChatMessagesPanel != null)
            {
                AiChatMessagesPanel.Children.Clear();
            }

            foreach (var msg in record.Messages)
            {
                _currentAiSession.PersistedMessages.Add(msg);
                _currentAiSession.ConversationHistory.Add(new AiConversationTurn { Role = msg.Role, Content = msg.Text });

                if (msg.Role == "user")
                {
                    var badgeItems = msg.AttachmentBadges.Select(b => new AiAttachmentItem { FileName = b, Kind = AiAttachmentKind.DataSampleFile }).ToList();
                    AppendAiUserBubble(msg.Text, badgeItems);
                }
                else
                {
                    var restoredProposal = new AiEditProposal
                    {
                        Succeeded = true,
                        ActionKind = AiProposedActionKind.MessageOnly,
                        AssistantMessage = string.IsNullOrWhiteSpace(msg.SummaryBadge)
                            ? msg.Text
                            : $"{msg.Text}\n\n> {msg.SummaryBadge}"
                    };
                    var bubble = BuildAiProposalBubble(restoredProposal, autoApplied: false, autoCreatedCount: 0);
                    AddAiVisualToSession(_currentAiSession, bubble);
                }
            }

            AiChatScrollViewer?.ScrollToEnd();
        }

        private void PersistAiSession(AiTabSessionState session, string templateId, string templateName)
        {
            if (session == null || session.PersistedMessages.Count == 0) return;
            if (_suppressModalDialogs && _aiHistoryStore == null) return;

            var firstUserMsg = session.PersistedMessages.FirstOrDefault(m => m.Role == "user")?.Text ?? "AI 对话";
            var title = firstUserMsg.Replace("\r", " ").Replace("\n", " ").Trim();
            if (title.Length > 28) title = title.Substring(0, 28) + "...";

            _aiHistoryStore.UpsertSession(new AiPersistedSessionRecord
            {
                SessionId = session.PersistedSessionId,
                Title = string.IsNullOrWhiteSpace(title) ? "AI 对话" : title,
                TemplateId = templateId,
                TemplateName = string.IsNullOrWhiteSpace(templateName) ? "未命名模板" : templateName,
                CreatedAtUtc = session.CreatedAtUtc,
                UpdatedAtUtc = DateTime.UtcNow,
                Messages = session.PersistedMessages.ToList()
            });
        }

        private void OnAiNewChatClick(object sender, RoutedEventArgs e)
        {
            _currentAiSession.PersistedSessionId = Guid.NewGuid().ToString("N");
            _currentAiSession.CreatedAtUtc = DateTime.UtcNow;
            _currentAiSession.PersistedMessages.Clear();
            _aiConversationHistory.Clear();
            _pendingAiAttachments.Clear();
            LastAiProposalForTest = null;
            RefreshPendingAttachmentsUi();
            RenderAiWelcomeCard();
        }

        internal int AiSettingsOpenAttemptCountForTest { get; private set; }

        private void OnOpenAiSettingsClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode)
            {
                return;
            }

            AiSettingsOpenAttemptCountForTest++;
            if (_suppressModalDialogs)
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
                    CancelAiConnectionProbe();
                    _lastAiProbeError = null;
                    _aiSettings = dialog.SavedSettings.Clone();
                    if (AiIncludeSnapshotCheck != null)
                    {
                        AiIncludeSnapshotCheck.IsChecked = _aiSettings.IncludeCanvasSnapshotDefault;
                    }
                    UpdateAiSendAvailabilityUi();
                    StatusBarText.Text = _aiSettings.IsConnectionVerified
                        ? $"已保存 AI 配置（{_aiSettings.Model} 已连通）。"
                        : "已保存 AI 配置（尚未测试通过，请先点击「测试连接」以启用发送）。";
                }
                catch (LabelCraftException ex)
                {
                    AppendAiSystemNotice(AiDiagnosticSanitizer.SanitizeText(ex.Message, "保存 AI 配置失败。"), isError: true);
                }
            }
        }

        private void OnAiIncludeSnapshotChanged(object sender, RoutedEventArgs e)
        {
            if (AiIncludeSnapshotCheck == null) return;
            _aiSettings.IncludeCanvasSnapshotDefault = AiIncludeSnapshotCheck.IsChecked == true;
            try
            {
                _configService.SaveAiSettings(_aiSettings);
            }
            catch
            {
                // Keep in-memory preference even if disk config save fails transiently.
            }
        }

        private async void OnAiAttachClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_isDesignMode || _suppressModalDialogs) return;
                var dlg = new OpenFileDialog
                {
                    Title = "添加附件（图片 / PDF / Word / Excel / 数据样本 / BarTender 模板）",
                    Multiselect = true,
                    Filter = "所有支持的文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.pdf;*.docx;*.xlsx;*.btw;*.xml;*.csv;*.txt;*.json;*.lcf;*.albl)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.pdf;*.docx;*.xlsx;*.btw;*.xml;*.csv;*.txt;*.json;*.lcf;*.albl|办公文档 (*.pdf;*.docx;*.xlsx)|*.pdf;*.docx;*.xlsx|图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|BarTender 模板 (*.btw;*.xml)|*.btw;*.xml|数据样本与标签 (*.csv;*.txt;*.json;*.lcf;*.albl)|*.csv;*.txt;*.json;*.lcf;*.albl|所有文件 (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    foreach (var path in dlg.FileNames)
                    {
                        await AddAttachmentFileAsync(path, preferredImageKind: null);
                    }
                }
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("添加附件", ex);
            }
        }

        internal DragDropEffects EvaluateAiPanelFileDropDragOver(string[]? files)
        {
            if (TemplateFileDropService.HasTemplateFiles(files))
            {
                return DragDropEffects.Copy;
            }

            return _isDesignMode && files != null
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        }

        internal async Task<bool> HandleAiPanelFileDropAsync(string[]? files)
        {
            if (TemplateFileDropService.HasTemplateFiles(files))
            {
                await OpenDroppedTemplateFilesAsync(files);
                return true;
            }

            if (!_isDesignMode || files == null)
            {
                return false;
            }

            foreach (var file in files)
            {
                await AddAttachmentFileAsync(file, AiAttachmentKind.ReferenceImage);
            }

            return true;
        }

        private void OnAiPanelDragOver(object sender, DragEventArgs e)
        {
            var files = TryExtractFileDropPaths(e.Data);
            var effect = EvaluateAiPanelFileDropDragOver(files);
            e.Effects = effect;
            if (effect != DragDropEffects.None)
            {
                e.Handled = true;
            }
        }

        private async void OnAiPanelDrop(object sender, DragEventArgs e)
        {
            try
            {
                var files = TryExtractFileDropPaths(e.Data);
                if (TemplateFileDropService.HasTemplateFiles(files) || (_isDesignMode && files != null))
                {
                    e.Handled = true;
                    await HandleAiPanelFileDropAsync(files);
                }
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("拖拽附件", ex);
            }
        }

        private async void OnAiPanelPreviewKeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (!_isDesignMode || !_isAiPanelExpanded)
                {
                    return;
                }

                // If focus is inside AiPromptInputBox, its own PreviewKeyDown / Pasting handler handles it.
                if (AiPromptInputBox != null && AiPromptInputBox.IsKeyboardFocusWithin)
                {
                    return;
                }

                var isPasteShortcut =
                    (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control) ||
                    (e.Key == Key.Insert && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);

                if (isPasteShortcut && HasClipboardAttachmentData())
                {
                    e.Handled = true;
                    await TryPasteAiAttachmentsFromClipboardAsync();
                }
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("粘贴附件", ex);
            }
        }

        private async void OnAiPromptInputPasting(object sender, DataObjectPastingEventArgs e)
        {
            try
            {
                if (!_isDesignMode || e.SourceDataObject == null)
                {
                    return;
                }

                if (HasAttachmentData(e.SourceDataObject))
                {
                    e.CancelCommand();
                    e.Handled = true;
                    await TryPasteAiAttachmentsFromDataObjectAsync(e.SourceDataObject);
                }
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("粘贴附件", ex);
            }
        }

        internal Func<ModifierKeys> KeyboardModifiersProviderForTest { get; set; } = () => Keyboard.Modifiers;

        private async void OnAiPromptInputPreviewKeyDown(object sender, KeyEventArgs e)
        {
            await HandleAiPromptPreviewKeyDownAsync(e, KeyboardModifiersProviderForTest());
        }

        internal async Task HandleAiPromptPreviewKeyDownAsync(KeyEventArgs e, ModifierKeys modifiers)
        {
            try
            {
                if (!_isDesignMode)
                {
                    return;
                }

                // Do not intercept Enter during IME composition (e.g., Chinese Pinyin selection).
                if (e.Key == Key.ImeProcessed)
                {
                    return;
                }

                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (HandleAiPromptEnterKey(modifiers))
                    {
                        await SendAiPromptFromUiAsync();
                    }
                    return;
                }

                var isPasteShortcut =
                    (e.Key == Key.V && (modifiers & ModifierKeys.Control) == ModifierKeys.Control) ||
                    (e.Key == Key.Insert && (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);

                if (isPasteShortcut && HasClipboardAttachmentData())
                {
                    e.Handled = true;
                    await TryPasteAiAttachmentsFromClipboardAsync();
                }
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("快捷键操作", ex);
            }
        }

        internal bool HandleAiPromptEnterKey(ModifierKeys modifiers)
        {
            var isShiftNewLine = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift
                                 && (modifiers & ModifierKeys.Control) == 0
                                 && (modifiers & ModifierKeys.Alt) == 0;
            if (isShiftNewLine)
            {
                // WPF TextBox does not bind Shift+Enter to line breaks by default; insert explicitly.
                InsertNewLineAtAiPromptCaret();
                return false;
            }

            return true;
        }

        internal void InsertNewLineAtAiPromptCaret()
        {
            if (AiPromptInputBox == null || AiPromptInputBox.IsReadOnly)
            {
                return;
            }

            var selectionStart = AiPromptInputBox.SelectionStart;
            AiPromptInputBox.SelectedText = Environment.NewLine;
            var nextCaret = selectionStart + Environment.NewLine.Length;
            AiPromptInputBox.Select(nextCaret, 0);
            var lineIndex = AiPromptInputBox.GetLineIndexFromCharacterIndex(nextCaret);
            if (lineIndex >= 0)
            {
                AiPromptInputBox.ScrollToLine(lineIndex);
            }
        }

        private static bool HasClipboardAttachmentData()
        {
            try
            {
                var dataObj = Clipboard.GetDataObject();
                return HasAttachmentData(dataObj) || Clipboard.ContainsFileDropList() || Clipboard.ContainsImage();
            }
            catch
            {
                return false;
            }
        }

        private static bool HasAttachmentData(IDataObject? dataObject)
        {
            if (dataObject == null)
            {
                return false;
            }

            try
            {
                return dataObject.GetDataPresent(DataFormats.FileDrop)
                       || dataObject.GetDataPresent("PNG")
                       || dataObject.GetDataPresent(DataFormats.Bitmap);
            }
            catch
            {
                return false;
            }
        }

        internal async Task<bool> TryPasteAiAttachmentsFromClipboardAsync()
        {
            if (!_isDesignMode)
            {
                return false;
            }

            try
            {
                var dataObj = Clipboard.GetDataObject();
                if (await TryPasteAiAttachmentsFromDataObjectAsync(dataObj))
                {
                    return true;
                }

                if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList();
                    var added = false;
                    foreach (string? file in list)
                    {
                        if (!string.IsNullOrWhiteSpace(file))
                        {
                            added |= await AddAttachmentFileAsync(file!, AiAttachmentKind.ReferenceImage);
                        }
                    }

                    return added;
                }

                if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var pngBytes = EncodeBitmapSourceToPng(img);
                        var name = NextClipboardImageFileName();
                        return AddImageAttachmentBytes(name, pngBytes, AiAttachmentKind.ReferenceImage);
                    }
                }
            }
            catch (Exception ex)
            {
                var safeMsg = AiDiagnosticSanitizer.SanitizeText(ex.Message, "读取剪贴板附件失败，请重试。");
                AppendAiSystemNotice(safeMsg, isError: true);
            }

            return false;
        }

        internal async Task<bool> TryPasteAiAttachmentsFromDataObjectAsync(IDataObject? dataObject)
        {
            if (!_isDesignMode || dataObject == null)
            {
                return false;
            }

            try
            {
                // 1. Files copied from Explorer (images, .btw/.xml, .csv/.txt/.json/.albl)
                if (dataObject.GetDataPresent(DataFormats.FileDrop) &&
                    dataObject.GetData(DataFormats.FileDrop) is string[] files &&
                    files.Length > 0)
                {
                    var added = false;
                    foreach (var file in files)
                    {
                        if (!string.IsNullOrWhiteSpace(file))
                        {
                            added |= await AddAttachmentFileAsync(file, AiAttachmentKind.ReferenceImage);
                        }
                    }

                    return added;
                }

                // 2. Raw PNG stream (WeChat / browsers / modern screenshot tools)
                if (dataObject.GetDataPresent("PNG"))
                {
                    var rawPng = dataObject.GetData("PNG");
                    byte[]? pngBytes = rawPng switch
                    {
                        MemoryStream ms => ms.ToArray(),
                        Stream s => ReadStreamBytes(s),
                        byte[] arr => arr,
                        _ => null
                    };

                    if (pngBytes != null && pngBytes.Length > 0)
                    {
                        return AddImageAttachmentBytes(NextClipboardImageFileName(), pngBytes, AiAttachmentKind.ReferenceImage);
                    }
                }

                // 3. Standard BitmapSource (Win+Shift+S / PrtSc)
                if (dataObject.GetDataPresent(DataFormats.Bitmap) &&
                    dataObject.GetData(DataFormats.Bitmap) is BitmapSource bmp)
                {
                    var pngBytes = EncodeBitmapSourceToPng(bmp);
                    return AddImageAttachmentBytes(NextClipboardImageFileName(), pngBytes, AiAttachmentKind.ReferenceImage);
                }
            }
            catch (Exception ex)
            {
                var safeMsg = AiDiagnosticSanitizer.SanitizeText(ex.Message, "粘贴附件失败，请重试。");
                AppendAiSystemNotice(safeMsg, isError: true);
            }

            return false;
        }

        private string NextClipboardImageFileName()
        {
            var seq = Interlocked.Increment(ref _clipboardImageSequence);
            return $"clipboard-{seq}.png";
        }

        private static byte[] ReadStreamBytes(Stream stream)
        {
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }

            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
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
            catch (LabelCraftException ex)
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
            catch (LabelCraftException ex)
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
                if ((item.Kind == AiAttachmentKind.ReferenceImage || item.Kind == AiAttachmentKind.EmbeddedImageAsset)
                    && item.ImageBytes != null && item.ImageBytes.Length > 0)
                {
                    var thumb = CreateImageThumbnailVisual(item.ImageBytes, item.FileName, maxWidth: 36, maxHeight: 26);
                    if (thumb != null)
                    {
                        thumb.Margin = new Thickness(0, 0, 6, 0);
                        row.Children.Add(thumb);
                    }
                }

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
            catch (LabelCraftException ex)
            {
                AppendAiSystemNotice(AiDiagnosticSanitizer.SanitizeText(ex.Message, "切换图片用途失败。"), isError: true);
            }
        }

        private async void OnAiSendClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await SendAiPromptFromUiAsync();
            }
            catch (Exception ex)
            {
                ReportAiUnexpectedErrorToDialog("发送 AI 请求", ex);
            }
        }

        internal async Task<AiEditProposal?> SendAiPromptFromUiAsync(string? overridePrompt = null, bool autoApply = true)
        {
            if (!_isDesignMode || _isAiRequestInFlight)
            {
                return null;
            }

            if (_isAiConnectionProbing)
            {
                AppendAiSystemNotice("正在检测 AI 接口连通性，请稍候片刻再发送。", isError: false);
                return null;
            }

            if (!_aiSettings.IsConnectionVerified)
            {
                UpdateAiSendAvailabilityUi();
                AppendAiSystemNotice("AI 接口尚未测试通过，请先点击右上角设置完成「测试连接」并保存后再发送。", isError: true);
                return null;
            }

            var prompt = overridePrompt ?? (AiPromptInputBox?.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(prompt) && _pendingAiAttachments.Count == 0)
            {
                AppendAiSystemNotice("请输入修改指令，或添加图片 / PDF / Word / Excel / 样本 / .btw 模板后再发送。", isError: false);
                return null;
            }

            if (string.IsNullOrWhiteSpace(prompt) && _pendingAiAttachments.Any(a => a.Kind == AiAttachmentKind.DocumentFile))
            {
                prompt = "请解读上传的文档内容，并提取可用于标签设计的尺寸、字段、固定文本、条码与排版要求。";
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

            var requestSession = _currentAiSession;
            _isAiRequestInFlight = true;
            if (AiSendBtn != null) AiSendBtn.IsEnabled = false;
            var showDetails = _aiSettings.ShowProcessingDetails;
            StackPanel? liveTracePanel = null;
            var loadingBanner = showDetails
                ? AppendAiLiveProgressCard(requestSession, out liveTracePanel)
                : AppendAiSystemNotice("AI 正在生成方案并进行 LabelValidator 校验...", isError: false);

            _aiRequestCts?.Cancel();
            _aiRequestCts?.Dispose();
            _aiRequestCts = new CancellationTokenSource();

            Action<string>? onProgress = null;
            if (showDetails && liveTracePanel != null)
            {
                var capturedPanel = liveTracePanel;
                onProgress = stepLine =>
                {
                    if (string.IsNullOrWhiteSpace(stepLine)) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            capturedPanel.Children.Add(new TextBlock
                            {
                                Text = "• " + stepLine,
                                FontSize = 11,
                                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569")),
                                TextWrapping = TextWrapping.Wrap,
                                Margin = new Thickness(0, 2, 0, 0)
                            });
                            if (ReferenceEquals(requestSession, _currentAiSession))
                            {
                                AiChatScrollViewer?.ScrollToEnd();
                            }
                        }
                        catch
                        {
                        }
                    });
                };
            }

            try
            {
                var proposal = await _aiAssistantService.GenerateProposalAsync(
                    prompt,
                    context,
                    _aiSettings,
                    _aiRequestCts.Token,
                    onProgress);

                _aiProposalBindings.AddOrUpdate(proposal, requestBinding);
                requestSession.LastProposal = proposal;

                RemoveAiVisualFromSession(requestSession, loadingBanner);

                var autoAppliedSingle = false;
                var autoCreatedTabsCount = 0;
                if (autoApply && proposal.CanApply)
                {
                    if (proposal.ActionKind == AiProposedActionKind.MultiTemplates)
                    {
                        autoCreatedTabsCount = CreateTemplateTabsFromAiProposal(proposal, singleItem: null);
                    }
                    else if (ReferenceEquals(requestSession, _currentAiSession))
                    {
                        autoAppliedSingle = TryApplyAiProposal(proposal);
                    }
                }

                if (!string.IsNullOrWhiteSpace(prompt))
                {
                    requestSession.ConversationHistory.Add(new AiConversationTurn { Role = "user", Content = prompt });
                    requestSession.PersistedMessages.Add(new AiPersistedMessageRecord
                    {
                        Role = "user",
                        Text = prompt,
                        AttachmentBadges = attachmentsSnapshot.Select(a => a.DisplayBadgeText).ToList(),
                        TimestampUtc = DateTime.UtcNow
                    });
                }
                if (!string.IsNullOrWhiteSpace(proposal.AssistantMessage))
                {
                    requestSession.ConversationHistory.Add(new AiConversationTurn { Role = "assistant", Content = proposal.AssistantMessage });
                    var summaryBadge = autoAppliedSingle
                        ? "已自动应用到画布"
                        : (autoCreatedTabsCount > 0 ? $"已自动新建 {autoCreatedTabsCount} 个标签页" : null);
                    requestSession.PersistedMessages.Add(new AiPersistedMessageRecord
                    {
                        Role = "assistant",
                        Text = proposal.AssistantMessage,
                        SummaryBadge = summaryBadge,
                        TimestampUtc = DateTime.UtcNow
                    });
                }

                PersistAiSession(
                    requestSession,
                    requestBinding.TemplateId?.ToString("D") ?? string.Empty,
                    context.CurrentTemplate?.Name ?? "未命名模板");

                var proposalBubble = BuildAiProposalBubble(proposal, autoAppliedSingle, autoCreatedTabsCount);
                AddAiVisualToSession(requestSession, proposalBubble);
                return proposal;
            }
            catch (OperationCanceledException)
            {
                RemoveAiVisualFromSession(requestSession, loadingBanner);
                AppendAiSystemNotice("已取消本次 AI 请求。", isError: false);
                return null;
            }
            catch (Exception ex)
            {
                RemoveAiVisualFromSession(requestSession, loadingBanner);
                var safeErr = AiDiagnosticSanitizer.SanitizeText(ex.Message, "AI 请求处理异常，请重试。");
                _logger.LogError("AiAssistant", "INTERNAL_ERROR", $"Unhandled exception in SendAiPromptFromUiAsync: {safeErr}");
                AppendAiSystemNotice($"AI 处理失败：{safeErr}", isError: true);
                return null;
            }
            finally
            {
                _isAiRequestInFlight = false;
                UpdateAiSendAvailabilityUi();
                AiChatScrollViewer?.ScrollToEnd();
            }
        }

        internal bool IsAiSendEnabledForTest => AiSendBtn?.IsEnabled == true;

        private void UpdateAiSendAvailabilityUi()
        {
            var probing = _isAiConnectionProbing;
            var verified = !probing && _aiSettings.IsConnectionVerified;

            if (AiSendBtn != null)
            {
                AiSendBtn.IsEnabled = verified && !_isAiRequestInFlight;
            }

            if (AiConnectionGateBanner != null)
            {
                AiConnectionGateBanner.Visibility = verified ? Visibility.Collapsed : Visibility.Visible;
            }

            if (AiRetryProbeBtn != null)
            {
                AiRetryProbeBtn.Visibility = !probing && _aiSettings.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
            }

            if (AiConnectionGateText != null)
            {
                if (probing)
                {
                    AiConnectionGateText.Text = $"正在检测 AI 接口连通性（{_aiSettings.Model}）...";
                }
                else if (!string.IsNullOrWhiteSpace(_lastAiProbeError))
                {
                    AiConnectionGateText.Text = $"连通检测失败：{_lastAiProbeError}";
                }
                else if (_aiSettings.IsConfigured)
                {
                    AiConnectionGateText.Text = "AI 接口尚未测试通过，请点击「重测」或在设置中完成「测试连接」后使用发送功能。";
                }
                else
                {
                    AiConnectionGateText.Text = "AI 接口尚未配置，请点击「去配置」完成接口设置与连通测试。";
                }
            }

            if (AiConnectionStatusPill != null && AiConnectionStatusText != null)
            {
                if (probing)
                {
                    AiConnectionStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF6FF"));
                    AiConnectionStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#93C5FD"));
                    AiConnectionStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0055AA"));
                    AiConnectionStatusText.Text = "● 检测连通性...";
                }
                else if (verified)
                {
                    AiConnectionStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCFCE7"));
                    AiConnectionStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#86EFAC"));
                    AiConnectionStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));
                    AiConnectionStatusText.Text = $"● {_aiSettings.Model} · 已连通";
                }
                else
                {
                    AiConnectionStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
                    AiConnectionStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FECACA"));
                    AiConnectionStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B"));
                    AiConnectionStatusText.Text = !string.IsNullOrWhiteSpace(_lastAiProbeError)
                        ? "● 连通失败"
                        : (_aiSettings.IsConfigured ? "● 未测试通过" : "● 未配置");
                }
            }

            UpdateAiAssistantToggleButtonVisualState();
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
            var backupTemplate = TemplateEditingHelper.CloneTemplate(_currentLoaded.Template);
            var backupAssets = TemplateEditingHelper.CloneAssets(_currentLoaded.Assets);
            _undoRedo.PushSnapshot(_currentLoaded.Template, _currentLoaded.Assets);

            try
            {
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
            }
            catch (Exception ex)
            {
                // Rollback to pre-apply snapshot so a malformed AI proposal never corrupts or crashes the designer.
                binding.IsApplied = false;
                _currentLoaded.Template = backupTemplate;
                _currentLoaded.Assets.Clear();
                foreach (var kv in backupAssets)
                {
                    _currentLoaded.Assets[kv.Key] = kv.Value;
                }
                try { BindLoadedTemplateToUi(); } catch { }
                ReportAiUnexpectedErrorToDialog("应用 AI 方案到画布", ex);
                return false;
            }

            if (proposal.PrimaryReferenceUnderlayPng != null && proposal.PrimaryReferenceUnderlayPng.Length > 0)
            {
                SetActiveTabReferenceUnderlay(proposal.PrimaryReferenceUnderlayPng, showImmediately: false);
            }

            var refineParts = new List<string>();
            if (proposal.VisualRefinementApplied) refineParts.Add("双图视觉精修");
            if (proposal.PixelAlignedElementCount > 0) refineParts.Add($"自动像素吸附对齐 {proposal.PixelAlignedElementCount} 项");
            var refineTag = refineParts.Count > 0 ? $"（已完成 {string.Join(" + ", refineParts)}）" : string.Empty;
            var underlayHint = proposal.PrimaryReferenceUnderlayPng != null && proposal.PrimaryReferenceUnderlayPng.Length > 0
                ? " · 已关联参考底图，可点工具栏「参考底图」对照核验"
                : string.Empty;
            StatusBarText.Text = $"已将 AI 变更应用到画布{refineTag}（尚未写盘保存，按 Ctrl+Z 可一键回退{underlayHint}）。";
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
                    new LabelCraft.Rendering.RenderOptions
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

        internal int CreateTemplateTabsFromAiProposal(AiEditProposal? proposal, AiCandidateTemplateItem? singleItem = null)
        {
            if (!_isDesignMode || proposal == null || proposal.ActionKind != AiProposedActionKind.MultiTemplates)
            {
                return 0;
            }

            var targets = singleItem != null
                ? (singleItem.CanCreate ? new List<AiCandidateTemplateItem> { singleItem } : new List<AiCandidateTemplateItem>())
                : proposal.CandidateTemplates.Where(t => t.CanCreate).ToList();

            if (targets.Count == 0)
            {
                return 0;
            }

            var createdCount = 0;
            var firstNewIndex = -1;
            foreach (var item in targets)
            {
                if (item.CandidateTemplate == null) continue;
                var idxBefore = _openTabs.Count;
                if (OpenTemplateInNewTabFromAi(item.CandidateTemplate, item.CandidateAssets, activateTab: false))
                {
                    if (firstNewIndex < 0) firstNewIndex = idxBefore;
                    createdCount++;
                }
            }

            if (firstNewIndex >= 0 && firstNewIndex < _openTabs.Count)
            {
                SwitchToTab(firstNewIndex);
            }

            StatusBarText.Text = $"已新建 {createdCount} 个 AI 标签页（均为内存草稿，按 Ctrl+S 各自保存）。";
            return createdCount;
        }

        private void AddAiVisualToSession(AiTabSessionState session, UIElement? visual)
        {
            if (visual == null) return;
            if (ReferenceEquals(session, _currentAiSession) && AiChatMessagesPanel != null)
            {
                AiChatMessagesPanel.Children.Add(visual);
                AiChatScrollViewer?.ScrollToEnd();
            }
            else
            {
                session.MessageVisuals.Add(visual);
            }
        }

        private void RemoveAiVisualFromSession(AiTabSessionState session, UIElement? visual)
        {
            if (visual == null) return;
            if (ReferenceEquals(session, _currentAiSession) && AiChatMessagesPanel != null)
            {
                AiChatMessagesPanel.Children.Remove(visual);
            }
            else
            {
                session.MessageVisuals.Remove(visual);
            }
        }

        private void RenderAiWelcomeCard()
        {
            if (AiChatMessagesPanel == null)
            {
                return;
            }

            _currentAiSession.HasInitializedWelcome = true;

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
                if ((att.Kind == AiAttachmentKind.ReferenceImage || att.Kind == AiAttachmentKind.EmbeddedImageAsset)
                    && att.ImageBytes != null && att.ImageBytes.Length > 0)
                {
                    var imgCard = new Border
                    {
                        Background = Brushes.White,
                        BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6),
                        Margin = new Thickness(0, 0, 0, 6),
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    var imgStack = new StackPanel();
                    var thumb = CreateImageThumbnailVisual(att.ImageBytes, att.FileName, maxWidth: 220, maxHeight: 140);
                    if (thumb != null)
                    {
                        thumb.Margin = new Thickness(0, 0, 0, 4);
                        imgStack.Children.Add(thumb);
                    }
                    imgStack.Children.Add(new TextBlock
                    {
                        Text = att.DisplayBadgeText + "（点击查看大图）",
                        FontSize = 10.5,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"))
                    });
                    imgCard.Child = imgStack;
                    stack.Children.Add(imgCard);
                    continue;
                }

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

        private Border? CreateImageThumbnailVisual(byte[] imageBytes, string title, double maxWidth, double maxHeight)
        {
            try
            {
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(imageBytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();

                var img = new Image
                {
                    Source = bmp,
                    Stretch = Stretch.Uniform,
                    MaxWidth = maxWidth,
                    MaxHeight = maxHeight
                };
                System.Windows.Media.RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

                var frame = new Border
                {
                    Child = img,
                    CornerRadius = new CornerRadius(4),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCE3EC")),
                    BorderThickness = new Thickness(1),
                    Background = Brushes.White,
                    ClipToBounds = true,
                    Cursor = Cursors.Hand,
                    ToolTip = $"{title} — 点击查看大图"
                };
                frame.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ShowImageLightboxDialog(bmp, title);
                };
                return frame;
            }
            catch
            {
                return null;
            }
        }

        private void ShowImageLightboxDialog(BitmapSource image, string title)
        {
            if (_suppressModalDialogs) return;

            var viewer = new Window
            {
                Title = string.IsNullOrWhiteSpace(title) ? "图片预览" : $"图片预览 — {title}",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(920, Math.Max(420, image.PixelWidth + 60)),
                Height = Math.Min(680, Math.Max(320, image.PixelHeight + 90)),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
            };

            var imgControl = new Image
            {
                Source = image,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(16)
            };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(imgControl, BitmapScalingMode.HighQuality);
            viewer.Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = imgControl
            };
            viewer.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    viewer.Close();
                }
            };
            viewer.ShowDialog();
        }

        private UIElement AppendAiLiveProgressCard(AiTabSessionState targetSession, out StackPanel stepsPanel)
        {
            var card = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 8, 10)
            };

            var root = new StackPanel();
            root.Children.Add(new TextBlock
            {
                Text = "AI 正在处理（实时明细）...",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                Margin = new Thickness(0, 0, 0, 4)
            });

            stepsPanel = new StackPanel();
            root.Children.Add(stepsPanel);
            card.Child = root;

            AddAiVisualToSession(targetSession, card);
            return card;
        }

        private UIElement BuildAiProposalBubble(AiEditProposal proposal, bool autoApplied = false, int autoCreatedCount = 0)
        {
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

            var renderedIntro = Services.MarkdownMessageRenderer.CreateMessageView(introText);
            if (renderedIntro is FrameworkElement fe)
            {
                fe.Margin = new Thickness(0, 0, 0, 8);
            }
            stack.Children.Add(renderedIntro);

            // Optional collapsible processing details when ShowProcessingDetails is enabled in AI settings
            if (_aiSettings.ShowProcessingDetails && proposal.ProcessingTrace != null && proposal.ProcessingTrace.Count > 0)
            {
                var elapsedSec = proposal.ElapsedMs > 0 ? $"{proposal.ElapsedMs / 1000.0:0.1}s" : "0.0s";
                var traceBorder = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC")),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var traceList = new StackPanel { Margin = new Thickness(2, 5, 0, 2) };
                foreach (var line in proposal.ProcessingTrace)
                {
                    traceList.Children.Add(new TextBlock
                    {
                        Text = "• " + line,
                        FontSize = 11,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569")),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 1.5, 0, 1.5)
                    });
                }

                var expander = new Expander
                {
                    Header = new TextBlock
                    {
                        Text = $"处理明细（{proposal.ProcessingTrace.Count} 步 · {elapsedSec}）",
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155"))
                    },
                    IsExpanded = false,
                    Content = traceList
                };
                traceBorder.Child = expander;
                stack.Children.Add(traceBorder);
            }

            // Multi-label batch card (mode = multi_templates)
            if (proposal.ActionKind == AiProposedActionKind.MultiTemplates && proposal.CandidateTemplates.Count > 0)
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
                var validCount = proposal.CandidateTemplates.Count(t => t.CanCreate);
                var totalCount = proposal.CandidateTemplates.Count;

                var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
                var statusBadge = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(validCount == totalCount ? "#DCFCE7" : (validCount > 0 ? "#FFFBEB" : "#FEE2E2"))),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(validCount == totalCount ? "#86EFAC" : (validCount > 0 ? "#FCD34D" : "#FCA5A5"))),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(7, 2, 7, 2)
                };
                DockPanel.SetDock(statusBadge, Dock.Right);
                statusBadge.Child = new TextBlock
                {
                    Text = $"✓ {validCount}/{totalCount} 校验通过",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(validCount == totalCount ? "#166534" : (validCount > 0 ? "#92400E" : "#991B1B")))
                };
                headerDock.Children.Add(statusBadge);
                headerDock.Children.Add(new TextBlock
                {
                    Text = $"多标签方案（{totalCount} 张）",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                    VerticalAlignment = VerticalAlignment.Center
                });
                cardStack.Children.Add(headerDock);

                foreach (var item in proposal.CandidateTemplates)
                {
                    var capturedItem = item;
                    var rowBorder = new Border
                    {
                        Background = Brushes.White,
                        BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(8, 6, 8, 6),
                        Margin = new Thickness(0, 0, 0, 5)
                    };
                    var rowDock = new DockPanel();
                    var singleBtn = new Button
                    {
                        Content = "新建标签页",
                        Height = 24,
                        Padding = new Thickness(8, 0, 8, 0),
                        FontSize = 11,
                        IsEnabled = capturedItem.CanCreate,
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    singleBtn.Click += (_, _) =>
                    {
                        if (CreateTemplateTabsFromAiProposal(proposal, capturedItem) > 0)
                        {
                            singleBtn.Content = "已新建";
                        }
                    };
                    DockPanel.SetDock(singleBtn, Dock.Right);
                    rowDock.Children.Add(singleBtn);

                    var infoStack = new StackPanel();
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = capturedItem.TemplateName + (capturedItem.CanCreate ? "  ✓" : "  ✕"),
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(capturedItem.CanCreate ? "#0F172A" : "#991B1B")),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = capturedItem.Summary,
                        FontSize = 10.5,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B")),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    rowDock.Children.Add(infoStack);
                    rowBorder.Child = rowDock;
                    cardStack.Children.Add(rowBorder);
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

                var btnRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var createAllBtn = new Button
                {
                    Content = autoCreatedCount > 0 ? $"✓ 已自动新建 {autoCreatedCount} 个标签页" : $"全部新建为标签页 ({validCount})",
                    Height = 30,
                    IsEnabled = validCount > 0 && autoCreatedCount == 0,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                if (TryFindResource("PrimaryButtonStyle") is Style primaryStyleMulti)
                {
                    createAllBtn.Style = primaryStyleMulti;
                }
                createAllBtn.Click += (_, _) =>
                {
                    var created = CreateTemplateTabsFromAiProposal(proposal, singleItem: null);
                    if (created > 0)
                    {
                        createAllBtn.Content = $"已全部新建 ({created} 张)";
                    }
                };
                Grid.SetColumn(createAllBtn, 0);
                btnRow.Children.Add(createAllBtn);

                var detailBtnMulti = new Button
                {
                    Content = "查看详情",
                    Height = 30,
                    Padding = new Thickness(10, 0, 10, 0)
                };
                detailBtnMulti.Click += (_, _) =>
                {
                    detailBox.Visibility = detailBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                    detailBtnMulti.Content = detailBox.Visibility == Visibility.Visible ? "收起详情" : "查看详情";
                };
                Grid.SetColumn(detailBtnMulti, 1);
                btnRow.Children.Add(detailBtnMulti);

                cardStack.Children.Add(btnRow);
                cardStack.Children.Add(detailBox);
                card.Child = cardStack;
                stack.Children.Add(card);
                bubble.Child = stack;
                return bubble;
            }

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
                    Content = autoApplied ? "撤销本次修改 (Ctrl+Z)" : "应用到画布",
                    Height = 30,
                    IsEnabled = autoApplied || proposal.CanApply,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                if (!autoApplied && TryFindResource("PrimaryButtonStyle") is Style primaryStyle)
                {
                    applyBtn.Style = primaryStyle;
                }
                var isUndoMode = autoApplied;
                applyBtn.Click += (_, _) =>
                {
                    if (isUndoMode)
                    {
                        if (_undoRedo.CanUndo)
                        {
                            OnUndoClick(this, new RoutedEventArgs());
                            applyBtn.Content = "已撤销本次修改";
                            applyBtn.IsEnabled = false;
                        }
                    }
                    else if (TryApplyAiProposal(proposal))
                    {
                        isUndoMode = true;
                        applyBtn.Content = "撤销本次修改 (Ctrl+Z)";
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
            return bubble;
        }

        private static byte[] EncodeBitmapSourceToPng(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }

        // ===== Scheme 4: Design Canvas Semi-Transparent Reference Underlay (Memory-Only, Never Saved/Printed) =====

        private OpenTemplateTab? GetActiveOpenTemplateTab() =>
            _activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count ? _openTabs[_activeTabIndex] : null;

        internal void SetActiveTabReferenceUnderlay(byte[]? pngBytes, bool showImmediately)
        {
            var tab = GetActiveOpenTemplateTab();
            if (tab == null) return;

            if (pngBytes == null || pngBytes.Length == 0)
            {
                tab.ReferenceUnderlayPngBytes = null;
                tab.ReferenceUnderlayBitmapCache = null;
                tab.ShowReferenceUnderlay = false;
            }
            else
            {
                tab.ReferenceUnderlayPngBytes = (byte[])pngBytes.Clone();
                tab.ReferenceUnderlayBitmapCache = null;
                tab.ShowReferenceUnderlay = showImmediately;
            }

            RefreshReferenceUnderlayUi();
        }

        internal void RefreshReferenceUnderlayUi()
        {
            if (DesignerReferenceUnderlayImage == null) return;

            var tab = GetActiveOpenTemplateTab();
            var hasUnderlay = tab?.ReferenceUnderlayPngBytes != null && tab.ReferenceUnderlayPngBytes.Length > 0;
            var show = _isDesignMode && _currentLoaded != null && hasUnderlay && tab!.ShowReferenceUnderlay;

            if (ShowReferenceUnderlayCheck != null)
            {
                ShowReferenceUnderlayCheck.IsChecked = show;
                ShowReferenceUnderlayCheck.ToolTip = hasUnderlay
                    ? "已关联裁正参考底图（仅内存辅助，绝不保存或打印）：点击一键显示/隐藏半透明淡影用于 0.1mm 级对齐微调"
                    : "叠加半透明参考图用于 0.1mm 对齐微调（仅内存辅助，绝不保存或打印；当前无底图，点击可选择本地图片）";
            }

            if (ClearReferenceUnderlayBtn != null)
            {
                ClearReferenceUnderlayBtn.Visibility = _isDesignMode && hasUnderlay ? Visibility.Visible : Visibility.Collapsed;
            }

            if (!show)
            {
                DesignerReferenceUnderlayImage.Visibility = Visibility.Collapsed;
                DesignerReferenceUnderlayImage.Source = null;
                return;
            }

            try
            {
                if (tab!.ReferenceUnderlayBitmapCache == null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = new MemoryStream(tab.ReferenceUnderlayPngBytes!);
                    bi.EndInit();
                    bi.Freeze();
                    tab.ReferenceUnderlayBitmapCache = bi;
                }

                DesignerReferenceUnderlayImage.Source = tab.ReferenceUnderlayBitmapCache;
                DesignerReferenceUnderlayImage.Opacity = Math.Clamp(tab.ReferenceUnderlayOpacity, 0.1, 0.6);
                DesignerReferenceUnderlayImage.Visibility = Visibility.Visible;
            }
            catch
            {
                DesignerReferenceUnderlayImage.Visibility = Visibility.Collapsed;
                DesignerReferenceUnderlayImage.Source = null;
            }
        }

        private void OnReferenceUnderlayToggleClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode)
            {
                RefreshReferenceUnderlayUi();
                return;
            }

            var tab = GetActiveOpenTemplateTab();
            if (tab == null) return;

            var hasUnderlay = tab.ReferenceUnderlayPngBytes != null && tab.ReferenceUnderlayPngBytes.Length > 0;
            if (hasUnderlay)
            {
                tab.ShowReferenceUnderlay = ShowReferenceUnderlayCheck?.IsChecked == true;
                RefreshReferenceUnderlayUi();
                StatusBarText.Text = tab.ShowReferenceUnderlay
                    ? "已开启半透明参考底图（仅画布对照，绝不写入 .albl 或打印）。"
                    : "已隐藏参考底图。";
                return;
            }

            // No underlay attached yet: prompt user to pick a local reference image
            if (_suppressModalDialogs)
            {
                if (ShowReferenceUnderlayCheck != null) ShowReferenceUnderlayCheck.IsChecked = false;
                return;
            }

            var dlg = new OpenFileDialog
            {
                Title = "选择画布对照参考底图（仅内存显示，不保存不打印）",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
            {
                try
                {
                    var rawBytes = File.ReadAllBytes(dlg.FileName);
                    var analysis = ReferenceImageLayoutAnalyzer.AnalyzeBytes(rawBytes);
                    var cleanPng = analysis.CroppedPngBytes ?? rawBytes;
                    SetActiveTabReferenceUnderlay(cleanPng, showImmediately: true);
                    StatusBarText.Text = analysis.WasAutoCropped
                        ? "已载入并自动裁正参考底图（28% 透明度，绝不写入 .albl 或打印）。"
                        : "已载入参考底图（28% 透明度，绝不写入 .albl 或打印）。";
                }
                catch (Exception ex)
                {
                    if (ShowReferenceUnderlayCheck != null) ShowReferenceUnderlayCheck.IsChecked = false;
                    StatusBarText.Text = $"载入参考底图失败：{AiDiagnosticSanitizer.SanitizeText(ex.Message, "图片无法读取")}";
                }
            }
            else
            {
                if (ShowReferenceUnderlayCheck != null) ShowReferenceUnderlayCheck.IsChecked = false;
            }
        }

        private void OnClearReferenceUnderlayClick(object sender, RoutedEventArgs e)
        {
            SetActiveTabReferenceUnderlay(null, showImmediately: false);
            StatusBarText.Text = "已清除当前标签页的参考底图。";
        }

        internal void ReportAiUnexpectedErrorToDialog(string operationName, Exception ex)
        {
            var safeDetail = AiDiagnosticSanitizer.SanitizeText(
                ex?.Message,
                "发生未预期的内部异常，请查看诊断日志或重试。",
                maxLength: 360);
            var typeTag = ex?.GetType().Name ?? "Exception";
            _logger.LogError("AiAssistant", "AI_UI_GUARD", $"{operationName} failed ({typeTag}): {safeDetail}", ex);

            var userMsg = $"[异常已拦截 · {operationName}] {safeDetail}（{typeTag}）\n程序已自动保护当前画布未受影响，可调整指令后重试。";
            try
            {
                _isAiRequestInFlight = false;
                UpdateAiSendAvailabilityUi();
                AppendAiSystemNotice(userMsg, isError: true);
                if (StatusBarText != null)
                {
                    StatusBarText.Text = $"AI {operationName}异常已拦截，详情见右侧对话区。";
                }
            }
            catch
            {
                // Never throw from error reporter.
            }
        }

        internal void HandleGlobalUiException(Exception ex)
        {
            if (ex == null) return;
            var safeDetail = AiDiagnosticSanitizer.SanitizeText(ex.Message, "发生未预期的界面异常。", maxLength: 360);
            var typeTag = ex.GetType().Name;
            _logger.LogError("Desktop", "GLOBAL_UI_GUARD", $"Unhandled UI exception ({typeTag}): {safeDetail}", ex);

            var isAiRelated = _isAiPanelExpanded ||
                              (ex.StackTrace?.Contains("LabelCraft.Ai", StringComparison.OrdinalIgnoreCase) == true) ||
                              (ex.StackTrace?.Contains("AiAssistant", StringComparison.OrdinalIgnoreCase) == true) ||
                              (ex.StackTrace?.Contains("MarkdownMessageRenderer", StringComparison.OrdinalIgnoreCase) == true);

            try
            {
                if (isAiRelated && _isDesignMode)
                {
                    ReportAiUnexpectedErrorToDialog("AI 助手运行", ex);
                }
                else if (StatusBarText != null)
                {
                    StatusBarText.Text = $"操作出现异常已拦截：{safeDetail}（{typeTag}），当前画布已保留。";
                }
            }
            catch
            {
                // Never re-throw inside global exception guard.
            }
        }
    }
}
