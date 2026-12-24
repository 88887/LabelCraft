using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    /// <summary>
    /// T2.9 Stage 2 WPF STA automation tests covering TC-SHP-05 (UI-02 shape dropdown & RC8 placement)
    /// and TC-SHP-06 (UI-08 shape properties dialog, quick inspector, quick format bar, naming & guards).
    /// </summary>
    public sealed class ShapeLibraryDesktopTests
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
            public string BackendName => "FakeT29Backend";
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

        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_ShapeDesktop_" + Guid.NewGuid().ToString("N"));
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

        private static T RequireControl<T>(FrameworkElement root, string name) where T : class
        {
            var ctrl = root.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static MainWindow CreateWindow(string tempDir)
        {
            var repo = new AlblTemplateRepository();
            var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
            return new MainWindow(
                repository: repo,
                configService: cfg,
                backend: new FakePrintBackend(),
                installedPrintersProvider: () => new[] { "FakePrinter-203" },
                lockProvider: new CrossProcessTemplateLockProvider(),
                clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)),
                logger: new FakeDiagnosticLogger(),
                suppressModalDialogs: true,
                fontChecker: new SkiaFontChecker());
        }

        private static void ClickButton(Button btn)
            => btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        private static void ClickToggle(ToggleButton btn, bool isChecked)
        {
            btn.IsChecked = isChecked;
            btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        [Fact]
        public void TC_SHP_05_ShapeDropdown_FiveCategoriesTwentyPresets_MemoryPlacement_SaveV4_AndDailyModeGuard()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    win.SetDesignMode(true);
                    var tpl = win.CurrentLoaded!.Template;
                    tpl.Elements.Clear();
                    win.UndoRedo.Clear();

                    // 1. Verify 5 categories & 20 presets in ShapePickerPopup
                    var categoriesHost = RequireControl<StackPanel>(win, "ShapePickerCategoriesHost");
                    var categoryHeaders = categoriesHost.Children.OfType<TextBlock>().Select(t => t.Text).ToList();
                    Assert.Equal(new[] { "方框", "基本形状", "箭头", "圆弧与正多边形", "星形" }, categoryHeaders);
                    Assert.Equal(20, win.ShapePresetButtonsForTest.Count);
                    var presetIds = win.ShapePresetButtonsForTest.Select(b => b.Uid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in ShapeLibraryCatalog.Presets)
                    {
                        Assert.Contains(p.Id, presetIds);
                    }

                    // 2. Default remembered preset is rectangle; single merged AddRectElementBtn ("形状 ▾") handles both dropdown & RC8 placement
                    var mainBtn = RequireControl<Button>(win, "AddRectElementBtn");
                    Assert.Null(win.FindName("AddShapeDropdownBtn"));
                    var popup = RequireControl<Popup>(win, "ShapePickerPopup");
                    Assert.Equal("rectangle", win.SelectedShapePresetForTest.Id);

                    ClickButton(mainBtn);
                    Assert.Equal(CanvasPlacementTool.Rect, win.PendingPlacementToolForTest);

                    var surface = new CanvasSize(400, 250); // 80x50 mm -> 5 px/mm
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(50, 25), surface, isCtrlPressed: false)); // (10, 5) mm
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    var firstRect = Assert.IsType<RectElement>(tpl.Elements[^1]);
                    Assert.Equal(ShapeKind.Rectangle, firstRect.ShapeKind);
                    Assert.Equal(10.0, firstRect.XMm, 2);
                    Assert.Equal(5.0, firstRect.YMm, 2);
                    Assert.Equal(24.0, firstRect.WidthMm, 2);
                    Assert.Equal(14.0, firstRect.HeightMm, 2);

                    // 3. Click merged AddRectElementBtn & select Star preset from popup -> closes popup, remembers preset, updates tooltip, keeps placement armed
                    Assert.True(mainBtn.IsEnabled);
                    Assert.Same(mainBtn, popup.PlacementTarget);
                    ClickButton(mainBtn);
                    var starBtn = win.ShapePresetButtonsForTest.Single(b => b.Uid == "star");
                    ClickButton(starBtn);
                    Assert.False(popup.IsOpen);
                    Assert.Equal("star", win.SelectedShapePresetForTest.Id);
                    Assert.Contains("星形", mainBtn.ToolTip?.ToString() ?? string.Empty);
                    Assert.Equal(CanvasPlacementTool.Rect, win.PendingPlacementToolForTest);

                    // Place on top of existing firstRect (12, 8 mm) -> must place new Star, not select firstRect
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(60, 40), surface, isCtrlPressed: false));
                    var starEl = Assert.IsType<RectElement>(tpl.Elements[^1]);
                    Assert.Equal(ShapeKind.Star, starEl.ShapeKind);
                    Assert.Equal(18.0, starEl.WidthMm, 2);
                    Assert.Equal(18.0, starEl.HeightMm, 2);

                    // 4. Re-clicking main AddRectElementBtn remembers Star; Esc cancels placement cleanly
                    ClickButton(mainBtn);
                    Assert.Equal(CanvasPlacementTool.Rect, win.PendingPlacementToolForTest);
                    win.CancelPendingPlacementForTest();
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    // 5. Place additional presets (block-arrow, prohibition, circle, arc) & verify single-step undo/redo
                    Assert.True(win.SelectShapePresetForTest("block-arrow"));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(150, 50), surface, isCtrlPressed: false));
                    Assert.Equal(ShapeKind.BlockArrow, Assert.IsType<RectElement>(tpl.Elements[^1]).ShapeKind);

                    Assert.True(win.SelectShapePresetForTest("arc"));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(200, 100), surface, isCtrlPressed: false));
                    Assert.Equal(ShapeKind.Arc, Assert.IsType<RectElement>(tpl.Elements[^1]).ShapeKind);
                    Assert.Equal(4, tpl.Elements.Count);

                    // Single-step Undo removes Arc, Redo restores Arc
                    Assert.True(win.UndoRedo.CanUndo);
                    var undoBtn = RequireControl<Button>(win, "UndoBtn");
                    var redoBtn = RequireControl<Button>(win, "RedoBtn");
                    ClickButton(undoBtn);
                    Assert.Equal(3, win.CurrentLoaded.Template.Elements.Count);
                    ClickButton(redoBtn);
                    Assert.Equal(4, win.CurrentLoaded.Template.Elements.Count);
                    Assert.Equal(ShapeKind.Arc, Assert.IsType<RectElement>(win.CurrentLoaded.Template.Elements[^1]).ShapeKind);

                    // 6. Save & reopen as .albl v4
                    var savePath = Path.Combine(tempDir, "shapes_v4.albl");
                    var repo = new AlblTemplateRepository();
                    repo.SaveTemplateAsync(savePath, win.CurrentLoaded).GetAwaiter().GetResult();
                    var reopened = repo.LoadAsync(savePath).GetAwaiter().GetResult();
                    Assert.Equal(TemplateManifest.ShapeSchemaVersion, reopened.Manifest.SchemaVersion);
                    Assert.Equal(4, reopened.Template.Elements.Count);
                    Assert.Equal(ShapeKind.Star, Assert.IsType<RectElement>(reopened.Template.Elements[1]).ShapeKind);
                    Assert.Equal(ShapeKind.BlockArrow, Assert.IsType<RectElement>(reopened.Template.Elements[2]).ShapeKind);
                    Assert.Equal(ShapeKind.Arc, Assert.IsType<RectElement>(reopened.Template.Elements[3]).ShapeKind);

                    // 7. Daily print mode blocks dropdown and shape placement
                    win.SetDesignMode(false);
                    Assert.False(popup.IsOpen);
                    Assert.False(win.OpenShapeDropdownForTest());
                    Assert.False(win.SelectShapePresetForTest("circle"));
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                });
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void TC_SHP_06_ShapePropertiesDialog_DynamicParams_OpenFillGuard_QuickInspector_AndLegacyNaming()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    win.SetDesignMode(true);
                    var tpl = win.CurrentLoaded!.Template;
                    tpl.Elements.Clear();

                    // Add a legacy explicitly-named RectElement ("边框 1") + an unnamed RectElement
                    var legacyRect = new RectElement
                    {
                        Name = "边框 1",
                        XMm = 2,
                        YMm = 2,
                        WidthMm = 24,
                        HeightMm = 14,
                        StrokeThicknessMm = 0.4,
                        ShapeKind = ShapeKind.Rectangle
                    };
                    var newShape = new RectElement
                    {
                        XMm = 30,
                        YMm = 10,
                        WidthMm = 20,
                        HeightMm = 20,
                        StrokeThicknessMm = 0.4,
                        ShapeKind = ShapeKind.Star,
                        Sides = 5,
                        InnerRatio = 0.40
                    };
                    tpl.Elements.Add(legacyRect);
                    tpl.Elements.Add(newShape);
                    FieldConfigurationService.EnsureElementNames(tpl);

                    // Verify legacy explicit name preserved & unnamed gets "形状 1"
                    Assert.Equal("边框 1", legacyRect.Name);
                    Assert.Equal("形状 1", newShape.Name);

                    // Another unnamed RectElement gets "形状 2"
                    var secondShape = new RectElement { XMm = 55, YMm = 10, WidthMm = 16, HeightMm = 16 };
                    tpl.Elements.Add(secondShape);
                    FieldConfigurationService.EnsureElementNames(tpl);
                    Assert.Equal("形状 2", secondShape.Name);

                    // ValidationAlertService displays RectElement as "形状"
                    var alertSummary = ValidationAlertService.BuildSummary(
                        new[] { new ValidationIssue { ErrorCode = LabelCraftErrorCode.TemplateCorrupted, Message = "形状参数无效", ElementId = newShape.Id } },
                        tpl);
                    Assert.Single(alertSummary.Cards);
                    Assert.Contains("形状", alertSummary.Cards[0].LocationText);

                    // Open UI-08 ElementPropertiesDialog on newShape (index 1)
                    var undoSnapshots = 0;
                    var mutateCount = 0;
                    var dlg = new ElementPropertiesDialog(
                        tpl,
                        elementIndex: 1,
                        fontChecker: new SkiaFontChecker(),
                        onBeforeMutate: () => { win.UndoRedo.PushSnapshot(tpl); undoSnapshots++; },
                        onMutated: () => mutateCount++);

                    Assert.Equal("形状属性", dlg.Title);
                    var navList = RequireControl<ListBox>(dlg, "CategoryListBox");
                    var navItems = navList.ItemsSource.Cast<ElementPropertiesDialog.NavItem>().ToList();
                    Assert.Contains(navItems, n => n.Key == "rect" && n.Label == "形状属性");

                    // 1bpp preview image generated
                    var previewImg = RequireControl<Image>(dlg, "DlgShapePreviewImage");
                    Assert.NotNull(previewImg.Source);

                    // Dynamic parameter panels for Star
                    var sidesPanel = RequireControl<FrameworkElement>(dlg, "DlgShapeSidesPanel");
                    var innerPanel = RequireControl<FrameworkElement>(dlg, "DlgShapeInnerRatioPanel");
                    var cornerPanel = RequireControl<FrameworkElement>(dlg, "DlgRectCornerRadiusPanel");
                    var arcPanel = RequireControl<FrameworkElement>(dlg, "DlgShapeArcPanel");
                    Assert.Equal(Visibility.Visible, sidesPanel.Visibility);
                    Assert.Equal(Visibility.Visible, innerPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, cornerPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, arcPanel.Visibility);

                    // Edit Star parameters + dash style + solid fill
                    RequireControl<TextBox>(dlg, "DlgShapeSidesBox").Text = "7";
                    RequireControl<TextBox>(dlg, "DlgShapeInnerRatioBox").Text = "0.35";
                    RequireControl<TextBox>(dlg, "DlgRectThicknessBox").Text = "0.6";
                    var dashCombo = RequireControl<ComboBox>(dlg, "DlgShapeDashStyleCombo");
                    dashCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.Single(d => d.Value == ShapeDashStyle.DashDot);
                    var fillSolid = RequireControl<RadioButton>(dlg, "DlgShapeFillSolidRadio");
                    Assert.True(fillSolid.IsEnabled);
                    fillSolid.IsChecked = true;
                    Assert.True(dlg.ApplyChangesForTest());

                    Assert.Equal(7, newShape.Sides);
                    Assert.Equal(0.35, newShape.InnerRatio!.Value, 2);
                    Assert.Equal(0.6, newShape.StrokeThicknessMm, 2);
                    Assert.Equal(ShapeDashStyle.DashDot, newShape.DashStyle);
                    Assert.True(newShape.IsFilled);
                    Assert.True(undoSnapshots > 0);
                    Assert.True(mutateCount > 0);

                    // Invalid inputs must be rejected without mutating element or pushing undo
                    var prevUndoCount = undoSnapshots;
                    RequireControl<TextBox>(dlg, "DlgShapeSidesBox").Text = "15";
                    Assert.False(dlg.ApplyChangesForTest());
                    Assert.Equal(7, newShape.Sides);
                    Assert.Equal(prevUndoCount, undoSnapshots);

                    RequireControl<TextBox>(dlg, "DlgShapeSidesBox").Text = "7";
                    RequireControl<TextBox>(dlg, "DlgShapeInnerRatioBox").Text = "0.95";
                    Assert.False(dlg.ApplyChangesForTest());
                    Assert.Equal(0.35, newShape.InnerRatio!.Value, 2);
                    Assert.Equal(prevUndoCount, undoSnapshots);

                    // Switch to open shape (LineArrow) -> solid fill disabled & hint visible
                    var kindCombo = RequireControl<ComboBox>(dlg, "DlgShapeKindCombo");
                    kindCombo.SelectedItem = ElementPropertyService.ShapeKindOptions.Single(k => k.Value == ShapeKind.LineArrow);
                    var fillDisabledHint = RequireControl<FrameworkElement>(dlg, "DlgShapeFillDisabledHint");
                    var doubleArrowCheck = RequireControl<CheckBox>(dlg, "DlgShapeDoubleArrowCheck");
                    Assert.True(dlg.ApplyChangesForTest());
                    Assert.Equal(ShapeKind.LineArrow, newShape.ShapeKind);
                    Assert.False(newShape.IsFilled);
                    Assert.False(fillSolid.IsEnabled);
                    Assert.Equal(Visibility.Visible, fillDisabledHint.Visibility);
                    Assert.Equal(Visibility.Visible, doubleArrowCheck.Visibility);

                    // Switch to Arc(Open) -> also disables solid fill
                    kindCombo.SelectedItem = ElementPropertyService.ShapeKindOptions.Single(k => k.Value == ShapeKind.Arc);
                    Assert.True(dlg.ApplyChangesForTest());
                    var arcClosureCombo = RequireControl<ComboBox>(dlg, "DlgShapeArcClosureCombo");
                    arcClosureCombo.SelectedItem = ElementPropertyService.ShapeArcClosureOptions.Single(c => c.Value == ShapeArcClosure.Open);
                    Assert.True(dlg.ApplyChangesForTest());
                    Assert.Equal(ShapeKind.Arc, newShape.ShapeKind);
                    Assert.Equal(ShapeArcClosure.Open, newShape.ArcClosure);
                    Assert.False(fillSolid.IsEnabled);
                    Assert.False(newShape.IsFilled);

                    // Right-side Quick Inspector & Top Quick Format Bar sync + live commit + Undo/Redo
                    var tree = RequireControl<ListBox>(win, "ElementsTreeList");
                    win.UndoRedo.Clear();
                    // Select legacyRect (index 0) via tree
                    tree.ItemsSource = tpl.Elements.Select(e => FieldConfigurationService.DescribeElement(e, tpl)).ToList();
                    tree.SelectedIndex = 0;

                    var propRectPanel = RequireControl<FrameworkElement>(win, "PropRectStylePanel");
                    Assert.Equal(Visibility.Visible, propRectPanel.Visibility);
                    var propKindCombo = RequireControl<ComboBox>(win, "PropShapeKindCombo");
                    var propDashCombo = RequireControl<ComboBox>(win, "PropShapeDashStyleCombo");
                    var propFillCheck = RequireControl<CheckBox>(win, "PropShapeFilledCheck");
                    propKindCombo.SelectedItem = ElementPropertyService.ShapeKindOptions.Single(k => k.Value == ShapeKind.ChamferedRectangle);
                    propDashCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.Single(d => d.Value == ShapeDashStyle.Dash);
                    propFillCheck.IsChecked = true;
                    RequireControl<TextBox>(win, "PropRectCornerRadiusBox").Text = "2.5";
                    Assert.True(win.CommitInspectorChangesForTest());

                    Assert.Equal(ShapeKind.ChamferedRectangle, legacyRect.ShapeKind);
                    Assert.Equal(ShapeDashStyle.Dash, legacyRect.DashStyle);
                    Assert.True(legacyRect.IsFilled);
                    Assert.Equal(2.5, legacyRect.CornerRadiusMm, 2);

                    // Top Quick Format Bar fill toggle & rotate +90°
                    var quickFillToggle = RequireControl<ToggleButton>(win, "QuickShapeFillToggle");
                    Assert.True(quickFillToggle.IsEnabled);
                    Assert.True(quickFillToggle.IsChecked == true);
                    ClickToggle(quickFillToggle, false);
                    Assert.False(legacyRect.IsFilled);

                    win.QuickRotateSelected90ForTest();
                    Assert.Equal(RotationDegrees.Deg90, legacyRect.Rotation);
                    Assert.Equal(14.0, legacyRect.WidthMm, 2);
                    Assert.Equal(24.0, legacyRect.HeightMm, 2);

                    // Undo reverts rotation
                    ClickButton(RequireControl<Button>(win, "UndoBtn"));
                    var restoredRect = Assert.IsType<RectElement>(win.CurrentLoaded.Template.Elements[0]);
                    Assert.Equal(RotationDegrees.Deg0, restoredRect.Rotation);
                    Assert.Equal(24.0, restoredRect.WidthMm, 2);
                    Assert.Equal(14.0, restoredRect.HeightMm, 2);
                });
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
