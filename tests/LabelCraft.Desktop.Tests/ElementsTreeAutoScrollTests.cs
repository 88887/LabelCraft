using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class ElementsTreeAutoScrollTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? ex = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeT24Rc7Backend";
            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 60
            };
            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };
            public System.Threading.Tasks.Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => System.Threading.Tasks.Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
        }
        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_ElementsTreeScroll_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void RunOnSta(Action action)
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
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                throw new Exception("STA UI test failed: " + captured.Message, captured);
            }
        }

        private static T RequireControl<T>(MainWindow window, string name) where T : class
        {
            var ctrl = window.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed)
                {
                    return typed;
                }

                var nested = FindVisualChild<T>(child);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static void DrainDispatcher(DispatcherPriority priority = DispatcherPriority.Background)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                priority,
                new DispatcherOperationCallback(_ =>
                {
                    frame.Continue = false;
                    return null;
                }),
                null);
            Dispatcher.PushFrame(frame);
        }

        private static void LayoutRoot(FrameworkElement root, double width = 1280, double height = 720)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            DrainDispatcher(DispatcherPriority.Loaded);
            root.UpdateLayout();
            DrainDispatcher(DispatcherPriority.Background);
            root.UpdateLayout();
        }

        private static LabelTemplate CreateGridElementsTemplate(int count)
        {
            var elements = new List<LabelElement>();
            const int cols = 6;
            for (var i = 0; i < count; i++)
            {
                var col = i % cols;
                var row = i / cols;
                elements.Add(new TextElement
                {
                    Id = $"el_{i:00}",
                    XMm = 2 + col * 12.5,
                    YMm = 2 + row * 9.0,
                    WidthMm = 10.5,
                    HeightMm = 6.5,
                    FontSizePt = 8,
                    ZIndex = i,
                    Segments = new List<DataSegment> { DataSegment.Fixed($"ITEM-{i:00}") }
                });
            }

            return new LabelTemplate
            {
                Name = "T24_RC7_LongTree",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 60, Columns = 1 },
                CalibrationOffset = new PrintOffset(),
                Fields = new List<TemplateField>(),
                Elements = elements
            };
        }

        private static MainWindow OpenTestWindow(string dir, LabelTemplate tpl, out FrameworkElement root, out ListBox treeList, out ScrollViewer treeScrollViewer)
        {
            var repo = new AlblTemplateRepository();
            var tplPath = Path.Combine(dir, tpl.Name + ".albl");
            var loaded = new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            };
            repo.SaveTemplateAsync(tplPath, loaded).GetAwaiter().GetResult();

            var window = new MainWindow(
                repository: repo,
                configService: new LocalAppConfigService(Path.Combine(dir, "cfg_rc7.json")),
                backend: new FakePrintBackend(),
                installedPrintersProvider: () => new[] { "Zebra" },
                clock: new FixedClock(new DateTime(2026, 12, 15, 10, 0, 0)),
                logger: new FakeDiagnosticLogger(),
                suppressModalDialogs: true);

            Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
            Assert.True(window.IsDesignModeForTest);

            root = (FrameworkElement)window.Content;
            if (!root.Resources.MergedDictionaries.Contains(window.Resources))
            {
                root.Resources.MergedDictionaries.Add(window.Resources);
            }

            treeList = RequireControl<ListBox>(window, "ElementsTreeList");
            LayoutRoot(root);

            treeScrollViewer = FindVisualChild<ScrollViewer>(treeList)
                ?? throw new InvalidOperationException("ElementsTreeList internal ScrollViewer was not found.");
            Assert.True(
                treeScrollViewer.ScrollableHeight > 0 && treeScrollViewer.ViewportHeight > 0 && treeScrollViewer.ViewportHeight < treeList.Items.Count,
                $"Expected scrollable ElementsTreeList, got ViewportHeight={treeScrollViewer.ViewportHeight}, ExtentHeight={treeScrollViewer.ExtentHeight}, ScrollableHeight={treeScrollViewer.ScrollableHeight}, Items={treeList.Items.Count}.");

            return window;
        }

        private static CanvasPoint ElementCenterOnCanvas(MainWindow window, int index, out CanvasSize surfaceSize)
        {
            var canvasImg = RequireControl<Image>(window, "DesignerCanvasImage");
            surfaceSize = new CanvasSize(canvasImg.ActualWidth, canvasImg.ActualHeight);
            Assert.True(surfaceSize.Width > 50 && surfaceSize.Height > 50, $"Unexpected canvas surface size: {surfaceSize.Width}x{surfaceSize.Height}");

            var tpl = window.CurrentTemplateForTest!;
            var el = tpl.Elements[index];
            var x = (el.XMm + el.WidthMm * 0.5) / tpl.Page.LabelWidthMm * surfaceSize.Width;
            var y = (el.YMm + el.HeightMm * 0.5) / tpl.Page.LabelHeightMm * surfaceSize.Height;
            return new CanvasPoint(x, y);
        }

        private static bool IsTreeIndexVisible(ListBox treeList, ScrollViewer sv, int index)
        {
            if (index < 0 || index >= treeList.Items.Count)
            {
                return false;
            }

            var container = treeList.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            if (container != null && container.ActualHeight > 0)
            {
                var presenter = FindVisualChild<ScrollContentPresenter>(sv) as FrameworkElement ?? sv;
                if (presenter.ActualHeight > 0)
                {
                    var topLeft = container.TranslatePoint(new Point(0, 0), presenter);
                    var bottom = topLeft.Y + container.ActualHeight;
                    return topLeft.Y >= -0.5 && bottom <= presenter.ActualHeight + 0.5;
                }
            }

            if (ScrollViewer.GetCanContentScroll(treeList))
            {
                var visibleCount = Math.Max(0.0, Math.Floor(sv.ViewportHeight));
                return visibleCount >= 1.0 &&
                    index >= sv.VerticalOffset &&
                    index <= sv.VerticalOffset + visibleCount - 1.0;
            }

            return false;
        }

        private static List<int> GetSelectedIndices(ListBox treeList)
        {
            return treeList.SelectedItems.Cast<object>()
                .Select(item => treeList.Items.IndexOf(item))
                .Where(i => i >= 0)
                .OrderBy(i => i)
                .ToList();
        }

        [Fact]
        public void TC_UI_16b_CanvasSingleDoubleRightAndCtrlMultiSelect_ScrollsElementsTreeToTarget()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var tpl = CreateGridElementsTemplate(36);
                    var window = OpenTestWindow(dir, tpl, out var root, out var treeList, out var sv);
                    var propXBox = RequireControl<TextBox>(window, "PropXBox");

                    // 1. Canvas single click on off-viewport bottom item (index 35)
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 35), "Precondition: index 35 should start outside viewport.");

                    var p35 = ElementCenterOnCanvas(window, 35, out var surface);
                    Assert.True(window.HandleCanvasMouseDownForTest(p35, surface, isCtrlPressed: false));
                    LayoutRoot(root);

                    Assert.Equal(new[] { 35 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 35),
                        $"Single-click on element 35 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");
                    Assert.Equal(tpl.Elements[35].XMm.ToString("0.##"), propXBox.Text);

                    // 2. Canvas right-click on unselected off-viewport item (index 30)
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 30), "Precondition: index 30 should start outside viewport.");

                    var p30 = ElementCenterOnCanvas(window, 30, out surface);
                    Assert.Equal(30, window.HandleCanvasRightClickForTest(p30, surface));
                    LayoutRoot(root);

                    Assert.Equal(new[] { 30 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 30),
                        $"Right-click on unselected element 30 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 2b. Canvas right-click on ALREADY selected item when user scrolled tree away
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 30), "Precondition: index 30 should be outside viewport after manual scroll.");

                    Assert.Equal(30, window.HandleCanvasRightClickForTest(p30, surface));
                    LayoutRoot(root);

                    Assert.Equal(new[] { 30 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 30),
                        $"Right-click on already-selected element 30 should scroll tree back to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 3. Double-click on off-viewport item (index 28) -> hits, selects, opens properties dialog, and scrolls tree
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 28));

                    var p28 = ElementCenterOnCanvas(window, 28, out surface);
                    Assert.Equal(28, window.HandleCanvasDoubleClickForTest(p28, surface));
                    var propsDlg = window.CreateElementPropertiesDialogForTest();
                    Assert.NotNull(propsDlg);
                    LayoutRoot(root);

                    Assert.Equal(new[] { 28 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 28),
                        $"Double-click on element 28 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 4. Ctrl multi-select: prioritize last-toggled still-selected item, then fallback to first remaining on deselect
                    var p2 = ElementCenterOnCanvas(window, 2, out surface);
                    Assert.True(window.HandleCanvasMouseDownForTest(p2, surface, isCtrlPressed: false));
                    LayoutRoot(root);
                    Assert.Equal(new[] { 2 }, GetSelectedIndices(treeList));
                    Assert.True(IsTreeIndexVisible(treeList, sv, 2));

                    var p34 = ElementCenterOnCanvas(window, 34, out surface);
                    Assert.True(window.HandleCanvasMouseDownForTest(p34, surface, isCtrlPressed: true));
                    LayoutRoot(root);
                    Assert.Equal(new[] { 2, 34 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 34),
                        $"Ctrl-selecting element 34 should scroll tree to last-toggled item 34. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // Ctrl-deselect 34 -> fallback to first remaining selected item (index 2)
                    Assert.True(window.HandleCanvasMouseDownForTest(p34, surface, isCtrlPressed: true));
                    LayoutRoot(root);
                    Assert.Equal(new[] { 2 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 2),
                        $"Ctrl-deselecting element 34 should scroll tree back to first remaining selected item 2. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // Ctrl-deselect last remaining item -> empty selection, no exception
                    Assert.True(window.HandleCanvasMouseDownForTest(p2, surface, isCtrlPressed: true));
                    LayoutRoot(root);
                    Assert.Empty(GetSelectedIndices(treeList));
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_16c_CreatePasteUndoRedoRefreshSelectAll_AndEmptyList_ScrollsSafely()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var tpl = CreateGridElementsTemplate(30);
                    var window = OpenTestWindow(dir, tpl, out var root, out var treeList, out var sv);

                    // 1. Create new element while scrolled to top -> new bottom element (index 30) becomes visible
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    var addTextBtn = RequireControl<Button>(window, "AddTextElementBtn");
                    addTextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(25, 25), new CanvasSize(400, 250), isCtrlPressed: false));
                    LayoutRoot(root);

                    Assert.Equal(31, treeList.Items.Count);
                    Assert.Equal(30, treeList.SelectedIndex);
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 30),
                        $"Adding new element at index 30 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 2. Copy & Paste while scrolled to top -> pasted element (index 31) becomes visible
                    Assert.True(window.CopySelectedElementsForTest());
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.True(window.PasteClipboardElementsForTest());
                    LayoutRoot(root);

                    Assert.Equal(32, treeList.Items.Count);
                    Assert.Equal(new[] { 31 }, GetSelectedIndices(treeList));
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 31),
                        $"Pasting element at index 31 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 3. Undo & Redo while scrolled to top
                    // Select index 29, then mutate via paste, then undo/redo keeping selection trackable
                    window.SelectElementForTest(29);
                    LayoutRoot(root);
                    Assert.True(window.NudgeSelectedElementsForTest(1.0, 0.0));
                    LayoutRoot(root);

                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 29));

                    window.UndoForTest();
                    LayoutRoot(root);
                    Assert.Equal(29, treeList.SelectedIndex);
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 29),
                        $"Undo with selected index 29 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 29));

                    window.RedoForTest();
                    LayoutRoot(root);
                    Assert.Equal(29, treeList.SelectedIndex);
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 29),
                        $"Redo with selected index 29 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 4. Explicit refresh while scrolled away
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 29));

                    window.RefreshDesignerFromTemplateForTest();
                    LayoutRoot(root);
                    Assert.Equal(29, treeList.SelectedIndex);
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 29),
                        $"RefreshElementsTree with selected index 29 should scroll tree to make it visible. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 5. SelectAll from bottom -> first selected item (index 0) visible
                    sv.ScrollToBottom();
                    LayoutRoot(root);
                    Assert.False(IsTreeIndexVisible(treeList, sv, 0));

                    Assert.True(window.SelectAllElementsForTest());
                    LayoutRoot(root);
                    Assert.Equal(treeList.Items.Count, GetSelectedIndices(treeList).Count);
                    Assert.True(
                        IsTreeIndexVisible(treeList, sv, 0),
                        $"SelectAll should scroll tree to show first selected item 0. VerticalOffset={sv.VerticalOffset}, ViewportHeight={sv.ViewportHeight}");

                    // 6. Delete all -> empty list & no selection, refresh/select safely without exceptions
                    Assert.True(window.DeleteSelectedElementsForTest());
                    LayoutRoot(root);
                    Assert.Empty(treeList.Items);
                    Assert.Equal(-1, treeList.SelectedIndex);

                    window.RefreshDesignerFromTemplateForTest();
                    window.SelectElementsForTest(Array.Empty<int>());
                    window.SelectElementForTest(-1);
                    LayoutRoot(root);
                    Assert.Empty(treeList.Items);
                    Assert.Equal(-1, treeList.SelectedIndex);
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_16d_TreeManualInteraction_PreservesMultiSelectAndAvoidsUnnecessaryJump()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var tpl = CreateGridElementsTemplate(30);
                    var window = OpenTestWindow(dir, tpl, out var root, out var treeList, out var sv);
                    var propXBox = RequireControl<TextBox>(window, "PropXBox");

                    // 1. Selecting an already-visible item must NOT cause unnecessary scroll jump
                    sv.ScrollToVerticalOffset(8);
                    LayoutRoot(root);
                    var offsetBefore = sv.VerticalOffset;
                    var visibleIndex = (int)Math.Floor(offsetBefore) + 1;
                    Assert.True(IsTreeIndexVisible(treeList, sv, visibleIndex), "Precondition: chosen item must already be fully visible.");

                    var pVisible = ElementCenterOnCanvas(window, visibleIndex, out var surface);
                    Assert.True(window.HandleCanvasMouseDownForTest(pVisible, surface, isCtrlPressed: false));
                    LayoutRoot(root);

                    Assert.Equal(new[] { visibleIndex }, GetSelectedIndices(treeList));
                    Assert.True(
                        Math.Abs(sv.VerticalOffset - offsetBefore) < 0.01,
                        $"Selecting already-visible item {visibleIndex} caused unnecessary scroll jump: before={offsetBefore}, after={sv.VerticalOffset}");

                    // 2. Manual tree click & multi-select preserve selection, canvas overlay, inspector, and manual scroll position
                    sv.ScrollToVerticalOffset(10);
                    LayoutRoot(root);
                    var manualOffset = sv.VerticalOffset;

                    treeList.SelectedItems.Clear();
                    treeList.SelectedItems.Add(treeList.Items[11]);
                    treeList.SelectedItems.Add(treeList.Items[13]);
                    LayoutRoot(root);

                    Assert.Equal(new[] { 11, 13 }, GetSelectedIndices(treeList));
                    Assert.Equal(Visibility.Visible, RequireControl<Border>(window, "DesignerSelectionBox").Visibility);
                    Assert.Equal(1, window.MultiSelectionOverlayCountForTest);
                    Assert.Equal(tpl.Elements[11].XMm.ToString("0.##"), propXBox.Text);
                    Assert.True(
                        Math.Abs(sv.VerticalOffset - manualOffset) < 0.01,
                        $"Manual tree multi-select should not jump scroll position: before={manualOffset}, after={sv.VerticalOffset}");

                    // Deselect one item in tree -> remains single selection synced to inspector
                    treeList.SelectedItems.Remove(treeList.Items[11]);
                    LayoutRoot(root);
                    Assert.Equal(new[] { 13 }, GetSelectedIndices(treeList));
                    Assert.Equal(tpl.Elements[13].XMm.ToString("0.##"), propXBox.Text);

                    // 3. Boundary item at bottom edge must NOT be falsely treated as visible, and selecting it must scroll it into full visibility
                    sv.ScrollToVerticalOffset(0);
                    LayoutRoot(root);
                    var boundaryIndex = (int)Math.Floor(sv.VerticalOffset + sv.ViewportHeight);
                    Assert.True(boundaryIndex > 0 && boundaryIndex < treeList.Items.Count, $"Expected valid boundary index, got {boundaryIndex}.");
                    Assert.False(IsTreeIndexVisible(treeList, sv, boundaryIndex), $"Boundary item {boundaryIndex} at bottom edge should NOT be treated as fully visible.");

                    var pBoundary = ElementCenterOnCanvas(window, boundaryIndex, out surface);
                    Assert.True(window.HandleCanvasMouseDownForTest(pBoundary, surface, isCtrlPressed: false));
                    LayoutRoot(root);
                    Assert.True(IsTreeIndexVisible(treeList, sv, boundaryIndex), $"Selecting boundary item {boundaryIndex} should scroll it into full visibility.");

                    // 4a. Manual scroll BEFORE a queued deferred Loaded scroll executes must cancel the pending auto-scroll (no yank-back)
                    sv.ScrollToTop();
                    LayoutRoot(root);
                    var addTextBtn = RequireControl<Button>(window, "AddTextElementBtn");
                    addTextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(25, 25), new CanvasSize(400, 250), isCtrlPressed: false));
                    // Before flushing DispatcherPriority.Loaded, simulate user manually scrolling to offset 2
                    sv.ScrollToVerticalOffset(2);
                    root.UpdateLayout();
                    var userManualOffset = sv.VerticalOffset;
                    Assert.True(Math.Abs(userManualOffset - 2.0) < 0.01, $"Expected manual offset ~2 before Loaded flush, got {userManualOffset}.");

                    // Now flush DispatcherPriority.Loaded; pending deferred scroll from AddText must NOT yank viewport away from user's manual scroll
                    LayoutRoot(root);
                    Assert.True(
                        Math.Abs(sv.VerticalOffset - userManualOffset) < 0.01,
                        $"Pending deferred scroll yanked viewport away from user manual scroll: expected={userManualOffset}, actual={sv.VerticalOffset}");

                    // 4b. PreviewMouseWheel BEFORE a queued deferred Loaded scroll executes must also cancel the pending auto-scroll
                    sv.ScrollToVerticalOffset(3);
                    LayoutRoot(root);
                    var wheelBaseOffset = sv.VerticalOffset;
                    addTextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    var wheelArgs = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
                    {
                        RoutedEvent = UIElement.PreviewMouseWheelEvent,
                        Source = treeList
                    };
                    treeList.RaiseEvent(wheelArgs);
                    LayoutRoot(root);
                    Assert.True(
                        sv.VerticalOffset < treeList.Items.Count - sv.ViewportHeight - 1.0,
                        $"PreviewMouseWheel should cancel pending deferred scroll to newly added bottom item, got VerticalOffset={sv.VerticalOffset} (base={wheelBaseOffset}).");

                    // 4c. Interleaved layout change + upward manual scroll to non-boundary offset cancels pending deferred scroll
                    sv.ScrollToVerticalOffset(5);
                    LayoutRoot(root);
                    addTextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    sv.ScrollToVerticalOffset(3);
                    root.UpdateLayout();
                    var upwardManualOffset = sv.VerticalOffset;
                    Assert.True(Math.Abs(upwardManualOffset - 3.0) < 0.01, $"Expected upward manual offset ~3, got {upwardManualOffset}.");
                    LayoutRoot(root);
                    Assert.True(
                        Math.Abs(sv.VerticalOffset - upwardManualOffset) < 0.01,
                        $"Pending deferred scroll yanked viewport after upward manual scroll: expected={upwardManualOffset}, actual={sv.VerticalOffset}");

                    // 5. Manual scroll away after selection stays where user scrolled
                    sv.ScrollToBottom();
                    LayoutRoot(root);
                    var bottomOffset = sv.VerticalOffset;
                    Assert.True(bottomOffset > manualOffset, "User should be able to manually scroll tree to bottom.");
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
