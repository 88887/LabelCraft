using System;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LabelCraft.Desktop.Services;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class MainWindowDragCaptureOrderTests
    {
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
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        private static void RaiseLostMouseCapture(UIElement target)
        {
            var args = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.LostMouseCaptureEvent,
                Source = target
            };
            target.RaiseEvent(args);
        }

        [Fact]
        public void SetDesignModeFalse_CancelsDragBeforeReleaseMouseCapture_SoSynchronousLostMouseCaptureDoesNotCommit()
        {
            RunOnStaThread(() =>
            {
                var window = new MainWindow();
                window.LoadDemoSampleTemplateForTest();
                window.SetDesignMode(true);

                var template = window.CurrentLoaded!.Template;
                var element = template.Elements[0];
                var origX = element.XMm;
                var origY = element.YMm;
                var surface = new CanvasSize(800, 500); // 10 DIP/mm for 80x50mm default template

                window.ElementsTreeList.SelectedIndex = 0;

                var captured = true;
                var lostCaptureRaised = false;
                window.IsCanvasMouseCapturedOverride = () => captured;
                window.ReleaseCanvasMouseCaptureOverride = () =>
                {
                    if (!captured) return;
                    captured = false;
                    lostCaptureRaised = true;
                    RaiseLostMouseCapture(window.DesignerCanvasSurface);
                };

                var down = window.CanvasInteraction.PointerDown(
                    template,
                    isDesignMode: true,
                    new CanvasPoint(100, 60),
                    surface,
                    window.UndoRedo);
                Assert.True(down.DragStarted);
                Assert.Equal(0, down.SelectedIndex);

                var move = window.CanvasInteraction.PointerMove(
                    template,
                    isDesignMode: true,
                    new CanvasPoint(260, 160),
                    surface);
                Assert.True(move.Moved);
                Assert.True(window.CanvasInteraction.IsDragging);
                Assert.NotEqual(origX, element.XMm);
                Assert.NotEqual(origY, element.YMm);

                // Act: switch back to daily print mode while dragging with mouse captured
                window.SetDesignMode(false);

                // Assert: synchronous LostMouseCapture fired, yet drag was cancelled & reverted, not committed
                Assert.True(lostCaptureRaised);
                Assert.False(captured);
                Assert.False(window.CanvasInteraction.IsDragging);
                Assert.Equal(origX, element.XMm, 2);
                Assert.Equal(origY, element.YMm, 2);
                Assert.False(window.UndoRedo.CanUndo);
                Assert.False(window.UndoBtn.IsEnabled);
                Assert.Equal(origX.ToString("0.##", CultureInfo.InvariantCulture), window.PropXBox.Text);
                Assert.Equal(origY.ToString("0.##", CultureInfo.InvariantCulture), window.PropYBox.Text);
                Assert.Equal(Visibility.Collapsed, window.DesignerPanel.Visibility);
                Assert.Equal(Visibility.Visible, window.DailyPrintPanel.Visibility);
            });
        }

        [Fact]
        public void CompleteCanvasDrag_CommitsOnceWithoutReentrantDoubleCommit_WhenReleaseRaisesLostMouseCapture()
        {
            RunOnStaThread(() =>
            {
                var window = new MainWindow();
                window.LoadDemoSampleTemplateForTest();
                window.SetDesignMode(true);

                var template = window.CurrentLoaded!.Template;
                var element = template.Elements[0];
                var origX = element.XMm;
                var origY = element.YMm;
                var surface = new CanvasSize(800, 500);

                var captured = true;
                var lostCaptureRaised = false;
                window.IsCanvasMouseCapturedOverride = () => captured;
                window.ReleaseCanvasMouseCaptureOverride = () =>
                {
                    if (!captured) return;
                    captured = false;
                    lostCaptureRaised = true;
                    RaiseLostMouseCapture(window.DesignerCanvasSurface);
                };

                var down = window.CanvasInteraction.PointerDown(template, true, new CanvasPoint(100, 60), surface, window.UndoRedo);
                Assert.True(down.DragStarted);

                var move = window.CanvasInteraction.PointerMove(template, true, new CanvasPoint(220, 120), surface);
                Assert.True(move.Moved);
                var expectedX = element.XMm;
                var expectedY = element.YMm;

                window.CompleteCanvasDrag();

                Assert.True(lostCaptureRaised);
                Assert.False(captured);
                Assert.False(window.CanvasInteraction.IsDragging);
                Assert.Equal(expectedX, element.XMm, 2);
                Assert.Equal(expectedY, element.YMm, 2);
                Assert.Equal(0, window.ElementsTreeList.SelectedIndex);
                Assert.Equal(expectedX.ToString("0.##", CultureInfo.InvariantCulture), window.PropXBox.Text);
                Assert.Equal(expectedY.ToString("0.##", CultureInfo.InvariantCulture), window.PropYBox.Text);
                Assert.True(window.UndoRedo.CanUndo);
                Assert.True(window.UndoBtn.IsEnabled);

                var undone = window.UndoRedo.Undo(template);
                Assert.NotNull(undone);
                Assert.Equal(origX, undone!.Elements[0].XMm, 2);
                Assert.Equal(origY, undone.Elements[0].YMm, 2);
                Assert.False(window.UndoRedo.CanUndo);
            });
        }

        [Fact]
        public void ExternalLostMouseCapture_InDesignMode_CommitsActiveDragAndSyncsInspector()
        {
            RunOnStaThread(() =>
            {
                var window = new MainWindow();
                window.LoadDemoSampleTemplateForTest();
                window.SetDesignMode(true);

                var template = window.CurrentLoaded!.Template;
                var element = template.Elements[0];
                var surface = new CanvasSize(800, 500);

                var down = window.CanvasInteraction.PointerDown(template, true, new CanvasPoint(100, 60), surface, window.UndoRedo);
                Assert.True(down.DragStarted);

                var move = window.CanvasInteraction.PointerMove(template, true, new CanvasPoint(180, 110), surface);
                Assert.True(move.Moved);
                var expectedX = element.XMm;
                var expectedY = element.YMm;

                // External capture loss while still in design mode
                RaiseLostMouseCapture(window.DesignerCanvasSurface);

                Assert.False(window.CanvasInteraction.IsDragging);
                Assert.Equal(expectedX, element.XMm, 2);
                Assert.Equal(expectedY, element.YMm, 2);
                Assert.Equal(0, window.ElementsTreeList.SelectedIndex);
                Assert.Equal(expectedX.ToString("0.##", CultureInfo.InvariantCulture), window.PropXBox.Text);
                Assert.Equal(expectedY.ToString("0.##", CultureInfo.InvariantCulture), window.PropYBox.Text);
                Assert.True(window.UndoRedo.CanUndo);
                Assert.True(window.UndoBtn.IsEnabled);
            });
        }
    }
}
