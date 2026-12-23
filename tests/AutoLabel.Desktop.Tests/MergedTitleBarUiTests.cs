using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Configuration;
using AutoLabel.Core.Diagnostics;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;
using AutoLabel.Core.Validation;
using AutoLabel.Desktop.Services;
using AutoLabel.Printing.Backends;
using Xunit;

namespace AutoLabel.Desktop.Tests
{
    public sealed class MergedTitleBarUiTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogWarning(string category, string errorCode, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? exception = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeMergedTitleBarBackend";
            public List<string> SubmittedJobs { get; } = new();

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken cancellationToken = default)
            {
                SubmittedJobs.Add(job.PrinterName);
                return Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
            }
        }

        private static void RunOnStaThread(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
                finally
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                throw new InvalidOperationException("STA UI test failed.", captured);
            }
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "AutoLabel_MergedTitleBar_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDeleteDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        private static MainWindow CreateWindow(string dir, out FakePrintBackend backend)
        {
            var repo = new AlblTemplateRepository();
            var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
            backend = new FakePrintBackend();
            return new MainWindow(
                repository: repo,
                configService: cfg,
                backend: backend,
                installedPrintersProvider: () => new[] { "Zebra ZT410" },
                clock: new FixedClock(new DateTime(2026, 12, 16, 15, 0, 0)),
                logger: new FakeDiagnosticLogger(),
                suppressModalDialogs: true);
        }

        private static string SaveSampleTemplate(string dir, string fileName)
        {
            var tpl = new LabelTemplate
            {
                Name = Path.GetFileNameWithoutExtension(fileName),
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = 1,
                    ColumnGapMm = 0,
                    RowGapMm = 2
                },
                CalibrationOffset = new PrintOffset(),
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "txt-1",
                        XMm = 5,
                        YMm = 5,
                        WidthMm = 40,
                        HeightMm = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") },
                        FontFamily = "Arial",
                        FontSizePt = 10
                    }
                }
            };

            var loaded = new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            };

            var path = Path.Combine(dir, fileName);
            new AlblTemplateRepository().SaveTemplateAsync(path, loaded).GetAwaiter().GetResult();
            return path;
        }

        private sealed class FakePresentationSource : PresentationSource
        {
            private Visual? _rootVisual;
            public FakePresentationSource(Visual rootVisual) => _rootVisual = rootVisual;
            public override Visual RootVisual { get => _rootVisual!; set => _rootVisual = value; }
            public override bool IsDisposed => false;
            protected override CompositionTarget GetCompositionTargetCore() => null!;
        }

        private static KeyEventArgs RaiseKeyEvent(UIElement target, RoutedEvent routedEvent, Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, new FakePresentationSource(target), 0, key)
            {
                RoutedEvent = routedEvent
            };
            target.RaiseEvent(args);
            return args;
        }

        private static void ClickButton(Button btn)
        {
            btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
        {
            var current = node;
            while (current != null)
            {
                if (ReferenceEquals(current, ancestor)) return true;
                current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        private static IEnumerable<FrameworkElement> GetVisibleChildrenInOrder(Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                if (child is FrameworkElement fe && fe.Visibility == Visibility.Visible)
                {
                    yield return fe;
                }
            }
        }

        [Fact]
        public void TC_UI_23_WindowChrome_HitTest_DualModeOrder_CompactTitle_AndMaximizedCompensation()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "shipping_label_v2.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        // 1. WindowChrome configuration
                        var chrome = WindowChrome.GetWindowChrome(win);
                        Assert.NotNull(chrome);
                        Assert.Equal(40, chrome!.CaptionHeight);
                        Assert.False(chrome.UseAeroCaptionButtons);
                        Assert.Equal(new Thickness(6), chrome.ResizeBorderThickness);
                        Assert.Equal(40, win.MergedTitleBar.Height);
                        Assert.Equal(1120, win.MinWidth);

                        // 2. Hit-test attributes: all interactive header controls must be hit-test visible in chrome
                        var interactiveControls = new IInputElement[]
                        {
                            win.FileMenuBtn,
                            win.ToolsMenuBtn,
                            win.HelpMenuBtn,
                            win.QuickNewTemplateBtn,
                            win.SaveTemplateBtn,
                            win.DesignerPrintBtn,
                            win.DesignerPreviewBtn,
                            win.UndoBtn,
                            win.RedoBtn,
                            win.PageSetupBtn,
                            win.FieldManagerBtn,
                            win.DailyOpenTemplateBtn,
                            win.McpStatusBadgeBtn,
                            win.AiAssistantToggleBtn,
                            win.ToggleModeBtn,
                            win.MinimizeWindowBtn,
                            win.MaximizeRestoreWindowBtn,
                            win.CloseWindowBtn
                        };
                        foreach (var ctrl in interactiveControls)
                        {
                            Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(ctrl));
                        }

                        // Center drag region, title text, and static brand icon must NOT block window drag/double-click
                        Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(win.TitleBarCenterHost));
                        Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(win.MergedTitleText));
                        Assert.Null(win.FindName("AppBrandIcon"));
                        var brandIcon = Assert.IsType<Image>(win.FindName("TitleBarBrandIcon"));
                        Assert.NotNull(brandIcon.Source);
                        Assert.Contains("Assets/Brand/AutoLabel.ico", brandIcon.Source.ToString(), StringComparison.OrdinalIgnoreCase);
                        Assert.Null(brandIcon.ToolTip);
                        Assert.False(brandIcon.IsHitTestVisible);
                        Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(brandIcon));

                        // 3. Design mode left control order (strict PRD T2.11 + T2.25 order)
                        var designLeftNames = GetVisibleChildrenInOrder(win.TitleBarLeftPanel)
                            .Select(fe => fe.Name)
                            .ToList();
                        Assert.Equal(
                            new[]
                            {
                                "TitleBarBrandIcon",
                                "FileMenuHost",
                                "ToolsMenuHost",
                                "HelpMenuHost",
                                "QuickNewTemplateBtn",
                                "SaveTemplateBtn",
                                "DesignerPrintBtn",
                                "DesignerPreviewBtn",
                                "TitleBarDividerUndo",
                                "UndoBtn",
                                "RedoBtn",
                                "TitleBarDividerConfig",
                                "PageSetupBtn",
                                "FieldManagerBtn"
                            },
                            designLeftNames);

                        // Pure icon undo/redo have complete tooltips
                        Assert.Contains("Ctrl+Z", win.UndoBtn.ToolTip?.ToString() ?? string.Empty);
                        Assert.Contains("Ctrl+Y", win.RedoBtn.ToolTip?.ToString() ?? string.Empty);

                        // Compact title in initial design mode (no version, no old prefix)
                        Assert.Equal("空白模板 · 模板设计", win.Title);
                        Assert.Equal("空白模板 · 模板设计", win.MergedTitleText.Text);
                        Assert.DoesNotContain("v1.0.0", win.Title);
                        Assert.DoesNotContain("AutoLabel —", win.Title);

                        // Open template and verify compact title updates in both modes
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        Assert.Equal("shipping_label_v2.albl · 模板设计", win.Title);
                        Assert.Equal("shipping_label_v2.albl · 模板设计", win.MergedTitleText.Text);

                        // 4. Daily mode left control order: only Brand Icon + Divider + Open Template
                        win.SetDesignMode(false);
                        var dailyLeftNames = GetVisibleChildrenInOrder(win.TitleBarLeftPanel)
                            .Select(fe => fe.Name)
                            .ToList();
                        Assert.Equal(
                            new[]
                            {
                                "TitleBarBrandIcon",
                                "TitleBarDividerDaily",
                                "DailyOpenTemplateBtn"
                            },
                            dailyLeftNames);
                        Assert.Equal("shipping_label_v2.albl · 日常打印", win.Title);
                        Assert.Equal("shipping_label_v2.albl · 日常打印", win.MergedTitleText.Text);

                        // 5. Maximized edge compensation & restore icon toggle
                        Assert.Equal(new Thickness(0), win.RootLayoutGrid.Margin);
                        Assert.Equal(Visibility.Visible, win.MaximizeWindowIcon.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.RestoreWindowIcon.Visibility);
                        Assert.Equal("最大化", win.MaximizeRestoreWindowBtn.ToolTip?.ToString());

                        win.WindowState = WindowState.Maximized;
                        win.SyncWindowChromeStateForTest();
                        var maxMargin = win.RootLayoutGrid.Margin;
                        Assert.True(maxMargin.Left >= 7 && maxMargin.Top >= 7 && maxMargin.Right >= 7 && maxMargin.Bottom >= 7,
                            $"Expected >=7px maximized edge compensation on all sides, actual: {maxMargin}");
                        Assert.Equal(Visibility.Collapsed, win.MaximizeWindowIcon.Visibility);
                        Assert.Equal(Visibility.Visible, win.RestoreWindowIcon.Visibility);
                        Assert.Equal("向下还原", win.MaximizeRestoreWindowBtn.ToolTip?.ToString());

                        win.WindowState = WindowState.Normal;
                        win.SyncWindowChromeStateForTest();
                        Assert.Equal(new Thickness(0), win.RootLayoutGrid.Margin);
                        Assert.Equal(Visibility.Visible, win.MaximizeWindowIcon.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.RestoreWindowIcon.Visibility);
                        Assert.Equal("最大化", win.MaximizeRestoreWindowBtn.ToolTip?.ToString());

                        // 6. Active / Inactive visual feedback (Scheme A industrial cool-gray chrome)
                        win.ApplyWindowActiveVisualStateForTest(isActive: false);
                        Assert.Equal("#EDF1F6", ((SolidColorBrush)win.MergedTitleBar.Background).Color.ToString().Replace("#FF", "#"));
                        Assert.Equal("#94A3B8", ((SolidColorBrush)win.MergedTitleText.Foreground).Color.ToString().Replace("#FF", "#"));

                        win.ApplyWindowActiveVisualStateForTest(isActive: true);
                        Assert.Equal("#E5EAF0", ((SolidColorBrush)win.MergedTitleBar.Background).Color.ToString().Replace("#FF", "#"));
                        Assert.Equal("#475569", ((SolidColorBrush)win.MergedTitleText.Foreground).Color.ToString().Replace("#FF", "#"));
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_23_28_MinWidth1120_LongTemplateName_NoClipping_NoOverlap_AndEllipsis()
        {
            var dir = CreateTempDir();
            try
            {
                var longFileName = "ACME_ULTRA_LONG_SHIPPING_LABEL_TEMPLATE_2026_PRODUCTION_LINE_A_STATION_09_V12.albl";
                var tplPath = SaveSampleTemplate(dir, longFileName);

                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        Assert.Equal(TextTrimming.CharacterEllipsis, win.MergedTitleText.TextTrimming);
                        Assert.Equal(TextWrapping.NoWrap, win.MergedTitleText.TextWrapping);

                        foreach (var designMode in new[] { true, false })
                        {
                            win.SetDesignMode(designMode);
                            win.MergedTitleBar.Measure(new Size(1120, 40));
                            win.MergedTitleBar.Arrange(new Rect(0, 0, 1120, 40));
                            win.MergedTitleBar.UpdateLayout();

                            var leftBounds = win.TitleBarLeftPanel.TransformToAncestor(win.MergedTitleBar)
                                .TransformBounds(new Rect(0, 0, win.TitleBarLeftPanel.ActualWidth, win.TitleBarLeftPanel.ActualHeight));
                            var centerBounds = win.TitleBarCenterHost.TransformToAncestor(win.MergedTitleBar)
                                .TransformBounds(new Rect(0, 0, win.TitleBarCenterHost.ActualWidth, win.TitleBarCenterHost.ActualHeight));
                            var rightBounds = win.TitleBarRightPanel.TransformToAncestor(win.MergedTitleBar)
                                .TransformBounds(new Rect(0, 0, win.TitleBarRightPanel.ActualWidth, win.TitleBarRightPanel.ActualHeight));

                            Assert.True(win.MergedTitleBar.ActualHeight <= 40.5, "Title bar must remain single-row 40px.");
                            Assert.True(leftBounds.Width > 0 && rightBounds.Width > 0);
                            Assert.True(centerBounds.Width >= 80, $"Expected >=80px draggable center region at 1120px width, actual={centerBounds.Width:F1}");
                            Assert.True(leftBounds.Right <= centerBounds.Left + 0.5, $"Left panel ({leftBounds.Right:F1}) overlaps center ({centerBounds.Left:F1}).");
                            Assert.True(centerBounds.Right <= rightBounds.Left + 0.5, $"Center ({centerBounds.Right:F1}) overlaps right panel ({rightBounds.Left:F1}).");
                            Assert.True(rightBounds.Right <= 1120.5, $"Right panel clipped beyond 1120px: right={rightBounds.Right:F1}");
                            Assert.True(win.MergedTitleText.ActualWidth <= centerBounds.Width + 0.5,
                                $"Long title text ({win.MergedTitleText.ActualWidth:F1}) must trim within center host ({centerBounds.Width:F1}).");

                            // Every visible right-side button (MCP, ToggleMode, Min/Max/Close) must fit cleanly inside 1120px
                            foreach (var btn in new[] { win.McpStatusBadgeBtn, win.ToggleModeBtn, win.MinimizeWindowBtn, win.MaximizeRestoreWindowBtn, win.CloseWindowBtn })
                            {
                                var b = btn.TransformToAncestor(win.MergedTitleBar)
                                    .TransformBounds(new Rect(0, 0, btn.ActualWidth, btn.ActualHeight));
                                Assert.True(b.Width > 0 && b.Height > 0, $"Button {btn.Name} collapsed.");
                                Assert.True(b.Right <= 1120.5, $"Button {btn.Name} clipped at right={b.Right:F1}.");
                            }
                        }
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_24_FileDropdownMenu_DailyReadOnlyGuards_AndUnsavedPrintGate()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "file_menu_guard.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out var backend);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                        // Design mode: default Popup has StaysOpen=false (auto-closes on outside click in real window)
                        Assert.False(win.FileMenuPopup.StaysOpen);

                        // Open File dropdown and verify 4 core items (BTW/shell moved to Tools dropdown in T2.25)
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);
                        Assert.Equal(Visibility.Visible, win.OpenTemplateMenuBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.NewTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveTemplateMenuBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveAsBtn.Visibility);
                        Assert.True(IsDescendantOf(win.OpenTemplateMenuBtn, win.FileMenuPopupContent));
                        Assert.False(IsDescendantOf(win.MigrationWizardBtn, win.FileMenuPopupContent));
                        Assert.True(IsDescendantOf(win.MigrationWizardBtn, win.ToolsMenuPopupContent));

                        // Invoke New Template from File dropdown -> creates tab & closes popup
                        var tabCountBefore = win.OpenTabCountForTest;
                        ClickButton(win.NewTemplateBtn);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.Equal(tabCountBefore + 1, win.OpenTabCountForTest);

                        // Invoke Migration from Tools dropdown -> increments attempt & closes popup
                        ClickButton(win.ToolsMenuBtn);
                        Assert.True(win.IsToolsMenuOpenForTest);
                        var migBefore = win.MigrationOpenAttemptCountForTest;
                        ClickButton(win.MigrationWizardBtn);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.Equal(migBefore + 1, win.MigrationOpenAttemptCountForTest);

                        // Switch back to opened file tab, make unsaved edit, then switch to Daily Print mode
                        Assert.True(win.SwitchToTabForTest(0));
                        var initialCount = win.CurrentTemplateForTest!.Elements.Count;
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.True(win.HandleCanvasMouseDownForTest(
                            new CanvasPoint(20, 20),
                            new CanvasSize(400, 250),
                            isCtrlPressed: false));
                        Assert.Equal(initialCount + 1, win.CurrentTemplateForTest!.Elements.Count);

                        // Open FileMenuPopup then switch to daily mode -> popup must force-close and all design entries hide
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);
                        win.SetDesignMode(false);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.Equal(Visibility.Collapsed, win.FileMenuBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.NewTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.SaveTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.SaveTemplateMenuBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.SaveAsBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.MigrationWizardBtn.Visibility);

                        // Direct clicks in daily mode must be blocked by read-only guards
                        var tabsInDaily = win.OpenTabCountForTest;
                        var migInDaily = win.MigrationOpenAttemptCountForTest;
                        ClickButton(win.FileMenuBtn);
                        Assert.False(win.IsFileMenuOpenForTest);
                        ClickButton(win.NewTemplateBtn);
                        Assert.Equal(tabsInDaily, win.OpenTabCountForTest);
                        ClickButton(win.MigrationWizardBtn);
                        Assert.Equal(migInDaily, win.MigrationOpenAttemptCountForTest);
                        Assert.False(win.SaveCurrentTemplateForTestAsync().GetAwaiter().GetResult());

                        // Unsaved modification still blocks printing in Daily Print mode
                        var printResult = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(printResult);
                        Assert.False(printResult!.Submitted);
                        Assert.Empty(backend.SubmittedJobs);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_25_BottomStatusBarPageSpecPill_UpdatesAndHonorsDualModeReadOnly()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "page_spec_pill.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                        // PageSpecText must reside inside StatusPageSpecBtn (bottom status bar), NOT inside MergedTitleBar
                        Assert.True(IsDescendantOf(win.PageSpecText, win.StatusPageSpecBtn));
                        Assert.False(IsDescendantOf(win.PageSpecText, win.MergedTitleBar));

                        // Update page setup -> PageSpecText reflects new dimensions/columns/gap/offset
                        Assert.True(win.ApplyPageSetupForTest(
                            new PageSetup
                            {
                                LabelWidthMm = 60,
                                LabelHeightMm = 40,
                                Columns = 2,
                                ColumnGapMm = 2,
                                RowGapMm = 2
                            },
                            new PrintOffset { OffsetXMm = 1.5, OffsetYMm = -0.5 }));
                        Assert.Contains("60×40 mm", win.PageSpecText.Text);
                        Assert.Contains("2 列", win.PageSpecText.Text);
                        Assert.Contains("间距 2 mm", win.PageSpecText.Text);

                        // Design mode: bottom paper spec pill is enabled and opens Page Setup
                        Assert.True(win.StatusPageSpecBtn.IsEnabled);
                        var beforeDesignClick = win.PageSetupOpenAttemptCountForTest;
                        ClickButton(win.StatusPageSpecBtn);
                        Assert.Equal(beforeDesignClick + 1, win.PageSetupOpenAttemptCountForTest);

                        // Daily mode: bottom paper spec pill is disabled/read-only and ignores click
                        win.SetDesignMode(false);
                        Assert.False(win.StatusPageSpecBtn.IsEnabled);
                        var beforeDailyClick = win.PageSetupOpenAttemptCountForTest;
                        ClickButton(win.StatusPageSpecBtn);
                        Assert.Equal(beforeDailyClick, win.PageSetupOpenAttemptCountForTest);

                        // Return to design mode: re-enabled
                        win.SetDesignMode(true);
                        Assert.True(win.StatusPageSpecBtn.IsEnabled);

                        // Verify shortcuts in Design Mode: Ctrl+O / Ctrl+N / Ctrl+S / Ctrl+Shift+S / Ctrl+P / Ctrl+Z / Ctrl+Y / F5 / F9
                        var openBefore = win.OpenTemplateDialogAttemptCountForTest;
                        Assert.True(win.DispatchWindowShortcutForTest(Key.O, ModifierKeys.Control));
                        Assert.Equal(openBefore + 1, win.OpenTemplateDialogAttemptCountForTest);

                        var saveAsBefore = win.SaveAsDialogAttemptCountForTest;
                        Assert.True(win.DispatchWindowShortcutForTest(Key.S, ModifierKeys.Control | ModifierKeys.Shift));
                        Assert.Equal(saveAsBefore + 1, win.SaveAsDialogAttemptCountForTest);

                        var previewBefore = win.PreviewDialogAttemptCountForTest;
                        Assert.True(win.DispatchWindowShortcutForTest(Key.F5, ModifierKeys.None));
                        Assert.Equal(previewBefore + 1, win.PreviewDialogAttemptCountForTest);

                        var printBefore = win.PrintTriggerAttemptCountForTest;
                        Assert.True(win.DispatchWindowShortcutForTest(Key.F9, ModifierKeys.None));
                        Assert.Equal(printBefore + 1, win.PrintTriggerAttemptCountForTest);
                        Assert.True(win.DispatchWindowShortcutForTest(Key.P, ModifierKeys.Control));
                        Assert.Equal(printBefore + 2, win.PrintTriggerAttemptCountForTest);

                        // Undo/Redo shortcuts (Ctrl+Z / Ctrl+Y) work in Design Mode
                        var countBeforeEdit = win.CurrentTemplateForTest!.Elements.Count;
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.True(win.HandleCanvasMouseDownForTest(
                            new CanvasPoint(20, 20),
                            new CanvasSize(400, 250),
                            isCtrlPressed: false));
                        Assert.Equal(countBeforeEdit + 1, win.CurrentTemplateForTest!.Elements.Count);
                        Assert.True(win.DispatchWindowShortcutForTest(Key.Z, ModifierKeys.Control));
                        Assert.Equal(countBeforeEdit, win.CurrentTemplateForTest!.Elements.Count);
                        Assert.True(win.DispatchWindowShortcutForTest(Key.Y, ModifierKeys.Control));
                        Assert.Equal(countBeforeEdit + 1, win.CurrentTemplateForTest!.Elements.Count);

                        // Ctrl+N works in Design Mode
                        var tabsBeforeN = win.OpenTabCountForTest;
                        Assert.True(win.DispatchWindowShortcutForTest(Key.N, ModifierKeys.Control));
                        Assert.Equal(tabsBeforeN + 1, win.OpenTabCountForTest);
                        Assert.True(win.SwitchToTabForTest(0));

                        // Switch to Daily Print Mode: editing shortcuts (Ctrl+N / Ctrl+S / Ctrl+Shift+S / Ctrl+Z / Ctrl+Y) must be blocked; Ctrl+O / Ctrl+P / F5 / F9 remain active
                        win.SetDesignMode(false);
                        var tabsInDaily = win.OpenTabCountForTest;
                        var saveAsInDaily = win.SaveAsDialogAttemptCountForTest;
                        var elemCountInDaily = win.CurrentTemplateForTest!.Elements.Count;
                        Assert.False(win.DispatchWindowShortcutForTest(Key.N, ModifierKeys.Control));
                        Assert.Equal(tabsInDaily, win.OpenTabCountForTest);
                        Assert.False(win.DispatchWindowShortcutForTest(Key.S, ModifierKeys.Control));
                        Assert.False(win.DispatchWindowShortcutForTest(Key.S, ModifierKeys.Control | ModifierKeys.Shift));
                        Assert.Equal(saveAsInDaily, win.SaveAsDialogAttemptCountForTest);
                        Assert.False(win.DispatchWindowShortcutForTest(Key.Z, ModifierKeys.Control));
                        Assert.False(win.DispatchWindowShortcutForTest(Key.Y, ModifierKeys.Control));
                        Assert.Equal(elemCountInDaily, win.CurrentTemplateForTest!.Elements.Count);

                        var openInDaily = win.OpenTemplateDialogAttemptCountForTest;
                        var previewInDaily = win.PreviewDialogAttemptCountForTest;
                        var printInDaily = win.PrintTriggerAttemptCountForTest;
                        Assert.True(win.DispatchWindowShortcutForTest(Key.O, ModifierKeys.Control));
                        Assert.Equal(openInDaily + 1, win.OpenTemplateDialogAttemptCountForTest);
                        Assert.True(win.DispatchWindowShortcutForTest(Key.F5, ModifierKeys.None));
                        Assert.Equal(previewInDaily + 1, win.PreviewDialogAttemptCountForTest);
                        Assert.True(win.DispatchWindowShortcutForTest(Key.F9, ModifierKeys.None));
                        Assert.True(win.DispatchWindowShortcutForTest(Key.P, ModifierKeys.Control));
                        Assert.Equal(printInDaily + 2, win.PrintTriggerAttemptCountForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_26_McpPill_AndModeToggleRoundTrip_PreservesWorkspacesAndUnsavedState()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "mcp_toggle_roundtrip.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                        // Design mode: MCP pill visible and clickable
                        Assert.Equal(Visibility.Visible, win.McpStatusBadgeBtn.Visibility);
                        var mcpBefore = win.McpSettingsOpenAttemptCountForTest;
                        ClickButton(win.McpStatusBadgeBtn);
                        Assert.Equal(mcpBefore + 1, win.McpSettingsOpenAttemptCountForTest);

                        // Make an unsaved edit on canvas
                        var countBefore = win.CurrentTemplateForTest!.Elements.Count;
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.True(win.HandleCanvasMouseDownForTest(
                            new CanvasPoint(25, 25),
                            new CanvasSize(400, 250),
                            isCtrlPressed: false));
                        Assert.Equal(countBefore + 1, win.CurrentTemplateForTest!.Elements.Count);
                        Assert.True(win.UndoBtn.IsEnabled);

                        // Toggle to Daily Print mode -> MCP remains visible & clickable, designer hidden
                        ClickButton(win.ToggleModeBtn);
                        Assert.False(win.IsDesignModeForTest);
                        Assert.Equal(Visibility.Visible, win.DailyPrintPanel.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.DesignerPanel.Visibility);
                        Assert.Equal(Visibility.Visible, win.McpStatusBadgeBtn.Visibility);
                        ClickButton(win.McpStatusBadgeBtn);
                        Assert.Equal(mcpBefore + 2, win.McpSettingsOpenAttemptCountForTest);

                        // Toggle back to Design mode -> Designer ribbon & canvas state preserved
                        ClickButton(win.ToggleModeBtn);
                        Assert.True(win.IsDesignModeForTest);
                        Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.DailyPrintPanel.Visibility);
                        Assert.Equal(countBefore + 1, win.CurrentTemplateForTest!.Elements.Count);
                        Assert.True(win.UndoBtn.IsEnabled);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_24b_FileMenuPopup_EscapeClosesFromWindowAndPopupContent_WithoutCancellingCanvasTool()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "file_menu_esc.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                        // 1. Window-layer Escape closes FileMenuPopup and sets e.Handled = true without cancelling armed canvas tool
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);

                        var winEscArgs = RaiseKeyEvent(win, UIElement.KeyDownEvent, Key.Escape);
                        Assert.True(winEscArgs.Handled);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.False(win.FileMenuPopup.IsOpen);

                        // Armed text placement tool must still be active (Esc was consumed by FileMenuPopup)
                        var countBefore = win.CurrentTemplateForTest!.Elements.Count;
                        Assert.True(win.HandleCanvasMouseDownForTest(
                            new CanvasPoint(30, 30),
                            new CanvasSize(400, 250),
                            isCtrlPressed: false));
                        Assert.Equal(countBefore + 1, win.CurrentTemplateForTest!.Elements.Count);

                        // 2. Popup content-layer PreviewKeyDown Escape closes FileMenuPopup and marks e.Handled = true
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);

                        var popupEscArgs = RaiseKeyEvent(win.FileMenuPopupContent, Keyboard.PreviewKeyDownEvent, Key.Escape);
                        Assert.True(popupEscArgs.Handled);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.False(win.FileMenuPopup.IsOpen);

                        // 3. Child button inside Popup also routes PreviewKeyDown Escape to close FileMenuPopup
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);

                        var childEscArgs = RaiseKeyEvent(win.OpenTemplateMenuBtn, Keyboard.PreviewKeyDownEvent, Key.Escape);
                        Assert.True(childEscArgs.Handled);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.False(win.FileMenuPopup.IsOpen);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_23b_ComputeMaximizedContentCompensation_ConvertsSystemMetricsByDpi_AndFallsBackSafely()
        {
            var fallback = new Thickness(4, 4, 4, 4);

            // 100% DPI (96 DPI): (4 + 4) / 1.0 = 8.0 DIP
            var dpi100 = MainWindow.ComputeMaximizedContentCompensation(4, 4, 4, 1.0, 1.0, fallback);
            Assert.Equal(8.0, dpi100.Left, 6);
            Assert.Equal(8.0, dpi100.Top, 6);
            Assert.Equal(8.0, dpi100.Right, 6);
            Assert.Equal(8.0, dpi100.Bottom, 6);

            // 125% DPI (120 DPI): (5 + 5) / 1.25 = 8.0 DIP; asymmetric physical pixels (4 + 4) / 1.25 = 6.4 DIP
            var dpi125Scaled = MainWindow.ComputeMaximizedContentCompensation(5, 5, 5, 1.25, 1.25, fallback);
            Assert.Equal(8.0, dpi125Scaled.Left, 6);
            Assert.Equal(8.0, dpi125Scaled.Top, 6);

            var dpi125Raw = MainWindow.ComputeMaximizedContentCompensation(4, 4, 4, 1.25, 1.25, fallback);
            Assert.Equal(6.4, dpi125Raw.Left, 6);
            Assert.Equal(6.4, dpi125Raw.Top, 6);

            // 150% DPI (144 DPI): (6 + 6) / 1.5 = 8.0 DIP; raw (4 + 5) / 1.5 = 6.0 DIP
            var dpi150 = MainWindow.ComputeMaximizedContentCompensation(6, 6, 6, 1.5, 1.5, fallback);
            Assert.Equal(8.0, dpi150.Left, 6);
            Assert.Equal(8.0, dpi150.Top, 6);

            var dpi150Raw = MainWindow.ComputeMaximizedContentCompensation(4, 4, 5, 1.5, 1.5, fallback);
            Assert.Equal(6.0, dpi150Raw.Left, 6);
            Assert.Equal(6.0, dpi150Raw.Top, 6);

            // 200% DPI (192 DPI): (8 + 8) / 2.0 = 8.0 DIP; raw (4 + 4) / 2.0 = 4.0 DIP
            var dpi200 = MainWindow.ComputeMaximizedContentCompensation(8, 8, 8, 2.0, 2.0, fallback);
            Assert.Equal(8.0, dpi200.Left, 6);
            Assert.Equal(8.0, dpi200.Top, 6);

            var dpi200Raw = MainWindow.ComputeMaximizedContentCompensation(4, 4, 4, 2.0, 2.0, fallback);
            Assert.Equal(4.0, dpi200Raw.Left, 6);
            Assert.Equal(4.0, dpi200Raw.Top, 6);

            // Invalid metrics / invalid DPI safely fall back to SystemParameters.WindowResizeBorderThickness
            Assert.Equal(fallback, MainWindow.ComputeMaximizedContentCompensation(0, 4, 4, 1.0, 1.0, fallback));
            Assert.Equal(fallback, MainWindow.ComputeMaximizedContentCompensation(4, 0, 4, 1.0, 1.0, fallback));
            Assert.Equal(fallback, MainWindow.ComputeMaximizedContentCompensation(4, 4, -1, 1.0, 1.0, fallback));
            Assert.Equal(fallback, MainWindow.ComputeMaximizedContentCompensation(4, 4, 4, 0.0, 1.0, fallback));
            Assert.Equal(fallback, MainWindow.ComputeMaximizedContentCompensation(4, 4, 4, 1.0, double.NaN, fallback));
        }

        [Fact]
        public void TC_UI_23c_MaximizedWindow_DpiChanged_RecomputesCompensationUsingTargetMonitorDpi()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        var requestedDpis = new List<(int Index, uint Dpi)>();
                        win.SystemMetricForDpiProviderForTest = (nIndex, dpi) =>
                        {
                            requestedDpis.Add((nIndex, dpi));
                            return dpi switch
                            {
                                144 => nIndex == 92 ? 6 : 6, // 150% DPI: (6 + 6) / 1.5 = 8.0 DIP
                                192 => nIndex == 92 ? 6 : 10, // 200% DPI: (10 + 6) / 2.0 = 8.0 DIP (distinct px)
                                120 => nIndex == 92 ? 4 : 5, // 125% DPI: (5 + 4) / 1.25 = 7.2 DIP
                                _ => 4
                            };
                        };

                        win.WindowState = WindowState.Maximized;
                        requestedDpis.Clear();

                        // Move maximized window from 100% monitor to 125% monitor
                        win.HandleDpiChangedForTest(new DpiScale(1.0, 1.0), new DpiScale(1.25, 1.25));
                        Assert.Contains((32, 120u), requestedDpis);
                        Assert.Contains((33, 120u), requestedDpis);
                        Assert.Contains((92, 120u), requestedDpis);
                        Assert.Equal(7.2, win.RootLayoutGrid.Margin.Left, 6);
                        Assert.Equal(7.2, win.RootLayoutGrid.Margin.Top, 6);

                        // Move maximized window from 125% monitor to 150% monitor
                        requestedDpis.Clear();
                        win.HandleDpiChangedForTest(new DpiScale(1.25, 1.25), new DpiScale(1.5, 1.5));
                        Assert.Contains((32, 144u), requestedDpis);
                        Assert.Contains((33, 144u), requestedDpis);
                        Assert.Contains((92, 144u), requestedDpis);
                        Assert.Equal(8.0, win.RootLayoutGrid.Margin.Left, 6);
                        Assert.Equal(8.0, win.RootLayoutGrid.Margin.Top, 6);

                        // Normal window stays at zero margin across DPI changes
                        win.WindowState = WindowState.Normal;
                        win.SyncWindowChromeStateForTest();
                        Assert.Equal(new Thickness(0), win.RootLayoutGrid.Margin);
                        win.HandleDpiChangedForTest(new DpiScale(1.5, 1.5), new DpiScale(2.0, 2.0));
                        Assert.Equal(new Thickness(0), win.RootLayoutGrid.Margin);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_35_TitleBarQuickNewAndBtwConvertButtons_Click_MenuPreserved_AndDailyReadOnly()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        // Design mode: QuickNewTemplateBtn is visible, QuickBtwConvertBtn removed in T2.25, Tools/Help menus visible and chrome hit-test visible
                        Assert.Equal(Visibility.Visible, win.QuickNewTemplateBtn.Visibility);
                        Assert.Null(win.FindName("QuickBtwConvertBtn"));
                        Assert.Equal(Visibility.Visible, win.ToolsMenuBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.HelpMenuBtn.Visibility);
                        Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(win.QuickNewTemplateBtn));
                        Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(win.ToolsMenuBtn));
                        Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(win.HelpMenuBtn));

                        var designLeftNames = GetVisibleChildrenInOrder(win.TitleBarLeftPanel)
                            .Select(fe => fe.Name)
                            .ToList();
                        Assert.Equal(
                            new[]
                            {
                                "TitleBarBrandIcon",
                                "FileMenuHost",
                                "ToolsMenuHost",
                                "HelpMenuHost",
                                "QuickNewTemplateBtn",
                                "SaveTemplateBtn",
                                "DesignerPrintBtn",
                                "DesignerPreviewBtn",
                                "TitleBarDividerUndo",
                                "UndoBtn",
                                "RedoBtn",
                                "TitleBarDividerConfig",
                                "PageSetupBtn",
                                "FieldManagerBtn"
                            },
                            designLeftNames);

                        // Clicking QuickNewTemplateBtn creates a new template tab
                        var tabsBefore = win.OpenTabCountForTest;
                        ClickButton(win.QuickNewTemplateBtn);
                        Assert.Equal(tabsBefore + 1, win.OpenTabCountForTest);

                        // File dropdown preserves 4 core items and remains functional
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);
                        Assert.Equal(Visibility.Visible, win.OpenTemplateMenuBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.NewTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveTemplateMenuBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveAsBtn.Visibility);

                        ClickButton(win.NewTemplateBtn);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.Equal(tabsBefore + 2, win.OpenTabCountForTest);

                        // Clicking BTW Convert in Tools dropdown triggers read-only BarTender migration wizard entry
                        var migBefore = win.MigrationOpenAttemptCountForTest;
                        ClickButton(win.ToolsMenuBtn);
                        Assert.True(win.IsToolsMenuOpenForTest);
                        ClickButton(win.MigrationWizardBtn);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.Equal(migBefore + 1, win.MigrationOpenAttemptCountForTest);

                        // Daily mode: QuickNewTemplateBtn, ToolsMenuBtn, and HelpMenuBtn are hidden and read-only guard blocks invocation
                        win.SetDesignMode(false);
                        Assert.Equal(Visibility.Collapsed, win.QuickNewTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.ToolsMenuBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.HelpMenuBtn.Visibility);

                        var dailyLeftNames = GetVisibleChildrenInOrder(win.TitleBarLeftPanel)
                            .Select(fe => fe.Name)
                            .ToList();
                        Assert.Equal(
                            new[]
                            {
                                "TitleBarBrandIcon",
                                "TitleBarDividerDaily",
                                "DailyOpenTemplateBtn"
                            },
                            dailyLeftNames);

                        var tabsDaily = win.OpenTabCountForTest;
                        var migDaily = win.MigrationOpenAttemptCountForTest;
                        ClickButton(win.QuickNewTemplateBtn);
                        ClickButton(win.ToolsMenuBtn);
                        ClickButton(win.MigrationWizardBtn);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.Equal(tabsDaily, win.OpenTabCountForTest);
                        Assert.Equal(migDaily, win.MigrationOpenAttemptCountForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_36_MinWidth1120_WithAiAssistant_QuickButtons_NoClipping_AndCenterDragAtLeast80()
        {
            var dir = CreateTempDir();
            try
            {
                var longTplPath = SaveSampleTemplate(dir, "very_long_production_shipping_label_template_name_2026_rev15_final_release.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(longTplPath).GetAwaiter().GetResult());
                        win.SetDesignMode(true);
                        Assert.Equal(Visibility.Visible, win.AiAssistantToggleBtn.Visibility);

                        win.Width = 1120;
                        win.Height = 680;
                        win.MergedTitleBar.Measure(new Size(1120, 40));
                        win.MergedTitleBar.Arrange(new Rect(0, 0, 1120, 40));
                        win.MergedTitleBar.UpdateLayout();

                        var leftBounds = win.TitleBarLeftPanel
                            .TransformToAncestor(win.MergedTitleBar)
                            .TransformBounds(new Rect(0, 0, win.TitleBarLeftPanel.ActualWidth, win.TitleBarLeftPanel.ActualHeight));
                        var centerBounds = win.TitleBarCenterHost
                            .TransformToAncestor(win.MergedTitleBar)
                            .TransformBounds(new Rect(0, 0, win.TitleBarCenterHost.ActualWidth, win.TitleBarCenterHost.ActualHeight));
                        var rightBounds = win.TitleBarRightPanel
                            .TransformToAncestor(win.MergedTitleBar)
                            .TransformBounds(new Rect(0, 0, win.TitleBarRightPanel.ActualWidth, win.TitleBarRightPanel.ActualHeight));

                        Assert.True(leftBounds.Right <= centerBounds.Left + 0.5,
                            $"Left panel ({leftBounds.Right:F1}) overlapped center region ({centerBounds.Left:F1})");
                        Assert.True(centerBounds.Right <= rightBounds.Left + 0.5,
                            $"Center region ({centerBounds.Right:F1}) overlapped right panel ({rightBounds.Left:F1})");
                        Assert.True(centerBounds.Width >= 80,
                            $"Expected >=80px draggable center region at 1120px with AI Assistant visible, actual={centerBounds.Width:F1}");
                        Assert.True(rightBounds.Right <= 1120.5,
                            $"Right panel clipped beyond 1120px: right={rightBounds.Right:F1}");
                        Assert.True(win.MergedTitleText.ActualWidth <= centerBounds.Width + 0.5,
                            $"Long title text ({win.MergedTitleText.ActualWidth:F1}) exceeded center host ({centerBounds.Width:F1}).");

                        // Verify menu/quick buttons and right controls have positive non-clipped bounds inside 40px single row
                        var checkedButtons = new Button[]
                        {
                            win.FileMenuBtn,
                            win.ToolsMenuBtn,
                            win.HelpMenuBtn,
                            win.QuickNewTemplateBtn,
                            win.SaveTemplateBtn,
                            win.DesignerPrintBtn,
                            win.DesignerPreviewBtn,
                            win.PageSetupBtn,
                            win.FieldManagerBtn,
                            win.McpStatusBadgeBtn,
                            win.AiAssistantToggleBtn,
                            win.ToggleModeBtn,
                            win.MinimizeWindowBtn,
                            win.MaximizeRestoreWindowBtn,
                            win.CloseWindowBtn
                        };
                        foreach (var btn in checkedButtons)
                        {
                            var b = btn.TransformToAncestor(win.MergedTitleBar)
                                .TransformBounds(new Rect(0, 0, btn.ActualWidth, btn.ActualHeight));
                            Assert.True(b.Width > 0 && b.Height > 0 && b.Height <= 40.5,
                                $"Button {btn.Name} invalid bounds: {b}");
                            Assert.True(b.Left >= -0.5 && b.Right <= 1120.5,
                                $"Button {btn.Name} clipped horizontally: {b}");
                        }
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_59_ToolsAndHelpMenus_Items_MutualExclusion_CloseTriggers_AndArrowNudgeIsolation()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "tools_help_menus.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        win.SetDesignMode(true);

                        // 1. StaysOpen=false on all three dropdowns
                        Assert.False(win.FileMenuPopup.StaysOpen);
                        Assert.False(win.ToolsMenuPopup.StaysOpen);
                        Assert.False(win.HelpMenuPopup.StaysOpen);

                        // 2. Verify Tools dropdown hosts 5 expected items and Help dropdown hosts 3 expected items
                        Assert.True(IsDescendantOf(win.MigrationWizardBtn, win.ToolsMenuPopupContent));
                        Assert.True(IsDescendantOf(win.ToolsMcpSettingsMenuBtn, win.ToolsMenuPopupContent));
                        Assert.True(IsDescendantOf(win.ToolsAiSettingsMenuBtn, win.ToolsMenuPopupContent));
                        Assert.True(IsDescendantOf(win.RegisterShellAssocMenuBtn, win.ToolsMenuPopupContent));
                        Assert.True(IsDescendantOf(win.UnregisterShellAssocMenuBtn, win.ToolsMenuPopupContent));

                        Assert.True(IsDescendantOf(win.ShortcutGuideMenuBtn, win.HelpMenuPopupContent));
                        Assert.True(IsDescendantOf(win.OpenLogsFolderMenuBtn, win.HelpMenuPopupContent));
                        Assert.True(IsDescendantOf(win.AboutVersionMenuBtn, win.HelpMenuPopupContent));

                        // 3. Mutual exclusion between File, Tools, and Help menus
                        ClickButton(win.FileMenuBtn);
                        Assert.True(win.IsFileMenuOpenForTest);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.False(win.IsHelpMenuOpenForTest);

                        ClickButton(win.ToolsMenuBtn);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.True(win.IsToolsMenuOpenForTest);
                        Assert.False(win.IsHelpMenuOpenForTest);

                        ClickButton(win.HelpMenuBtn);
                        Assert.False(win.IsFileMenuOpenForTest);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.True(win.IsHelpMenuOpenForTest);

                        // 4. Esc closes Help and Tools menus cleanly
                        Assert.True(win.DispatchWindowShortcutForTest(Key.Escape));
                        Assert.False(win.IsHelpMenuOpenForTest);

                        ClickButton(win.ToolsMenuBtn);
                        Assert.True(win.IsToolsMenuOpenForTest);
                        Assert.True(win.DispatchWindowShortcutForTest(Key.Escape));
                        Assert.False(win.IsToolsMenuOpenForTest);

                        // 5. Window deactivation closes open Tools/Help menus
                        ClickButton(win.ToolsMenuBtn);
                        Assert.True(win.IsToolsMenuOpenForTest);
                        win.SimulateWindowDeactivatedForTest();
                        Assert.False(win.IsToolsMenuOpenForTest);

                        ClickButton(win.HelpMenuBtn);
                        Assert.True(win.IsHelpMenuOpenForTest);
                        win.SimulateWindowDeactivatedForTest();
                        Assert.False(win.IsHelpMenuOpenForTest);

                        // 6. Tools menu entries: MCP settings & AI settings trigger existing entry points and close popup
                        var mcpBefore = win.McpSettingsOpenAttemptCountForTest;
                        ClickButton(win.ToolsMenuBtn);
                        ClickButton(win.ToolsMcpSettingsMenuBtn);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.Equal(mcpBefore + 1, win.McpSettingsOpenAttemptCountForTest);

                        var aiBefore = win.AiSettingsOpenAttemptCountForTest;
                        ClickButton(win.ToolsMenuBtn);
                        ClickButton(win.ToolsAiSettingsMenuBtn);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.Equal(aiBefore + 1, win.AiSettingsOpenAttemptCountForTest);

                        // Existing right-side MCP badge & AI settings button stay intact
                        Assert.Equal(Visibility.Visible, win.McpStatusBadgeBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.AiAssistantToggleBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.VersionStatusBtn.Visibility);

                        // 7. Help menu entries: Shortcut Guide, Logs Folder, About AutoLabel
                        int shortcutDialogOpened = 0;
                        win.ShowShortcutGuideDialogOverride = (dlg, owner) =>
                        {
                            shortcutDialogOpened++;
                            Assert.Contains("快捷键说明", dlg.Title);
                            dlg.Close();
                        };
                        ClickButton(win.HelpMenuBtn);
                        ClickButton(win.ShortcutGuideMenuBtn);
                        Assert.False(win.IsHelpMenuOpenForTest);
                        Assert.Equal(1, shortcutDialogOpened);

                        string? openedLogsDir = null;
                        win.OpenLogsDirectoryOverride = path => openedLogsDir = path;
                        ClickButton(win.HelpMenuBtn);
                        ClickButton(win.OpenLogsFolderMenuBtn);
                        Assert.False(win.IsHelpMenuOpenForTest);
                        Assert.NotNull(openedLogsDir);
                        Assert.EndsWith(Path.Combine("AutoLabel", "logs"), openedLogsDir!, StringComparison.OrdinalIgnoreCase);
                        Assert.True(Directory.Exists(openedLogsDir));

                        // Logs folder failure path must sanitize error message without leaking raw exception details or sensitive path
                        win.OpenLogsDirectoryOverride = _ => throw new UnauthorizedAccessException(@"C:\SecretInternalPath\SensitiveStackTraceToken");
                        ClickButton(win.HelpMenuBtn);
                        ClickButton(win.OpenLogsFolderMenuBtn);
                        Assert.False(win.IsHelpMenuOpenForTest);
                        Assert.DoesNotContain("SecretInternalPath", win.StatusBarText.Text, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("SensitiveStackTraceToken", win.StatusBarText.Text, StringComparison.OrdinalIgnoreCase);
                        Assert.Contains("打开诊断日志目录失败", win.StatusBarText.Text);
                        win.OpenLogsDirectoryOverride = path => openedLogsDir = path;

                        int aboutDialogOpened = 0;
                        win.ShowAboutVersionDialogOverride = (dlg, owner) =>
                        {
                            aboutDialogOpened++;
                            Assert.Contains("AutoLabel", dlg.Title);
                            dlg.Close();
                        };
                        ClickButton(win.HelpMenuBtn);
                        ClickButton(win.AboutVersionMenuBtn);
                        Assert.False(win.IsHelpMenuOpenForTest);
                        Assert.Equal(1, aboutDialogOpened);

                        // 8. Arrow-key nudge is isolated while ToolsMenuPopup or HelpMenuPopup is open (TC-UI-55/59)
                        var targetEl = win.CurrentTemplateForTest!.Elements[0];
                        var origX = targetEl.XMm;
                        win.SelectElementsForTest(new[] { 0 });

                        ClickButton(win.ToolsMenuBtn);
                        Assert.True(win.IsToolsMenuOpenForTest);
                        Assert.False(win.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, win.DesignerCanvasSurface, win.DesignerCanvasSurface));
                        Assert.Equal(origX, targetEl.XMm);

                        ClickButton(win.HelpMenuBtn);
                        Assert.True(win.IsHelpMenuOpenForTest);
                        Assert.False(win.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, win.DesignerCanvasSurface, win.DesignerCanvasSurface));
                        Assert.Equal(origX, targetEl.XMm);

                        win.DispatchWindowShortcutForTest(Key.Escape);
                        Assert.False(win.IsHelpMenuOpenForTest);
                        Assert.True(win.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, win.DesignerCanvasSurface, win.DesignerCanvasSurface));
                        Assert.Equal(origX + 1.0, targetEl.XMm, 3);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_UI_60_ToolsAndHelpMenus_DailyModeHidden_AndReadOnlyGuardBlocksEntries()
        {
            var dir = CreateTempDir();
            try
            {
                var tplPath = SaveSampleTemplate(dir, "tools_help_daily_guard.albl");
                RunOnStaThread(() =>
                {
                    var win = CreateWindow(dir, out _);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        win.SetDesignMode(true);

                        // Open Help menu then switch to daily mode -> popup force-closes and Tools/Help hide
                        ClickButton(win.HelpMenuBtn);
                        Assert.True(win.IsHelpMenuOpenForTest);
                        win.SetDesignMode(false);
                        Assert.False(win.IsHelpMenuOpenForTest);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.Equal(Visibility.Collapsed, win.ToolsMenuHost.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.ToolsMenuBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.HelpMenuHost.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.HelpMenuBtn.Visibility);

                        // Right-side MCP badge and bottom-right version button stay visible in daily mode
                        Assert.Equal(Visibility.Visible, win.McpStatusBadgeBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.VersionStatusBtn.Visibility);

                        // Direct clicks in daily mode are blocked by guards
                        int shortcutCalls = 0;
                        int logCalls = 0;
                        int aboutViaMenuCalls = 0;
                        win.ShowShortcutGuideDialogOverride = (d, _) => { shortcutCalls++; d.Close(); };
                        win.OpenLogsDirectoryOverride = _ => logCalls++;
                        win.ShowAboutVersionDialogOverride = (d, _) => { aboutViaMenuCalls++; d.Close(); };

                        var mcpBefore = win.McpSettingsOpenAttemptCountForTest;
                        var aiBefore = win.AiSettingsOpenAttemptCountForTest;
                        ClickButton(win.ToolsMenuBtn);
                        ClickButton(win.HelpMenuBtn);
                        Assert.False(win.IsToolsMenuOpenForTest);
                        Assert.False(win.IsHelpMenuOpenForTest);

                        ClickButton(win.ToolsMcpSettingsMenuBtn);
                        ClickButton(win.ToolsAiSettingsMenuBtn);
                        ClickButton(win.ShortcutGuideMenuBtn);
                        ClickButton(win.OpenLogsFolderMenuBtn);
                        ClickButton(win.AboutVersionMenuBtn);

                        Assert.Equal(mcpBefore, win.McpSettingsOpenAttemptCountForTest);
                        Assert.Equal(aiBefore, win.AiSettingsOpenAttemptCountForTest);
                        Assert.Equal(0, shortcutCalls);
                        Assert.Equal(0, logCalls);
                        Assert.Equal(0, aboutViaMenuCalls);

                        // Bottom-right version status button still works in daily mode
                        ClickButton(win.VersionStatusBtn);
                        Assert.Equal(1, aboutViaMenuCalls);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }
    }
}
