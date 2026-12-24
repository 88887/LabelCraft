using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LabelCraft.Ai.Client;
using LabelCraft.Ai.Models;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class AiAssistantPanelTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null) ExceptionDispatchInfo.Capture(captured).Throw();
        }

        private static byte[] CreateTinyPng()
        {
            using var bmp = new SKBitmap(24, 12, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.Black);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static MainWindow CreateWindow(string tempDir, FakePrintBackend backend)
        {
            var win = new MainWindow(
                repository: new AlblTemplateRepository(),
                configService: new LocalAppConfigService(Path.Combine(tempDir, "cfg.json")),
                backend: backend,
                installedPrintersProvider: () => new[] { "Zebra ZT411" },
                clock: new FixedClock(new DateTime(2026, 12, 16, 12, 0, 0)),
                logger: new NoOpLogger(),
                suppressModalDialogs: true);
            win.SetAiHistoryStoreForTest(Path.Combine(tempDir, "ai-sessions"));
            return win;
        }

        [Fact]
        public void TC_AI_01_RightPanelLayout_Toggle_ResizeBounds_AndDailyModeReadOnlyGuard()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAi01_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        var toggleBtn = Assert.IsType<Button>(win.FindName("AiAssistantToggleBtn"));
                        var aiPanel = Assert.IsType<Border>(win.FindName("AiAssistantPanel"));
                        var aiCol = Assert.IsType<ColumnDefinition>(win.FindName("AiAssistantPanelCol"));
                        var legacyInspectorProp = Assert.IsType<TextBox>(win.FindName("PropXBox"));

                        // Design mode: AI toggle visible, panel initially collapsed, legacy inspector element preserved
                        Assert.Equal(Visibility.Visible, toggleBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                        Assert.NotNull(legacyInspectorProp);

                        // Expand panel: default 360px, bounds 280..1200px
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.True(win.IsAiPanelExpandedForTest);
                        Assert.Equal(Visibility.Visible, aiPanel.Visibility);
                        Assert.Equal(360.0, aiCol.Width.Value, 1);
                        Assert.Equal(280.0, aiCol.MinWidth, 1);
                        Assert.Equal(1200.0, aiCol.MaxWidth, 1);

                        // Resize clamping to bounds
                        win.SetAiPanelWidthForTest(200.0);
                        Assert.Equal(280.0, aiCol.Width.Value, 1);
                        win.SetAiPanelWidthForTest(1500.0);
                        Assert.Equal(1200.0, aiCol.Width.Value, 1);

                        // Collapse back
                        win.SetAiAssistantPanelExpanded(false);
                        Assert.False(win.IsAiPanelExpandedForTest);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                        Assert.Equal(0.0, aiCol.Width.Value, 1);

                        // Expand then switch to Daily Print Mode -> AI toggle & panel strictly hidden
                        win.SetAiAssistantPanelExpanded(true);
                        win.SetDesignMode(false);
                        Assert.Equal(Visibility.Collapsed, toggleBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                        Assert.Equal(0.0, aiCol.Width.Value, 1);

                        // Trying to expand in Daily Print Mode is rejected
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.False(win.IsAiPanelExpandedForTest);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TC_AI_02_04_ManualApplyAndSingleStepUndoRestoresTemplateAndLogoAssetsWithoutPrinting()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAi02_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.True(win.AddImageAttachmentBytes("logo.png", CreateTinyPng(), AiAttachmentKind.EmbeddedImageAsset));
                        var logoAssetName = win.PendingAiAttachmentsForTest[0].RegisteredAssetFileName!;
                        Assert.False(string.IsNullOrWhiteSpace(logoAssetName));

                        var fakeClient = new StubAiChatClient($$"""
                        {
                          "message": "已新增公司 Logo 元素",
                          "mode": "patch",
                          "patch": {
                            "name": "AI精修模板",
                            "upsertElements": [
                              {
                                "type": "image",
                                "id": "el_ai_logo",
                                "name": "AI Logo",
                                "xMm": 55,
                                "yMm": 4,
                                "widthMm": 16,
                                "heightMm": 8,
                                "assetFileName": "{{logoAssetName}}",
                                "keepAspectRatio": true
                              }
                            ]
                          }
                        }
                        """);

                        win.SetAiServicesForTest(fakeClient, settings: new AiAssistantSettings
                        {
                            EndpointUrl = "http://127.0.0.1:11434/v1",
                            Model = "qwen2.5-vl:7b",
                            TimeoutSeconds = 30
                        });

                        var initialName = win.CurrentTemplateForTest!.Name;
                        var initialCount = win.CurrentTemplateForTest.Elements.Count;

                        var proposal = win.SendAiPromptFromUiAsync("右上角加入公司 Logo", autoApply: false).GetAwaiter().GetResult();
                        Assert.NotNull(proposal);
                        Assert.True(proposal!.CanApply);

                        // Before clicking Apply: memory template, assets, and print queue are untouched
                        Assert.Equal(initialName, win.CurrentTemplateForTest.Name);
                        Assert.Equal(initialCount, win.CurrentTemplateForTest.Elements.Count);
                        Assert.Equal(0, backend.PrintCallCount);

                        // Apply proposal manually
                        Assert.True(win.TryApplyAiProposal(proposal));
                        Assert.Equal("AI精修模板", win.CurrentTemplateForTest.Name);
                        Assert.Equal(initialCount + 1, win.CurrentTemplateForTest.Elements.Count);
                        Assert.True(win.CurrentAssetsForTest!.ContainsKey(logoAssetName));
                        Assert.True(win.UndoRedo.CanUndo);
                        Assert.Equal(0, backend.PrintCallCount);

                        // Single-step Undo must revert BOTH template and registered logo asset
                        win.TriggerUndoForTest();
                        Assert.Equal(initialName, win.CurrentTemplateForTest.Name);
                        Assert.Equal(initialCount, win.CurrentTemplateForTest.Elements.Count);
                        Assert.False(win.CurrentAssetsForTest!.ContainsKey(logoAssetName));

                        // Re-applying an already applied proposal must be rejected (R1-01)
                        Assert.False(win.TryApplyAiProposal(proposal));
                        Assert.Equal(initialName, win.CurrentTemplateForTest.Name);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TC_AI_02_StaleProposalRejectedAfterManualEditOrDocumentSwitch()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAiR101_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        var fakeClient = new StubAiChatClient("""
                        {
                          "message": "已修改模板名称",
                          "mode": "patch",
                          "patch": {
                            "name": "旧AI方案名称"
                          }
                        }
                        """);
                        win.SetAiServicesForTest(fakeClient, settings: new AiAssistantSettings
                        {
                            EndpointUrl = "http://127.0.0.1:11434/v1",
                            Model = "qwen2.5-vl:7b",
                            TimeoutSeconds = 30
                        });

                        // Case 1: Manual edit after proposal generation invalidates stale proposal.
                        var proposal1 = win.SendAiPromptFromUiAsync("修改标题", autoApply: false).GetAwaiter().GetResult();
                        Assert.NotNull(proposal1);
                        Assert.True(proposal1!.CanApply);

                        win.CurrentTemplateForTest!.Name = "用户手动修改后的标题";
                        Assert.False(win.TryApplyAiProposal(proposal1));
                        Assert.Equal("用户手动修改后的标题", win.CurrentTemplateForTest.Name);

                        // Case 2: Switching to a newly created document tab invalidates stale proposal from previous tab.
                        var proposal2 = win.SendAiPromptFromUiAsync("再次修改标题", autoApply: false).GetAwaiter().GetResult();
                        Assert.NotNull(proposal2);
                        Assert.True(proposal2!.CanApply);

                        win.TriggerNewTemplateForTest();
                        var newTabName = win.CurrentTemplateForTest!.Name;
                        Assert.False(win.TryApplyAiProposal(proposal2));
                        Assert.Equal(newTabName, win.CurrentTemplateForTest.Name);

                        // Case 3: Unbound proposal (not registered by SendAiPromptFromUiAsync) fails closed (R2-01).
                        var unboundProposal = new AiEditProposal
                        {
                            Succeeded = true,
                            ActionKind = AiProposedActionKind.Patch,
                            CandidateTemplate = LabelCraft.Core.Editing.TemplateEditingHelper.CloneTemplate(win.CurrentTemplateForTest)
                        };
                        unboundProposal.CandidateTemplate.Name = "未绑定外部伪造方案";
                        Assert.False(win.TryApplyAiProposal(unboundProposal));
                        Assert.Equal(newTabName, win.CurrentTemplateForTest.Name);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void SendGateBlocksUnverifiedConfigAndMarkdownRendererBuildsRichBlocks()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAiGate_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);

                        // 1. Unconfigured / unverified config must disable Send and block prompt submission.
                        var unverifiedSettings = new AiAssistantSettings
                        {
                            EndpointUrl = "https://api.deepseek.com",
                            Model = "deepseek-chat",
                            TimeoutSeconds = 60
                        };
                        var fakeClient = new StubAiChatClient("{\"message\":\"ok\",\"mode\":\"message\"}");
                        win.SetAiServicesForTest(fakeClient, settings: unverifiedSettings, autoVerifyConfig: false);
                        Assert.False(win.IsAiSendEnabledForTest);
                        var blocked = win.SendAiPromptFromUiAsync("请帮我修改标签").GetAwaiter().GetResult();
                        Assert.Null(blocked);

                        // 2. Once verified fingerprint matches, Send is enabled.
                        var verifiedSettings = unverifiedSettings.Clone();
                        verifiedSettings.VerifiedConfigFingerprint = verifiedSettings.ComputeConnectionFingerprint();
                        win.SetAiServicesForTest(fakeClient, settings: verifiedSettings, autoVerifyConfig: false);
                        Assert.True(win.IsAiSendEnabledForTest);

                        // 3. Changing model invalidates fingerprint and blocks Send again.
                        var tamperedSettings = verifiedSettings.Clone();
                        tamperedSettings.Model = "deepseek-reasoner";
                        Assert.False(tamperedSettings.IsConnectionVerified);
                        win.SetAiServicesForTest(fakeClient, settings: tamperedSettings, autoVerifyConfig: false);
                        Assert.False(win.IsAiSendEnabledForTest);

                        // 4. Native WPF Markdown renderer builds headings, bold, inline code, table, quote, and code block cleanly.
                        var md = """
                        ## 标签解读结果

                        已识别 **80×50 mm** 标签，条码码制为 `Code128`。

                        > 注意：流水号须人工确认。

                        | 字段 | 类型 |
                        | --- | --- |
                        | `PN` | 文本 |
                        | `SN` | 流水号 |

                        ```json
                        {"name": "示例标签", "widthMm": 80, "ok": true}
                        ```
                        """;
                        var rendered = LabelCraft.Desktop.Services.MarkdownMessageRenderer.CreateMessageView(md) as System.Windows.Controls.StackPanel;
                        Assert.NotNull(rendered);
                        Assert.True(rendered!.Children.Count >= 5);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void PerTabAiSessionIsolationAndMultiTemplateBatchTabCreation()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAiMulti_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        var multiResponse = """
                        {
                          "message": "已根据规格书生成 **内盒标** 与 **外箱标** 两张标签",
                          "mode": "multi_templates",
                          "templates": [
                            {
                              "name": "内盒小标",
                              "page": { "labelWidthMm": 40, "labelHeightMm": 20 },
                              "elements": [
                                { "type": "text", "id": "el_1", "name": "料号", "xMm": 2, "yMm": 2, "widthMm": 34, "heightMm": 6, "fixedValue": "PN-001", "fontSizePt": 8, "bold": true }
                              ]
                            },
                            {
                              "name": "外箱大标",
                              "page": { "labelWidthMm": 100, "labelHeightMm": 80 },
                              "elements": [
                                { "type": "text", "id": "el_2", "name": "外箱标题", "xMm": 4, "yMm": 4, "widthMm": 80, "heightMm": 10, "fixedValue": "CARTON", "fontSizePt": 14, "bold": true },
                                { "type": "barcode", "id": "el_3", "name": "DataMatrix码", "xMm": 65, "yMm": 20, "widthMm": 24, "heightMm": 24, "symbology": "DataMatrix", "showHumanReadableText": false, "hriVisibility": "None", "fixedValue": "BOX123456" }
                              ]
                            }
                          ]
                        }
                        """;
                        win.SetAiServicesForTest(new StubAiChatClient(multiResponse), settings: new AiAssistantSettings
                        {
                            EndpointUrl = "https://api.deepseek.com",
                            Model = "deepseek-chat",
                            TimeoutSeconds = 60
                        });

                        var initialTabCount = win.OpenTabsCountForTest;
                        var proposal = win.SendAiPromptFromUiAsync("一次生成内盒标和外箱标").GetAwaiter().GetResult();
                        Assert.NotNull(proposal);
                        Assert.Equal(AiProposedActionKind.MultiTemplates, proposal!.ActionKind);
                        Assert.Equal(2, proposal.CandidateTemplates.Count);
                        Assert.True(proposal.CanApply);

                        // Default autoApply=true automatically created the 2 new tabs and switched to the first new tab!
                        Assert.Equal(initialTabCount + 2, win.OpenTabsCountForTest);
                        Assert.Equal("内盒小标", win.CurrentTemplateForTest!.Name);

                        // Per-Tab isolation: newly created tab has its own clean empty AI history (0 turns),
                        // while switching back to Tab 0 restores the original 2-turn conversation!
                        Assert.Equal(0, win.ActiveAiHistoryCountForTest);
                        Assert.True(win.SwitchToTabForTest(0));
                        Assert.Equal(2, win.ActiveAiHistoryCountForTest);

                        // Verify local history persistence stored the session cleanly
                        var store = new LabelCraft.Ai.Storage.AiChatHistoryStore(Path.Combine(tempDir, "ai-sessions"));
                        var savedSessions = store.LoadAll();
                        Assert.Single(savedSessions);
                        Assert.Equal(2, savedSessions[0].Messages.Count);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private sealed class StubAiChatClient : IAiChatClient
        {
            private readonly string _responseContent;
            public int SendCallCount { get; private set; }
            public AiChatRequest? LastRequest { get; private set; }

            public StubAiChatClient(string responseContent) => _responseContent = responseContent;

            public Task<AiChatResponse> SendChatAsync(AiChatRequest request, AiAssistantSettings settings, CancellationToken ct = default)
            {
                SendCallCount++;
                LastRequest = request;
                return Task.FromResult(new AiChatResponse { Succeeded = true, Content = _responseContent });
            }

            public Task<AiConnectionTestResult> TestConnectionAsync(AiAssistantSettings settings, CancellationToken ct = default) =>
                Task.FromResult(new AiConnectionTestResult { Succeeded = true, Message = "OK" });
        }

        private sealed class TestPresentationSource : PresentationSource
        {
            private Visual? _rootVisual;
            public override Visual? RootVisual { get => _rootVisual; set => _rootVisual = value; }
            public override bool IsDisposed => false;
            protected override CompositionTarget? GetCompositionTargetCore() => null;
        }

        [Fact]
        public void ReferenceUnderlay_MemoryOnlyToggleAndHiddenInDailyPrintMode()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopUnderlay_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var window = CreateWindow(tempDir, new FakePrintBackend());
                    try
                    {
                        var pngBytes = CreateTinyPng();

                        // Attached silently by default (not shown until user toggles)
                        window.SetActiveTabReferenceUnderlay(pngBytes, showImmediately: false);
                        Assert.Equal(Visibility.Collapsed, window.DesignerReferenceUnderlayImage.Visibility);
                        Assert.Equal(Visibility.Visible, window.ClearReferenceUnderlayBtn.Visibility);
                        Assert.False(window.DesignerReferenceUnderlayImage.IsHitTestVisible);

                        // Turn on overlay
                        window.SetActiveTabReferenceUnderlay(pngBytes, showImmediately: true);
                        Assert.Equal(Visibility.Visible, window.DesignerReferenceUnderlayImage.Visibility);
                        Assert.True(window.ShowReferenceUnderlayCheck.IsChecked == true);

                        // Clear underlay
                        window.SetActiveTabReferenceUnderlay(null, showImmediately: false);
                        Assert.Equal(Visibility.Collapsed, window.DesignerReferenceUnderlayImage.Visibility);
                        Assert.Equal(Visibility.Collapsed, window.ClearReferenceUnderlayBtn.Visibility);
                    }
                    finally
                    {
                        window.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void AiPromptInputBox_TopAlignedCaret_AndShiftEnterInsertsNewLine()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAiPromptNewLine_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        // Load FluentLight.xaml theme dictionary so real TextBox ControlTemplate & Triggers apply in headless STA
                        var themeDict = new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/LabelCraft.Desktop;component/Themes/FluentLight.xaml", UriKind.Absolute)
                        };
                        win.Resources.MergedDictionaries.Add(themeDict);

                        win.SetAiAssistantPanelExpanded(true);
                        var promptBox = Assert.IsType<TextBox>(win.FindName("AiPromptInputBox"));
                        var singleLineBox = Assert.IsType<TextBox>(win.FindName("PropXBox"));

                        // Verify top-aligned multiline configuration
                        Assert.True(promptBox.AcceptsReturn);
                        Assert.Equal(TextWrapping.Wrap, promptBox.TextWrapping);
                        Assert.Equal(VerticalAlignment.Top, promptBox.VerticalContentAlignment);

                        // Apply FluentLight template and measure/arrange to verify PART_ContentHost layout & lower-half hit-testing
                        Assert.True(promptBox.ApplyTemplate());
                        promptBox.Measure(new Size(320, 68));
                        promptBox.Arrange(new Rect(0, 0, 320, 68));
                        promptBox.UpdateLayout();
                        var promptContentHost = Assert.IsType<ScrollViewer>(promptBox.Template.FindName("PART_ContentHost", promptBox));
                        Assert.Equal(VerticalAlignment.Stretch, promptContentHost.VerticalAlignment);
                        Assert.Equal(VerticalAlignment.Top, promptContentHost.VerticalContentAlignment);
                        Assert.True(promptContentHost.ActualHeight >= 60.0, $"Expected PART_ContentHost to fill input box height, got {promptContentHost.ActualHeight}");
                        var lowerHalfHit = VisualTreeHelper.HitTest(promptBox, new Point(40, 56));
                        Assert.NotNull(lowerHalfHit?.VisualHit);

                        // Verify single-line TextBox keeps Center alignment unaffected by AcceptsReturn=True trigger
                        Assert.False(singleLineBox.AcceptsReturn);
                        Assert.True(singleLineBox.ApplyTemplate());
                        var singleLineHost = Assert.IsType<ScrollViewer>(singleLineBox.Template.FindName("PART_ContentHost", singleLineBox));
                        Assert.Equal(VerticalAlignment.Center, singleLineHost.VerticalAlignment);

                        // Wire stub AI client with verified connection to test real WPF routed PreviewKeyDown event
                        var fakeClient = new StubAiChatClient("""{"message":"收到多行指令","mode":"patch","patch":{"name":"多行指令测试"}}""");
                        win.SetAiServicesForTest(fakeClient, settings: new AiAssistantSettings
                        {
                            EndpointUrl = "http://127.0.0.1:11434/v1",
                            Model = "qwen2.5-vl:7b",
                            TimeoutSeconds = 30
                        });

                        var source = new TestPresentationSource { RootVisual = promptBox };
                        System.Windows.Input.KeyEventArgs RaisePromptPreviewKeyDown(
                            System.Windows.Input.Key key,
                            System.Windows.Input.ModifierKeys modifiers)
                        {
                            win.KeyboardModifiersProviderForTest = () => modifiers;
                            var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key)
                            {
                                RoutedEvent = UIElement.PreviewKeyDownEvent,
                                Source = promptBox
                            };
                            promptBox.RaiseEvent(args);
                            // Pump dispatcher so async void handler continuations settle deterministically
                            var frame = new System.Windows.Threading.DispatcherFrame();
                            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                                System.Windows.Threading.DispatcherPriority.Background,
                                new Action(() => frame.Continue = false));
                            System.Windows.Threading.Dispatcher.PushFrame(frame);
                            return args;
                        }

                        // 1. IME composition key routed via PreviewKeyDown must NOT be intercepted
                        promptBox.Text = "拼音输入";
                        promptBox.Select(4, 0);
                        var imeArgs = RaisePromptPreviewKeyDown(System.Windows.Input.Key.ImeProcessed, System.Windows.Input.ModifierKeys.None);
                        Assert.False(imeArgs.Handled);
                        Assert.Equal("拼音输入", promptBox.Text);
                        Assert.Equal(0, fakeClient.SendCallCount);

                        // 2. Shift+Enter routed via PreviewKeyDown inserts newline, moves caret, preserves Undo, does not send
                        promptBox.Text = "第一行第二行";
                        promptBox.Select(3, 0);
                        var shiftEnterArgs = RaisePromptPreviewKeyDown(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift);
                        Assert.True(shiftEnterArgs.Handled);
                        Assert.Equal("第一行" + Environment.NewLine + "第二行", promptBox.Text);
                        Assert.Equal(3 + Environment.NewLine.Length, promptBox.CaretIndex);
                        Assert.Equal(0, promptBox.SelectionLength);
                        Assert.Equal(0, fakeClient.SendCallCount);
                        Assert.True(promptBox.CanUndo);
                        Assert.True(promptBox.Undo());
                        Assert.Equal("第一行第二行", promptBox.Text);

                        // 3. Shift+Enter with active selection replaces selected text with newline
                        promptBox.Text = "A[替换]B";
                        promptBox.Select(1, 4);
                        var replaceArgs = RaisePromptPreviewKeyDown(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift);
                        Assert.True(replaceArgs.Handled);
                        Assert.Equal("A" + Environment.NewLine + "B", promptBox.Text);
                        Assert.Equal(1 + Environment.NewLine.Length, promptBox.CaretIndex);
                        Assert.Equal(0, fakeClient.SendCallCount);

                        // 4. Multiple Shift+Enter presses beyond visible height scroll so caret line stays visible
                        promptBox.Select(promptBox.Text.Length, 0);
                        for (int i = 0; i < 6; i++)
                        {
                            var moreLineArgs = RaisePromptPreviewKeyDown(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift);
                            Assert.True(moreLineArgs.Handled);
                        }
                        promptBox.UpdateLayout();
                        Assert.Equal(0, fakeClient.SendCallCount);
                        Assert.True(promptBox.LineCount >= 7);
                        Assert.True(promptContentHost.ScrollableHeight > 0, $"Expected scrollable overflow, got {promptContentHost.ScrollableHeight}");
                        Assert.True(promptContentHost.VerticalOffset > 0, $"Expected VerticalOffset > 0 after ScrollToLine, got {promptContentHost.VerticalOffset}");
                        var caretLine = promptBox.GetLineIndexFromCharacterIndex(promptBox.CaretIndex);
                        Assert.InRange(caretLine, promptBox.GetFirstVisibleLineIndex(), promptBox.GetLastVisibleLineIndex());

                        // 5. Plain Enter routed via PreviewKeyDown triggers actual send, marks Handled=true, sends multiline text, clears input
                        promptBox.Text = "标题行" + Environment.NewLine + "正文行";
                        var enterArgs = RaisePromptPreviewKeyDown(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None);
                        Assert.True(enterArgs.Handled);
                        Assert.Equal(1, fakeClient.SendCallCount);
                        Assert.Equal(string.Empty, promptBox.Text);
                        Assert.NotNull(fakeClient.LastRequest);
                        var lastUserText = string.Join("\n", fakeClient.LastRequest!.Messages.Last().Parts.Select(p => p.Text ?? string.Empty));
                        Assert.Contains("标题行" + Environment.NewLine + "正文行", lastUserText);

                        // 6. Ctrl+Enter routed via PreviewKeyDown also triggers actual send and marks Handled=true
                        promptBox.Text = "Ctrl发送测试";
                        var ctrlEnterArgs = RaisePromptPreviewKeyDown(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Control);
                        Assert.True(ctrlEnterArgs.Handled);
                        Assert.Equal(2, fakeClient.SendCallCount);
                        Assert.Equal(string.Empty, promptBox.Text);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TC_AI_ToggleBtn_VisualDistinction_AvailableVsUnavailable_AndExpandedState()
        {
            static string HexOf(Brush brush)
            {
                var solid = Assert.IsType<SolidColorBrush>(brush);
                return $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}";
            }

            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopAiToggleColor_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        var toggleBtn = Assert.IsType<Button>(win.FindName("AiAssistantToggleBtn"));
                        var toggleIcon = Assert.IsType<System.Windows.Shapes.Path>(win.FindName("AiAssistantToggleIcon"));
                        var toggleText = Assert.IsType<TextBlock>(win.FindName("AiAssistantToggleText"));

                        // 1. Unconfigured (unavailable) collapsed -> muted cool gray, still clickable
                        Assert.True(toggleBtn.IsEnabled);
                        Assert.Equal("#F3F6FA", HexOf(toggleBtn.Background));
                        Assert.Equal("#CBD5E1", HexOf(toggleBtn.BorderBrush));
                        Assert.Equal("#94A3B8", HexOf(toggleIcon.Fill));
                        Assert.Equal("#64748B", HexOf(toggleText.Foreground));

                        // 2. Unconfigured (unavailable) expanded -> deeper cool gray
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.Equal("#E2E8F0", HexOf(toggleBtn.Background));
                        Assert.Equal("#94A3B8", HexOf(toggleBtn.BorderBrush));
                        Assert.Equal("#64748B", HexOf(toggleIcon.Fill));
                        Assert.Equal("#475569", HexOf(toggleText.Foreground));

                        // 3. Verified (available) expanded -> brand blue active
                        var verifiedSettings = new AiAssistantSettings
                        {
                            EndpointUrl = "https://api.deepseek.com",
                            Model = "deepseek-chat",
                            TimeoutSeconds = 60
                        };
                        verifiedSettings.VerifiedConfigFingerprint = verifiedSettings.ComputeConnectionFingerprint();
                        var okClient = new StubAiChatClient("{\"message\":\"ok\",\"mode\":\"message\"}");
                        win.SetAiServicesForTest(okClient, settings: verifiedSettings, autoVerifyConfig: false);
                        Assert.Equal("#DBEAFE", HexOf(toggleBtn.Background));
                        Assert.Equal("#0066CC", HexOf(toggleBtn.BorderBrush));
                        Assert.Equal("#0055AA", HexOf(toggleIcon.Fill));
                        Assert.Equal("#0055AA", HexOf(toggleText.Foreground));

                        // 4. Verified (available) collapsed -> soft brand blue ready
                        win.SetAiAssistantPanelExpanded(false);
                        Assert.Equal("#EFF6FF", HexOf(toggleBtn.Background));
                        Assert.Equal("#93C5FD", HexOf(toggleBtn.BorderBrush));
                        Assert.Equal("#0066CC", HexOf(toggleIcon.Fill));
                        Assert.Equal("#0066CC", HexOf(toggleText.Foreground));

                        // 5. Probe failed (unavailable error) -> alert red
                        var failClient = new FailingProbeAiChatClient();
                        win.SetAiServicesForTest(failClient, settings: verifiedSettings, autoVerifyConfig: false);
                        var probeOk = win.ProbeAiConnectionOnPanelOpenAsync().GetAwaiter().GetResult();
                        Assert.False(probeOk);
                        Assert.Equal("#FEF2F2", HexOf(toggleBtn.Background));
                        Assert.Equal("#FCA5A5", HexOf(toggleBtn.BorderBrush));
                        Assert.Equal("#DC2626", HexOf(toggleIcon.Fill));
                        Assert.Equal("#991B1B", HexOf(toggleText.Foreground));

                        // 6. Probe failed expanded -> deeper alert red
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.Equal("#FEE2E2", HexOf(toggleBtn.Background));
                        Assert.Equal("#DC2626", HexOf(toggleBtn.BorderBrush));
                        Assert.Equal("#B91C1C", HexOf(toggleIcon.Fill));
                        Assert.Equal("#991B1B", HexOf(toggleText.Foreground));
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private sealed class FailingProbeAiChatClient : IAiChatClient
        {
            public Task<AiConnectionTestResult> TestConnectionAsync(AiAssistantSettings settings, CancellationToken cancellationToken = default)
                => Task.FromResult(new AiConnectionTestResult { Succeeded = false, Message = "模拟接口不可达" });

            public Task<AiChatResponse> SendChatAsync(AiChatRequest request, AiAssistantSettings settings, CancellationToken cancellationToken = default)
                => Task.FromResult(new AiChatResponse { Succeeded = false, ErrorMessage = "模拟接口不可达" });
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public int PrintCallCount { get; private set; }
            public string BackendName => "FakeAiTestBackend";

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                PrintCallCount++;
                return Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
            }
        }

        private sealed class FixedClock : IClock
        {
            public FixedClock(DateTime now) => Now = now;
            public DateTime Now { get; }
        }

        private sealed class NoOpLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null) { }
        }
    }
}
