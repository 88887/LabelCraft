using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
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
    public sealed class ElementArrangementTests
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
            public string BackendName => "FakeT24Rc3Backend";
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
            public System.Threading.Tasks.Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => System.Threading.Tasks.Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
        }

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

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T24RC3_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static T RequireControl<T>(FrameworkElement root, string name) where T : FrameworkElement
        {
            var ctrl = root.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static LoadedTemplate BuildMultiElementTemplate()
        {
            var tpl = new LabelTemplate
            {
                Name = "T24_RC3_Arrange",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                CalibrationOffset = new PrintOffset(),
                Fields = new List<TemplateField>(),
                Elements = new List<LabelElement>
                {
                    // Different sizes & positions for alignment & distribution
                    new TextElement { Id = "e0", XMm = 4, YMm = 6, WidthMm = 10, HeightMm = 6, Segments = new() { DataSegment.Fixed("A") } },
                    new TextElement { Id = "e1", XMm = 20, YMm = 18, WidthMm = 16, HeightMm = 8, Segments = new() { DataSegment.Fixed("B") } },
                    new TextElement { Id = "e2", XMm = 50, YMm = 32, WidthMm = 14, HeightMm = 10, Segments = new() { DataSegment.Fixed("C") } }
                }
            };

            return new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            };
        }

        [Fact]
        public void TC_UI_12_SixWayAlignment_AlignsEdgesAndCenters_PreservesSizes()
        {
            // Left: minX = 4
            var tLeft = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tLeft, new[] { 0, 1, 2 }, ElementArrangementAction.AlignLeft));
            Assert.Equal(4, tLeft.Elements[0].XMm, 4);
            Assert.Equal(4, tLeft.Elements[1].XMm, 4);
            Assert.Equal(4, tLeft.Elements[2].XMm, 4);
            Assert.Equal(16, tLeft.Elements[1].WidthMm, 4);

            // Right: maxRight = 50 + 14 = 64 -> e0.X=54, e1.X=48, e2.X=50
            var tRight = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tRight, new[] { 0, 1, 2 }, ElementArrangementAction.AlignRight));
            Assert.Equal(54, tRight.Elements[0].XMm, 4);
            Assert.Equal(48, tRight.Elements[1].XMm, 4);
            Assert.Equal(50, tRight.Elements[2].XMm, 4);
            Assert.Equal(10, tRight.Elements[0].WidthMm, 4);

            // CenterH: bounds [4, 64] -> center = 34 -> e0.X=29, e1.X=26, e2.X=27
            var tCh = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tCh, new[] { 0, 1, 2 }, ElementArrangementAction.AlignCenterHorizontal));
            Assert.Equal(29, tCh.Elements[0].XMm, 4);
            Assert.Equal(26, tCh.Elements[1].XMm, 4);
            Assert.Equal(27, tCh.Elements[2].XMm, 4);

            // Top: minY = 6
            var tTop = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tTop, new[] { 0, 1, 2 }, ElementArrangementAction.AlignTop));
            Assert.Equal(6, tTop.Elements[0].YMm, 4);
            Assert.Equal(6, tTop.Elements[1].YMm, 4);
            Assert.Equal(6, tTop.Elements[2].YMm, 4);

            // Bottom: maxBottom = 32 + 10 = 42 -> e0.Y=36, e1.Y=34, e2.Y=32
            var tBot = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tBot, new[] { 0, 1, 2 }, ElementArrangementAction.AlignBottom));
            Assert.Equal(36, tBot.Elements[0].YMm, 4);
            Assert.Equal(34, tBot.Elements[1].YMm, 4);
            Assert.Equal(32, tBot.Elements[2].YMm, 4);

            // CenterV: bounds [6, 42] -> center = 24 -> e0.Y=21, e1.Y=20, e2.Y=19
            var tCv = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tCv, new[] { 0, 1, 2 }, ElementArrangementAction.AlignCenterVertical));
            Assert.Equal(21, tCv.Elements[0].YMm, 4);
            Assert.Equal(20, tCv.Elements[1].YMm, 4);
            Assert.Equal(19, tCv.Elements[2].YMm, 4);
            Assert.Equal(8, tCv.Elements[1].HeightMm, 4);
        }

        [Fact]
        public void TC_UI_12_TwoWayDistribution_EqualAdjacentGaps_KeepsEndpointsAndSizes()
        {
            // Horizontal: e0=[4..14], e1=[20..36] (W=16), e2=[50..64]
            // Available gap space between e0.Right(14) and e2.Left(50) = 36; middle width = 16 -> total gap = 20 -> each gap = 10
            // Expected: e0.X=4 (endpoint kept), e1.X=14+10=24 (right=40), e2.X=50 (endpoint kept, gap=50-40=10)
            var tH = BuildMultiElementTemplate().Template;
            Assert.True(ElementArrangementService.Apply(tH, new[] { 0, 1, 2 }, ElementArrangementAction.DistributeHorizontal));
            Assert.Equal(4, tH.Elements[0].XMm, 4);
            Assert.Equal(24, tH.Elements[1].XMm, 4);
            Assert.Equal(50, tH.Elements[2].XMm, 4);
            var gapH1 = tH.Elements[1].XMm - (tH.Elements[0].XMm + tH.Elements[0].WidthMm);
            var gapH2 = tH.Elements[2].XMm - (tH.Elements[1].XMm + tH.Elements[1].WidthMm);
            Assert.Equal(gapH1, gapH2, 4);
            Assert.Equal(16, tH.Elements[1].WidthMm, 4);

            // Vertical: e0=[6..12], e1=[18..26] (H=8), e2=[32..42]
            // Available gap space between e0.Bottom(12) and e2.Top(32) = 20; middle height = 8 -> total gap = 12 -> each gap = 6
            // Expected: e0.Y=6 (endpoint kept), e1.Y=12+6=18 (bottom=26), e2.Y=32 (endpoint kept, gap=32-26=6)
            // Shift e1.YMm first so it actually moves
            var tV = BuildMultiElementTemplate().Template;
            tV.Elements[1].YMm = 14;
            Assert.True(ElementArrangementService.Apply(tV, new[] { 0, 1, 2 }, ElementArrangementAction.DistributeVertical));
            Assert.Equal(6, tV.Elements[0].YMm, 4);
            Assert.Equal(18, tV.Elements[1].YMm, 4);
            Assert.Equal(32, tV.Elements[2].YMm, 4);
            var gapV1 = tV.Elements[1].YMm - (tV.Elements[0].YMm + tV.Elements[0].HeightMm);
            var gapV2 = tV.Elements[2].YMm - (tV.Elements[1].YMm + tV.Elements[1].HeightMm);
            Assert.Equal(gapV1, gapV2, 4);
            Assert.Equal(8, tV.Elements[1].HeightMm, 4);

            // Insufficient count: <2 for align, <3 for distribute -> returns false without modifying
            Assert.False(ElementArrangementService.Apply(tH, new[] { 0 }, ElementArrangementAction.AlignLeft));
            Assert.False(ElementArrangementService.Apply(tH, new[] { 0, 1 }, ElementArrangementAction.DistributeHorizontal));
            Assert.False(ElementArrangementService.Apply(tH, new[] { 0, 1 }, ElementArrangementAction.DistributeVertical));
        }

        [Fact]
        public void TC_UI_12_MainWindow_ButtonEnableStates_SingleUndoRedo_SaveReopen_AndDailyReadOnly()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "arrange.albl");
                    repo.SaveTemplateAsync(tplPath, BuildMultiElementTemplate()).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                    // Daily print mode: arrangement rejected & elements untouched
                    window.SetDesignMode(false);
                    Assert.False(window.ArrangeSelectedElementsForTest(ElementArrangementAction.AlignRight));
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements[0].XMm, 4);

                    // Enter design mode
                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    var alignRightBtn = RequireControl<Button>(window, "AlignRightBtn");
                    var distHBtn = RequireControl<Button>(window, "DistributeHBtn");

                    // 1 selected -> both align & distribute disabled
                    window.SelectElementsForTest(new[] { 0 });
                    Assert.False(alignRightBtn.IsEnabled);
                    Assert.False(distHBtn.IsEnabled);

                    // 2 selected -> align enabled, distribute disabled
                    window.SelectElementsForTest(new[] { 0, 1 });
                    Assert.True(alignRightBtn.IsEnabled);
                    Assert.False(distHBtn.IsEnabled);
                    Assert.False(window.ArrangeSelectedElementsForTest(ElementArrangementAction.DistributeHorizontal));

                    // 3 selected -> both enabled; distribute horizontal -> single undo restores all, redo reapplies
                    window.SelectElementsForTest(new[] { 0, 1, 2 });
                    Assert.True(alignRightBtn.IsEnabled);
                    Assert.True(distHBtn.IsEnabled);

                    Assert.True(window.ArrangeSelectedElementsForTest(ElementArrangementAction.DistributeHorizontal));
                    Assert.Equal(24, window.CurrentTemplateForTest!.Elements[1].XMm, 4);

                    // Single Undo restores original XMm=20
                    window.UndoForTest();
                    Assert.Equal(20, window.CurrentTemplateForTest!.Elements[1].XMm, 4);

                    // Single Redo reapplies XMm=24
                    window.RedoForTest();
                    Assert.Equal(24, window.CurrentTemplateForTest!.Elements[1].XMm, 4);

                    // Save & reopen preserves distributed positions
                    Assert.True(window.SaveCurrentTemplateForTestAsync().GetAwaiter().GetResult());
                    var reopened = repo.LoadAsync(tplPath).GetAwaiter().GetResult();
                    Assert.Equal(4, reopened.Template.Elements[0].XMm, 4);
                    Assert.Equal(24, reopened.Template.Elements[1].XMm, 4);
                    Assert.Equal(50, reopened.Template.Elements[2].XMm, 4);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
