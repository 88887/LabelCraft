using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class ElementPropertiesAndStylesTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? exception = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeT24Rc5Backend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<PrintJobContext> SubmittedJobs { get; } = new();

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                if (!string.IsNullOrWhiteSpace(printerName) && MediaByPrinter.TryGetValue(printerName, out var media))
                {
                    return media;
                }

                return new PrinterMediaInfo { PrinterName = printerName ?? string.Empty, IsAvailable = false, PaperSizeAvailable = false };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                if (!string.IsNullOrWhiteSpace(printerName) && StatusByPrinter.TryGetValue(printerName, out var status))
                {
                    return status;
                }

                return new PrinterStatusInfo { PrinterName = printerName ?? string.Empty, IsOnline = false, HasError = true, StatusText = "不可用" };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmittedJobs.Add(job);
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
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
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T24RC5_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static FakePrintBackend CreateReadyBackend(string printerName = "Zebra-RC5", double widthMm = 80, double heightMm = 50)
        {
            var backend = new FakePrintBackend();
            backend.MediaByPrinter[printerName] = new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = widthMm,
                PaperHeightMm = heightMm
            };
            backend.StatusByPrinter[printerName] = new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };
            return backend;
        }

        private static string CreateSamplePng(string dir, string name, SKColor color)
        {
            var path = Path.Combine(dir, name);
            using var bmp = new SKBitmap(24, 16);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Fill };
                canvas.DrawRect(2, 2, 20, 12, paint);
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
            return path;
        }

        private static T RequireControl<T>(FrameworkElement root, string name) where T : FrameworkElement
        {
            var ctrl = root.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static void SelectComboByStringMatch(ComboBox combo, string expectedContains)
        {
            foreach (var item in combo.Items)
            {
                var text = item?.ToString() ?? string.Empty;
                if (item is ComboBoxItem cbi)
                {
                    text = cbi.Content?.ToString() ?? cbi.Tag?.ToString() ?? string.Empty;
                }
                else if (item != null)
                {
                    var labelProp = item.GetType().GetProperty("Label");
                    var valueProp = item.GetType().GetProperty("Value");
                    if (labelProp != null)
                    {
                        text = labelProp.GetValue(item)?.ToString() ?? text;
                    }
                    if (valueProp != null)
                    {
                        var valStr = valueProp.GetValue(item)?.ToString() ?? string.Empty;
                        if (string.Equals(valStr, expectedContains, StringComparison.OrdinalIgnoreCase))
                        {
                            combo.SelectedItem = item;
                            return;
                        }
                    }
                }

                if (text.Contains(expectedContains, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }

            Assert.Fail($"ComboBox '{combo.Name}' did not contain an item matching '{expectedContains}'.");
        }

        [Fact]
        public void AllSixElementTypes_EditablePropertiesAndRotation_SaveAndReopenRoundTrip()
        {
            var dir = CreateTempDir();
            var tplPath = Path.Combine(dir, "six_elements.albl");
            var configPath = Path.Combine(dir, "config.json");
            var logo1Path = CreateSamplePng(dir, "logo1.png", SKColors.Black);
            var logo2Path = CreateSamplePng(dir, "logo2.png", SKColors.DarkSlateGray);

            try
            {
                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var backend = CreateReadyBackend();
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    Assert.True(win.IsDesignModeForTest);
                    win.CurrentLoaded!.Template.Elements.Clear();
                    win.RefreshDesignerFromTemplateForTest();

                    // 1. Add TextElement & edit all text styles + rotation + field binding
                    var addTextBtn = RequireControl<Button>(win, "AddTextElementBtn");
                    addTextBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(25, 25), new CanvasSize(400, 250), isCtrlPressed: false));
                    Assert.Single(win.CurrentLoaded.Template.Elements);
                    Assert.IsType<TextElement>(win.CurrentLoaded.Template.Elements[0]);

                    win.SelectElementForTest(0);
                    var textPanel = RequireControl<FrameworkElement>(win, "PropTextStylePanel");
                    Assert.Equal(Visibility.Visible, textPanel.Visibility);
                    var rotationPanel = RequireControl<FrameworkElement>(win, "PropRotationPanel");
                    Assert.Equal(Visibility.Visible, rotationPanel.Visibility);

                    var fontCombo = RequireControl<ComboBox>(win, "PropTextFontFamilyCombo");
                    Assert.True(fontCombo.Items.Count > 0, "Expected installed Windows fonts to populate font list.");
                    SelectComboByStringMatch(fontCombo, "Arial");
                    RequireControl<TextBox>(win, "PropTextFontSizeBox").Text = "12.5";
                    RequireControl<CheckBox>(win, "PropTextBoldCheck").IsChecked = true;
                    RequireControl<CheckBox>(win, "PropTextItalicCheck").IsChecked = true;
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropTextAlignCombo"), "Center");
                    RequireControl<TextBox>(win, "PropTextLineSpacingBox").Text = "1.35";
                    RequireControl<CheckBox>(win, "PropTextWordWrapCheck").IsChecked = false;
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 1; // 90 deg

                    Assert.True(win.CommitInspectorChangesForTest());
                    var textEl = Assert.IsType<TextElement>(win.CurrentLoaded.Template.Elements[0]);
                    Assert.Equal("Arial", textEl.FontFamily);
                    Assert.Equal(12.5, textEl.FontSizePt, 2);
                    Assert.True(textEl.IsBold);
                    Assert.True(textEl.IsItalic);
                    Assert.Equal(LabelCraft.Core.Models.TextAlignment.Center, textEl.Alignment);
                    Assert.Equal(1.35, textEl.LineSpacing, 2);
                    Assert.False(textEl.WordWrap);
                    Assert.Equal(RotationDegrees.Deg90, textEl.Rotation);

                    // 2. Add 1D BarcodeElement & edit symbology + HRI + rotation
                    var add1DBtn = RequireControl<Button>(win, "AddBarcode1DElementBtn");
                    add1DBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(25, 90), new CanvasSize(400, 250), isCtrlPressed: false));
                    win.SelectElementForTest(1);
                    var barcodePanel = RequireControl<FrameworkElement>(win, "PropBarcodeStylePanel");
                    Assert.Equal(Visibility.Visible, barcodePanel.Visibility);
                    Assert.Equal(Visibility.Visible, rotationPanel.Visibility);

                    var symbologyCombo = RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo");
                    Assert.Equal(19, symbologyCombo.Items.Count); // All 19 confirmed symbologies
                    SelectComboByStringMatch(symbologyCombo, nameof(BarcodeSymbology.Code39));
                    RequireControl<CheckBox>(win, "PropBarcodeShowHriCheck").IsChecked = true;
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeHriPosCombo"), nameof(HriPosition.Top));
                    RequireControl<TextBox>(win, "PropBarcodeHriFontSizeBox").Text = "9.5";
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeHriFontFamilyCombo"), "Arial");
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 2; // 180 deg

                    Assert.True(win.CommitInspectorChangesForTest());
                    var bc1d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(BarcodeSymbology.Code39, bc1d.Symbology);
                    Assert.True(bc1d.ShowHumanReadableText);
                    Assert.Equal(HriPosition.Top, bc1d.HriPosition);
                    Assert.Equal(9.5, bc1d.HriFontSizePt, 2);
                    Assert.Equal("Arial", bc1d.HriFontFamily);
                    Assert.Equal(RotationDegrees.Deg180, bc1d.Rotation);

                    // 3. Add 2D BarcodeElement & edit symbology to QrCode + HRI off + rotation 270
                    var add2DBtn = RequireControl<Button>(win, "AddBarcode2DElementBtn");
                    add2DBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(280, 70), new CanvasSize(400, 250), isCtrlPressed: false));
                    win.SelectElementForTest(2);
                    SelectComboByStringMatch(symbologyCombo, nameof(BarcodeSymbology.QrCode));
                    RequireControl<CheckBox>(win, "PropBarcodeShowHriCheck").IsChecked = false;
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 3; // 270 deg
                    Assert.True(win.CommitInspectorChangesForTest());

                    var bc2d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[2]);
                    Assert.Equal(BarcodeSymbology.QrCode, bc2d.Symbology);
                    Assert.False(bc2d.ShowHumanReadableText);
                    Assert.Equal(RotationDegrees.Deg270, bc2d.Rotation);

                    // 4. Add ImageElement & edit KeepAspectRatio + Rotation + replace asset
                    Assert.True(win.ImportImageElementFromFileForTest(logo1Path));
                    win.SelectElementForTest(3);
                    var imgPanel = RequireControl<FrameworkElement>(win, "PropImageStylePanel");
                    Assert.Equal(Visibility.Visible, imgPanel.Visibility);
                    Assert.Equal(Visibility.Visible, rotationPanel.Visibility);

                    var originalAsset = Assert.IsType<ImageElement>(win.CurrentLoaded.Template.Elements[3]).AssetFileName;
                    RequireControl<CheckBox>(win, "PropImageKeepAspectCheck").IsChecked = false;
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 1; // 90 deg
                    Assert.True(win.CommitInspectorChangesForTest());

                    var imgEl = Assert.IsType<ImageElement>(win.CurrentLoaded.Template.Elements[3]);
                    Assert.False(imgEl.KeepAspectRatio);
                    Assert.Equal(RotationDegrees.Deg90, imgEl.Rotation);
                    Assert.Equal(originalAsset, imgEl.AssetFileName);

                    // Verify replace image button exists and replaces embedded asset without losing properties
                    var replaceImgBtn = RequireControl<Button>(win, "PropImageReplaceBtn");
                    Assert.Equal(Visibility.Visible, replaceImgBtn.Visibility);
                    Assert.True(win.ReplaceSelectedImageAssetFromFileForTest(logo2Path));
                    imgEl = Assert.IsType<ImageElement>(win.CurrentLoaded.Template.Elements[3]);
                    Assert.NotEqual(originalAsset, imgEl.AssetFileName);
                    Assert.False(imgEl.KeepAspectRatio);
                    Assert.Equal(RotationDegrees.Deg90, imgEl.Rotation);

                    // 5. Add LineElement & edit IsHorizontal + StrokeThicknessMm + Rotation (now supported for Line!)
                    var addLineBtn = RequireControl<Button>(win, "AddLineElementBtn");
                    addLineBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(10, 60), new CanvasSize(400, 250), isCtrlPressed: false));
                    win.SelectElementForTest(4);
                    var linePanel = RequireControl<FrameworkElement>(win, "PropLineStylePanel");
                    Assert.Equal(Visibility.Visible, linePanel.Visibility);
                    Assert.Equal(Visibility.Visible, rotationPanel.Visibility);

                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropLineOrientationCombo"), "垂直");
                    RequireControl<TextBox>(win, "PropLineThicknessBox").Text = "0.65";
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 1; // 90 deg
                    Assert.True(win.CommitInspectorChangesForTest());

                    var lineEl = Assert.IsType<LineElement>(win.CurrentLoaded.Template.Elements[4]);
                    Assert.False(lineEl.IsHorizontal);
                    Assert.Equal(0.65, lineEl.StrokeThicknessMm, 2);
                    Assert.Equal(RotationDegrees.Deg90, lineEl.Rotation);

                    // 6. Add RectElement & edit StrokeThicknessMm + CornerRadiusMm + Rotation (now supported for Rect!)
                    var addRectBtn = RequireControl<Button>(win, "AddRectElementBtn");
                    addRectBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(5, 5), new CanvasSize(400, 250), isCtrlPressed: false));
                    win.SelectElementForTest(5);
                    var rectPanel = RequireControl<FrameworkElement>(win, "PropRectStylePanel");
                    Assert.Equal(Visibility.Visible, rectPanel.Visibility);
                    Assert.Equal(Visibility.Visible, rotationPanel.Visibility);

                    RequireControl<TextBox>(win, "PropRectThicknessBox").Text = "0.8";
                    RequireControl<TextBox>(win, "PropRectCornerRadiusBox").Text = "1.5";
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 3; // 270 deg
                    Assert.True(win.CommitInspectorChangesForTest());

                    var rectEl = Assert.IsType<RectElement>(win.CurrentLoaded.Template.Elements[5]);
                    Assert.Equal(0.8, rectEl.StrokeThicknessMm, 2);
                    Assert.Equal(1.5, rectEl.CornerRadiusMm, 2);
                    Assert.Equal(RotationDegrees.Deg270, rectEl.Rotation);

                    // Save & reopen in a fresh MainWindow
                    Assert.True(win.SaveAsTemplateForTestAsync(tplPath).GetAwaiter().GetResult());
                    win.Close();

                    var win2 = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    Assert.True(win2.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    Assert.True(win2.IsDesignModeForTest);

                    var reopened = win2.CurrentLoaded!.Template.Elements;
                    Assert.Equal(6, reopened.Count);

                    var rText = Assert.IsType<TextElement>(reopened[0]);
                    Assert.Equal("Arial", rText.FontFamily);
                    Assert.Equal(12.5, rText.FontSizePt, 2);
                    Assert.True(rText.IsBold);
                    Assert.True(rText.IsItalic);
                    Assert.Equal(LabelCraft.Core.Models.TextAlignment.Center, rText.Alignment);
                    Assert.Equal(1.35, rText.LineSpacing, 2);
                    Assert.False(rText.WordWrap);
                    Assert.Equal(RotationDegrees.Deg90, rText.Rotation);

                    var rBc1 = Assert.IsType<BarcodeElement>(reopened[1]);
                    Assert.Equal(BarcodeSymbology.Code39, rBc1.Symbology);
                    Assert.True(rBc1.ShowHumanReadableText);
                    Assert.Equal(HriPosition.Top, rBc1.HriPosition);
                    Assert.Equal(9.5, rBc1.HriFontSizePt, 2);
                    Assert.Equal("Arial", rBc1.HriFontFamily);
                    Assert.Equal(RotationDegrees.Deg180, rBc1.Rotation);

                    var rBc2 = Assert.IsType<BarcodeElement>(reopened[2]);
                    Assert.Equal(BarcodeSymbology.QrCode, rBc2.Symbology);
                    Assert.False(rBc2.ShowHumanReadableText);
                    Assert.Equal(RotationDegrees.Deg270, rBc2.Rotation);

                    var rImg = Assert.IsType<ImageElement>(reopened[3]);
                    Assert.False(rImg.KeepAspectRatio);
                    Assert.Equal(RotationDegrees.Deg90, rImg.Rotation);
                    Assert.True(win2.CurrentLoaded.Assets.ContainsKey(rImg.AssetFileName));

                    var rLine = Assert.IsType<LineElement>(reopened[4]);
                    Assert.False(rLine.IsHorizontal);
                    Assert.Equal(0.65, rLine.StrokeThicknessMm, 2);

                    var rRect = Assert.IsType<RectElement>(reopened[5]);
                    Assert.Equal(0.8, rRect.StrokeThicknessMm, 2);
                    Assert.Equal(1.5, rRect.CornerRadiusMm, 2);

                    win2.Close();
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void InvalidBarcodeDataForSelectedSymbology_BlockedBeforePrintQueueAndPreservesProgress()
        {
            var dir = CreateTempDir();
            var tplPath = Path.Combine(dir, "ean13_guard.albl");
            var configPath = Path.Combine(dir, "config.json");

            try
            {
                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var backend = CreateReadyBackend();
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    Assert.True(win.IsDesignModeForTest);
                    // Select default barcode (index 1), bind to f_pn, then switch symbology to EAN-13 and commit
                    Assert.True(win.ApplyElementBindingViaInspectorForTest(1, ElementContentBindingMode.FieldReference, fieldId: "f_pn"));
                    win.SelectElementForTest(1);
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo"), nameof(BarcodeSymbology.Ean13));
                    Assert.True(win.CommitInspectorChangesForTest());
                    var bc = Assert.IsType<BarcodeElement>(win.CurrentLoaded!.Template.Elements[1]);
                    Assert.Equal(BarcodeSymbology.Ean13, bc.Symbology);

                    // Save and switch to daily print mode
                    Assert.True(win.SaveAsTemplateForTestAsync(tplPath).GetAwaiter().GetResult());
                    win.SetDesignMode(false);

                    // Enter invalid EAN-13 data (letters + dash)
                    var pnBox = win.GetManualInputBox("f_pn");
                    Assert.NotNull(pnBox);
                    pnBox!.Text = "ABC-INVALID";

                    var invalidResult = win.TriggerShortcutF9ForTestAsync().GetAwaiter().GetResult();
                    Assert.NotNull(invalidResult);
                    Assert.False(invalidResult!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, invalidResult.ErrorCode);
                    Assert.False(invalidResult.SerialProgressPersisted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Contains(win.LastValidationIssues, i => i.ErrorCode == LabelCraftErrorCode.BarcodeDataInvalid && i.ElementId == bc.Id);

                    // Fix to valid 13-digit EAN-13 and print succeeds
                    pnBox.Text = "6901234567892";
                    var validResult = win.TriggerShortcutF9ForTestAsync().GetAwaiter().GetResult();
                    Assert.NotNull(validResult);
                    Assert.True(validResult!.Submitted);
                    Assert.Single(backend.SubmittedJobs);

                    win.Close();
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void InvalidElementPropertyValues_RejectedWithoutMutatingModelOrUndoStack()
        {
            var dir = CreateTempDir();
            var configPath = Path.Combine(dir, "config.json");

            try
            {
                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var win = new MainWindow(
                        configService: cfg,
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    Assert.True(win.IsDesignModeForTest);
                    win.CurrentLoaded!.Template.Elements.Add(new LineElement { XMm = 2, YMm = 40, WidthMm = 70, HeightMm = 1, StrokeThicknessMm = 0.3, IsHorizontal = true });
                    win.CurrentLoaded.Template.Elements.Add(new RectElement { XMm = 1, YMm = 1, WidthMm = 78, HeightMm = 48, StrokeThicknessMm = 0.4, CornerRadiusMm = 0.5 });
                    win.UndoRedo.Clear();
                    win.RefreshDesignerFromTemplateForTest();

                    // Invalid Text FontSize <= 0
                    win.SelectElementForTest(0);
                    RequireControl<TextBox>(win, "PropTextFontSizeBox").Text = "0";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(10, Assert.IsType<TextElement>(win.CurrentLoaded.Template.Elements[0]).FontSizePt);
                    Assert.False(win.UndoRedo.CanUndo);

                    // Invalid Text LineSpacing <= 0
                    RequireControl<TextBox>(win, "PropTextFontSizeBox").Text = "10";
                    RequireControl<TextBox>(win, "PropTextLineSpacingBox").Text = "-0.5";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(1.0, Assert.IsType<TextElement>(win.CurrentLoaded.Template.Elements[0]).LineSpacing);
                    Assert.False(win.UndoRedo.CanUndo);

                    // Invalid Barcode HRI FontSize <= 0 when ShowHri is true
                    win.SelectElementForTest(1);
                    RequireControl<CheckBox>(win, "PropBarcodeShowHriCheck").IsChecked = true;
                    RequireControl<TextBox>(win, "PropBarcodeHriFontSizeBox").Text = "0";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(8.0, Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]).HriFontSizePt);
                    Assert.False(win.UndoRedo.CanUndo);

                    // Invalid Line StrokeThickness <= 0
                    win.SelectElementForTest(2);
                    RequireControl<TextBox>(win, "PropLineThicknessBox").Text = "0";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(0.3, Assert.IsType<LineElement>(win.CurrentLoaded.Template.Elements[2]).StrokeThicknessMm);
                    Assert.False(win.UndoRedo.CanUndo);

                    // Invalid Rect CornerRadius < 0 and StrokeThickness <= 0
                    win.SelectElementForTest(3);
                    RequireControl<TextBox>(win, "PropRectCornerRadiusBox").Text = "-1";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(0.5, Assert.IsType<RectElement>(win.CurrentLoaded.Template.Elements[3]).CornerRadiusMm);
                    Assert.False(win.UndoRedo.CanUndo);

                    RequireControl<TextBox>(win, "PropRectCornerRadiusBox").Text = "0.5";
                    RequireControl<TextBox>(win, "PropRectThicknessBox").Text = "NaN";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(0.4, Assert.IsType<RectElement>(win.CurrentLoaded.Template.Elements[3]).StrokeThicknessMm);
                    Assert.False(win.UndoRedo.CanUndo);

                    win.Close();
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void EditUndoRedoCancel_PreservesMultiSegmentsAndSerialProgress()
        {
            var dir = CreateTempDir();
            var configPath = Path.Combine(dir, "config.json");

            try
            {
                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var win = new MainWindow(
                        configService: cfg,
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    win.CurrentLoaded!.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 100,
                        RulePrefixSnapshot = "A-",
                        RuleSuffixSnapshot = string.Empty,
                        RuleDigitLengthSnapshot = 4
                    };

                    Assert.True(win.IsDesignModeForTest);

                    // Default barcode at index 1 already has 3 segments: [f_pn, "-", f_sn]
                    win.SelectElementForTest(1);
                    var bcBefore = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(3, bcBefore.Segments.Count);

                    // Make edits in inspector and CANCEL -> model untouched, no undo pushed
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo"), nameof(BarcodeSymbology.Code39));
                    RequireControl<TextBox>(win, "PropBarcodeHriFontSizeBox").Text = "11";
                    win.CancelInspectorEditsForTest();

                    var bcAfterCancel = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(BarcodeSymbology.Code128, bcAfterCancel.Symbology);
                    Assert.Equal(8.0, bcAfterCancel.HriFontSizePt);
                    Assert.Equal(3, bcAfterCancel.Segments.Count);
                    Assert.False(win.UndoRedo.CanUndo);
                    Assert.Equal(100, win.CurrentLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Commit style/symbology/HRI/rotation edit -> multi-segments & progress preserved
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo"), nameof(BarcodeSymbology.Code39));
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeHriPosCombo"), nameof(HriPosition.Top));
                    RequireControl<TextBox>(win, "PropBarcodeHriFontSizeBox").Text = "11";
                    RequireControl<ComboBox>(win, "PropRotationCombo").SelectedIndex = 1; // 90 deg
                    Assert.True(win.CommitInspectorChangesForTest());

                    var bcEdited = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(BarcodeSymbology.Code39, bcEdited.Symbology);
                    Assert.Equal(HriPosition.Top, bcEdited.HriPosition);
                    Assert.Equal(11.0, bcEdited.HriFontSizePt);
                    Assert.Equal(RotationDegrees.Deg90, bcEdited.Rotation);
                    Assert.Equal(3, bcEdited.Segments.Count);
                    Assert.Equal("f_pn", bcEdited.Segments[0].Value);
                    Assert.Equal("-", bcEdited.Segments[1].Value);
                    Assert.Equal("f_sn", bcEdited.Segments[2].Value);
                    Assert.Equal(100, win.CurrentLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Undo -> restores Code128/Bottom/8pt/Deg0 while preserving multi-segments & progress
                    RequireControl<Button>(win, "UndoBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var bcUndone = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(BarcodeSymbology.Code128, bcUndone.Symbology);
                    Assert.Equal(HriPosition.Bottom, bcUndone.HriPosition);
                    Assert.Equal(8.0, bcUndone.HriFontSizePt);
                    Assert.Equal(RotationDegrees.Deg0, bcUndone.Rotation);
                    Assert.Equal(3, bcUndone.Segments.Count);
                    Assert.Equal(100, win.CurrentLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Redo -> reapplies Code39/Top/11pt/Deg90 while preserving multi-segments & progress
                    RequireControl<Button>(win, "RedoBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var bcRedone = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(BarcodeSymbology.Code39, bcRedone.Symbology);
                    Assert.Equal(HriPosition.Top, bcRedone.HriPosition);
                    Assert.Equal(11.0, bcRedone.HriFontSizePt);
                    Assert.Equal(RotationDegrees.Deg90, bcRedone.Rotation);
                    Assert.Equal(3, bcRedone.Segments.Count);
                    Assert.Equal(100, win.CurrentLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    win.Close();
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task ExistingTemplate_PreservesMissingFontAndCalibrationOffsetWithoutShiftingCoordinates()
        {
            var dir = CreateTempDir();
            var tplPath = Path.Combine(dir, "existing_legacy.albl");
            var configPath = Path.Combine(dir, "config.json");
            var ct = TestContext.Current.CancellationToken;

            try
            {
                var repo = new AlblTemplateRepository();
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "LegacyTemplate",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        CalibrationOffset = new PrintOffset { OffsetXMm = 1.0, OffsetYMm = -0.5 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "t_missing_font",
                                XMm = 6.5, YMm = 8.0, WidthMm = 40, HeightMm = 10,
                                FontFamily = "NonExistentFont_XYZ_999",
                                FontSizePt = 11,
                                IsBold = false,
                                Alignment = LabelCraft.Core.Models.TextAlignment.Left,
                                Segments = new List<DataSegment> { DataSegment.Fixed("SN:"), DataSegment.Field("f_pn") }
                            }
                        }
                    }
                };
                loaded.RuntimeState.LastManualValues["f_pn"] = "OLD-VAL";
                await repo.SaveTemplateAsync(tplPath, loaded, ct: ct);

                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var win = new MainWindow(
                        configService: cfg,
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    Assert.True(win.IsDesignModeForTest);

                    win.SelectElementForTest(0);
                    // Only toggle Bold + Right alignment; do NOT change font
                    RequireControl<CheckBox>(win, "PropTextBoldCheck").IsChecked = true;
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropTextAlignCombo"), "Right");
                    Assert.True(win.CommitInspectorChangesForTest());

                    var edited = Assert.IsType<TextElement>(win.CurrentLoaded!.Template.Elements[0]);
                    Assert.Equal("NonExistentFont_XYZ_999", edited.FontFamily);
                    Assert.True(edited.IsBold);
                    Assert.Equal(LabelCraft.Core.Models.TextAlignment.Right, edited.Alignment);
                    Assert.Equal(6.5, edited.XMm, 2);
                    Assert.Equal(8.0, edited.YMm, 2);
                    Assert.Equal(2, edited.Segments.Count);

                    Assert.True(win.SaveCurrentTemplateForTestAsync().GetAwaiter().GetResult());
                    win.Close();
                });

                var reloaded = await repo.LoadAsync(tplPath, ct);
                var rText = Assert.IsType<TextElement>(reloaded.Template.Elements[0]);
                Assert.Equal("NonExistentFont_XYZ_999", rText.FontFamily);
                Assert.True(rText.IsBold);
                Assert.Equal(LabelCraft.Core.Models.TextAlignment.Right, rText.Alignment);
                Assert.Equal(6.5, rText.XMm, 2);
                Assert.Equal(8.0, rText.YMm, 2);
                Assert.Equal(1.0, reloaded.Template.CalibrationOffset.OffsetXMm, 2);
                Assert.Equal(-0.5, reloaded.Template.CalibrationOffset.OffsetYMm, 2);
                Assert.Equal("OLD-VAL", reloaded.RuntimeState.LastManualValues["f_pn"]);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void DailyPrintMode_IsStrictlyReadOnlyForElementCreationAndPropertyEdits()
        {
            var dir = CreateTempDir();
            var configPath = Path.Combine(dir, "config.json");
            var logoPath = CreateSamplePng(dir, "logo_ro.png", SKColors.Black);

            try
            {
                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var win = new MainWindow(
                        configService: cfg,
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);
                    var initialCount = win.CurrentLoaded!.Template.Elements.Count;
                    var originalText = Assert.IsType<TextElement>(win.CurrentLoaded.Template.Elements[0]);
                    var origFontSize = originalText.FontSizePt;

                    win.SelectElementForTest(0);
                    RequireControl<TextBox>(win, "PropTextFontSizeBox").Text = "24";
                    Assert.False(win.CommitInspectorChangesForTest());
                    Assert.Equal(origFontSize, originalText.FontSizePt);

                    Assert.False(win.ImportImageElementFromFileForTest(logoPath));
                    Assert.False(win.ReplaceSelectedImageAssetFromFileForTest(logoPath));
                    Assert.Equal(initialCount, win.CurrentLoaded.Template.Elements.Count);
                    Assert.False(win.UndoRedo.CanUndo);

                    win.Close();
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AllTwelveSymbologies_SelectableInInspector_AndHriConfigurationAffectsRenderedOutput()
        {
            var dir = CreateTempDir();
            var configPath = Path.Combine(dir, "config.json");

            try
            {
                RunOnSta(() =>
                {
                    var cfg = new LocalAppConfigService(configPath);
                    var win = new MainWindow(
                        configService: cfg,
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-RC5" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    Assert.True(win.IsDesignModeForTest);
                    win.SelectElementForTest(1);
                    var symbologyCombo = RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo");
                    var allSymbologies = Enum.GetValues<BarcodeSymbology>();
                    Assert.Equal(allSymbologies.Length, symbologyCombo.Items.Count);

                    foreach (var sym in allSymbologies)
                    {
                        symbologyCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == sym);
                        Assert.True(win.CommitInspectorChangesForTest());
                        var bc = Assert.IsType<BarcodeElement>(win.CurrentLoaded!.Template.Elements[1]);
                        Assert.Equal(sym, bc.Symbology);
                    }

                    // Switch back to Code128 and verify HRI toggle/position/size changes 1bpp rendered pixels
                    SelectComboByStringMatch(symbologyCombo, nameof(BarcodeSymbology.Code128));
                    RequireControl<CheckBox>(win, "PropBarcodeShowHriCheck").IsChecked = false;
                    Assert.True(win.CommitInspectorChangesForTest());

                    var renderer = new SkiaLabelRenderer();
                    var expander = new BatchDataExpander();
                    var plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P123-8801A" }
                    };
                    var expanded = expander.Expand(win.CurrentLoaded!.Template, win.CurrentLoaded.RuntimeState, plan, new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0))).First();
                    var opts = new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp };

                    byte[] noHriBytes;
                    using (var bmpNoHri = renderer.RenderLabel(win.CurrentLoaded.Template, expanded, win.CurrentLoaded.Assets, opts))
                    {
                        noHriBytes = bmpNoHri.Bytes;
                    }

                    RequireControl<CheckBox>(win, "PropBarcodeShowHriCheck").IsChecked = true;
                    SelectComboByStringMatch(RequireControl<ComboBox>(win, "PropBarcodeHriPosCombo"), nameof(HriPosition.Top));
                    RequireControl<TextBox>(win, "PropBarcodeHriFontSizeBox").Text = "10";
                    Assert.True(win.CommitInspectorChangesForTest());

                    byte[] topHriBytes;
                    using (var bmpTopHri = renderer.RenderLabel(win.CurrentLoaded.Template, expanded, win.CurrentLoaded.Assets, opts))
                    {
                        topHriBytes = bmpTopHri.Bytes;
                    }

                    Assert.False(noHriBytes.SequenceEqual(topHriBytes), "Expected toggling HRI on (Top, 10pt) to change rendered 1bpp output.");
                    win.Close();
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
