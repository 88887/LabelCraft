using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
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
using LabelCraft.Desktop.Views;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class BarcodePropertiesAndResizeUiTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? exception = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeT28Backend";
            public List<PrintJobContext> SubmittedJobs { get; } = new();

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

        private static T RequireControl<T>(FrameworkElement root, string name) where T : FrameworkElement
        {
            var ctrl = root.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static string DecodeQrMatrix(EncodedBarcodeMatrix encoded)
        {
            const int scale = 4;
            const int quiet = 4;
            var w = (encoded.ModulesWidth + quiet * 2) * scale;
            var h = (encoded.ModulesHeight + quiet * 2) * scale;
            var rgb = new byte[w * h * 3];
            Array.Fill(rgb, (byte)255);
            for (var my = 0; my < encoded.ModulesHeight; my++)
            {
                for (var mx = 0; mx < encoded.ModulesWidth; mx++)
                {
                    if (!encoded.Matrix[mx, my]) continue;
                    var x0 = (mx + quiet) * scale;
                    var y0 = (my + quiet) * scale;
                    for (var dy = 0; dy < scale; dy++)
                    {
                        for (var dx = 0; dx < scale; dx++)
                        {
                            var idx = ((y0 + dy) * w + (x0 + dx)) * 3;
                            rgb[idx] = 0;
                            rgb[idx + 1] = 0;
                            rgb[idx + 2] = 0;
                        }
                    }
                }
            }

            var reader = new ZXing.BarcodeReaderGeneric
            {
                AutoRotate = false,
                Options = new ZXing.Common.DecodingOptions
                {
                    PossibleFormats = new List<ZXing.BarcodeFormat> { ZXing.BarcodeFormat.QR_CODE },
                    TryHarder = true
                }
            };
            var result = reader.Decode(new ZXing.RGBLuminanceSource(rgb, w, h, ZXing.RGBLuminanceSource.BitmapFormat.RGB24));
            Assert.NotNull(result);
            return result!.Text;
        }

        [Fact]
        public void TC_BC_07_ElementPropertiesDualPages_12Symbologies_QrLinkage_CanvasResizeUndo_SaveReopen_DailyReadOnly()
        {
            RunOnSta(() =>
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T28_UI_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var repo = new AlblTemplateRepository();
                    var backend = new FakePrintBackend();
                    var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-T28" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 17, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        var tplPath = Path.Combine(dir, "t28.albl");
                        win.LoadDemoSampleTemplateForTest();
                        win.CurrentLoaded!.Template.Elements.Clear();
                        win.RefreshDesignerFromTemplateForTest();

                        // Daily print mode: read-only (cannot add barcodes or resize)
                        win.SetDesignMode(false);
                        var add1DBtn = RequireControl<Button>(win, "AddBarcode1DElementBtn");
                        var add2DBtn = RequireControl<Button>(win, "AddBarcode2DElementBtn");
                        add1DBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Empty(win.CurrentLoaded.Template.Elements);

                        // Enter design mode
                        win.SetDesignMode(true);
                        Assert.True(win.IsDesignModeForTest);

                        // 1. Add 1D barcode: X=0.30 mm, H=12.0 mm, HRI=true
                        add1DBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(25, 90), new CanvasSize(400, 250), isCtrlPressed: false));
                        Assert.Single(win.CurrentLoaded.Template.Elements);
                        var bc1d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        Assert.Equal(BarcodeSymbology.Code128, bc1d.Symbology);
                        Assert.Equal(0.30, bc1d.XDimensionMm);
                        Assert.Equal(12.0, bc1d.HeightMm);
                        Assert.True(bc1d.ShowHumanReadableText);

                        // 2. Add 2D barcode: X=0.40 mm, HRI=false
                        add2DBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(280, 70), new CanvasSize(400, 250), isCtrlPressed: false));
                        Assert.Equal(2, win.CurrentLoaded.Template.Elements.Count);
                        var bc2d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                        Assert.Equal(BarcodeSymbology.DataMatrix, bc2d.Symbology);
                        Assert.Equal(0.40, bc2d.XDimensionMm);
                        Assert.False(bc2d.ShowHumanReadableText);

                        // 3. Open ElementPropertiesDialog on 2D barcode & verify dual pages + 12 symbologies + QR linkage
                        var undoRedo = new UndoRedoManager();
                        var dlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 1,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => undoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });

                        var navList = RequireControl<ListBox>(dlg, "CategoryListBox");
                        var navItems = navList.ItemsSource.Cast<ElementPropertiesDialog.NavItem>().ToList();
                        Assert.Contains(navItems, n => n.Key == "barcode" && n.Label == "符号体系和大小");
                        Assert.Contains(navItems, n => n.Key == "barcode_hri" && n.Label == "可读性");
                        Assert.Contains(navItems, n => n.Key == "position");

                        // Verify existing Transform modal & 33 ASCII control char controls still exist intact
                        Assert.NotNull(dlg.FindName("ControlCharMenu"));
                        Assert.NotNull(dlg.FindName("SegPrefixControlCharBtn"));
                        Assert.NotNull(dlg.FindName("SegSuffixControlCharBtn"));
                        Assert.NotNull(dlg.FindName("RowTransformSuppression"));

                        // Switch through all 19 symbologies & verify dynamic special panels
                        var symCombo = RequireControl<ComboBox>(dlg, "DlgSymbologyCombo");
                        Assert.Equal(19, symCombo.Items.Count);

                        void SelectSymbology(BarcodeSymbology sym)
                        {
                            symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == sym);
                            Assert.True(dlg.CommitBarcodeDetailsForTest());
                        }

                        SelectSymbology(BarcodeSymbology.QrCode);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelQrOptions").Visibility);
                        Assert.False(RequireControl<ComboBox>(dlg, "DlgQrEncodingCombo").IsEnabled); // Auto mode -> disabled

                        // Switch QR StartMode to Binary -> TextEncoding enabled; switch to Shift-JIS
                        var qrModeCombo = RequireControl<ComboBox>(dlg, "DlgQrStartModeCombo");
                        qrModeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.True(RequireControl<ComboBox>(dlg, "DlgQrEncodingCombo").IsEnabled);

                        var qrEncCombo = RequireControl<ComboBox>(dlg, "DlgQrEncodingCombo");
                        qrEncCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.ShiftJis);
                        var qrEcCombo = RequireControl<ComboBox>(dlg, "DlgQrEcCombo");
                        qrEcCombo.SelectedItem = ElementPropertyService.QrErrorCorrectionOptions.First(o => o.Value == QrErrorCorrectionLevel.L);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, bc2d.TextEncoding);
                        Assert.Equal(QrErrorCorrectionLevel.L, bc2d.QrErrorCorrection);

                        // Modify XDimensionMm -> 0.50 mm, verify bounding box expands automatically
                        var oldQrW = bc2d.WidthMm;
                        RequireControl<TextBox>(dlg, "DlgBarcodeXDimBox").Text = "0.50";
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(0.50, bc2d.XDimensionMm);
                        Assert.True(bc2d.WidthMm > oldQrW);
                        Assert.Equal(bc2d.WidthMm, bc2d.HeightMm, 2);

                        // Verify other symbology panels appear dynamically
                        SelectSymbology(BarcodeSymbology.DataMatrix);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelDmOptions").Visibility);
                        Assert.True(RequireControl<ComboBox>(dlg, "DlgDmPrefixCombo").IsEnabled);

                        SelectSymbology(BarcodeSymbology.Gs1DataMatrix);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelDmOptions").Visibility);
                        Assert.False(RequireControl<ComboBox>(dlg, "DlgDmPrefixCombo").IsEnabled);

                        SelectSymbology(BarcodeSymbology.Pdf417);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelPdf417Options").Visibility);

                        SelectSymbology(BarcodeSymbology.Code128);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelCode128Options").Visibility);
                        Assert.True(RequireControl<TextBox>(dlg, "DlgBarcodeHeightBox").IsEnabled);
                        Assert.False(RequireControl<ComboBox>(dlg, "DlgBarcodeRatioCombo").IsEnabled);

                        SelectSymbology(BarcodeSymbology.Code39);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelCode39Options").Visibility);
                        Assert.True(RequireControl<ComboBox>(dlg, "DlgBarcodeRatioCombo").IsEnabled);

                        SelectSymbology(BarcodeSymbology.Itf14);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelItf14Options").Visibility);
                        Assert.True(RequireControl<ComboBox>(dlg, "DlgBarcodeRatioCombo").IsEnabled);

                        SelectSymbology(BarcodeSymbology.Ean13);
                        Assert.Equal(Visibility.Visible, RequireControl<FrameworkElement>(dlg, "PanelEanUpcOptions").Visibility);

                        // Restore QR Code for save/reopen check
                        SelectSymbology(BarcodeSymbology.QrCode);
                        qrModeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        qrEncCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Gb2312);
                        qrEcCombo.SelectedItem = ElementPropertyService.QrErrorCorrectionOptions.First(o => o.Value == QrErrorCorrectionLevel.H);
                        RequireControl<TextBox>(dlg, "DlgBarcodeXDimBox").Text = "0.45";
                        Assert.True(dlg.CommitBarcodeDetailsForTest());

                        // 4. Canvas resize handle drag on 1D (Bottom handle -> height only, X unchanged; Right handle -> X updated)
                        var surface = new CanvasSize(800, 500);
                        win.SelectElementForTest(0);
                        var orig1DX = bc1d.XDimensionMm!.Value;
                        var orig1DH = bc1d.HeightMm;

                        // Bottom handle drag on 1D barcode
                        var hBottom = win.CanvasInteraction.GetResizeHandleCenters(bc1d, win.CurrentLoaded.Template, surface)[ResizeHandle.Bottom];
                        win.CanvasInteraction.PointerDown(win.CurrentLoaded.Template, true, hBottom, surface, win.UndoRedo, selectedElementIndex: 0);
                        win.CanvasInteraction.PointerMove(win.CurrentLoaded.Template, true, new CanvasPoint(hBottom.X, hBottom.Y + 40), surface); // +4mm height
                        win.CompleteCanvasDrag();

                        Assert.Equal(orig1DX, bc1d.XDimensionMm);
                        Assert.True(bc1d.HeightMm > orig1DH + 3.0);

                        // Right handle drag on 1D barcode -> updates XDimensionMm, single undo restores both W and X
                        var beforeRightX = bc1d.XDimensionMm!.Value;
                        var beforeRightW = bc1d.WidthMm;
                        var hRight = win.CanvasInteraction.GetResizeHandleCenters(bc1d, win.CurrentLoaded.Template, surface)[ResizeHandle.Right];
                        win.CanvasInteraction.PointerDown(win.CurrentLoaded.Template, true, hRight, surface, win.UndoRedo, selectedElementIndex: 0);
                        win.CanvasInteraction.PointerMove(win.CurrentLoaded.Template, true, new CanvasPoint(hRight.X + 100, hRight.Y), surface); // +10mm width
                        win.CompleteCanvasDrag();

                        var afterRightX = bc1d.XDimensionMm!.Value;
                        Assert.True(afterRightX > beforeRightX);

                        // Single Ctrl+Z undo restores previous XDimensionMm & WidthMm
                        win.UndoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var restored1d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        Assert.Equal(beforeRightX, restored1d.XDimensionMm);
                        Assert.Equal(beforeRightW, restored1d.WidthMm, 2);

                        // Redo restores resized XDimensionMm
                        win.RedoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var redone1d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        Assert.Equal(afterRightX, redone1d.XDimensionMm);

                        // 5. Save .albl & reopen -> verify schemaVersion=3 and properties preserved
                        repo.SaveTemplateAsync(tplPath, win.CurrentLoaded).GetAwaiter().GetResult();
                        var reopened = repo.LoadAsync(tplPath).GetAwaiter().GetResult();
                        Assert.Equal(3, reopened.Manifest.SchemaVersion);
                        var reopenedQr = Assert.IsType<BarcodeElement>(reopened.Template.Elements[1]);
                        Assert.Equal(BarcodeSymbology.QrCode, reopenedQr.Symbology);
                        Assert.Equal(0.45, reopenedQr.XDimensionMm);
                        Assert.Equal(QrErrorCorrectionLevel.H, reopenedQr.QrErrorCorrection);
                        Assert.Equal(BarcodeTextEncoding.Gb2312, reopenedQr.TextEncoding);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            });
        }

        [Fact]
        public async Task TC_BC_08_DesktopPipeline_And_ZplGenerator_Consistency_And_InvalidBarcodeBlocksBeforePersist()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T28_Pipe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "t28_pipe.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "T28-CrossChannel",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_sn",
                                DisplayName = "SN",
                                SourceType = FieldSourceType.SerialNumber,
                                SerialRule = new SerialRule { Prefix = "", DigitLength = 6, InitialStart = 100 }
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new BarcodeElement
                            {
                                Id = "el_qr",
                                XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                                Symbology = BarcodeSymbology.QrCode,
                                ShowHumanReadableText = false,
                                XDimensionMm = 0.40,
                                QrStartMode = QrStartMode.Binary,
                                QrErrorCorrection = QrErrorCorrectionLevel.L,
                                TextEncoding = BarcodeTextEncoding.Gb2312,
                                Segments = new List<DataSegment> { DataSegment.Fixed("中文测试") }
                            },
                            new BarcodeElement
                            {
                                Id = "el_dm",
                                XMm = 30, YMm = 4, WidthMm = 18, HeightMm = 18,
                                Symbology = BarcodeSymbology.DataMatrix,
                                ShowHumanReadableText = false,
                                XDimensionMm = 0.40,
                                DataMatrixPrefix = DataMatrixPrefixMode.Macro06,
                                Segments = new List<DataSegment> { DataSegment.Fixed("1P12345") }
                            },
                            new BarcodeElement
                            {
                                Id = "el_c128",
                                XMm = 4, YMm = 28, WidthMm = 50, HeightMm = 12,
                                Symbology = BarcodeSymbology.Code128,
                                ShowHumanReadableText = true,
                                XDimensionMm = 0.35,
                                Code128CodeSet = Code128CodeSetMode.CodeSetC,
                                Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                            }
                        }
                    }
                };
                loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                {
                    LastUsedNumber = 100,
                    RulePrefixSnapshot = "",
                    RuleSuffixSnapshot = "",
                    RuleDigitLengthSnapshot = 6
                };

                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var backend = new FakePrintBackend();
                var pipeline = new PrintPipeline(
                    repo,
                    new CrossProcessTemplateLockProvider(),
                    backend: backend,
                    logger: new FakeLogger());

                var okRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra-T28",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 1,
                        CopiesPerSerial = 1
                    }
                }, TestContext.Current.CancellationToken);
                Assert.True(okRes.Submitted, okRes.ErrorMessage);
                Assert.Single(backend.SubmittedJobs);

                // Verify default Raster1Bpp ZPL output emits ^GFA 1bpp raster (ADR-0004)
                var zplGen = new ZplCommandGenerator();
                var defaultRasterZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(backend.SubmittedJobs[0], new PrinterCapability { Dpi = 203 }));
                Assert.Contains("^GFA,", defaultRasterZpl);
                Assert.DoesNotContain("^BQ", defaultRasterZpl);
                Assert.DoesNotContain("^BX", defaultRasterZpl);
                Assert.DoesNotContain("^BC", defaultRasterZpl);

                // Verify explicit Native ZPL output reflects module dots and QR error correction L when native-equivalent
                var nativeTemplate = new LabelTemplate
                {
                    Name = "T28-Native-Zpl",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                    Elements = new List<LabelElement>
                    {
                        new BarcodeElement
                        {
                            Id = "el_qr",
                            XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                            Symbology = BarcodeSymbology.QrCode,
                            ShowHumanReadableText = false,
                            XDimensionMm = 0.40,
                            QrErrorCorrection = QrErrorCorrectionLevel.L,
                            PrintMethod = BarcodePrintMethod.Native,
                            Segments = new List<DataSegment> { DataSegment.Fixed("LABELCRAFT-QR") }
                        },
                        new BarcodeElement
                        {
                            Id = "el_dm",
                            XMm = 30, YMm = 4, WidthMm = 18, HeightMm = 18,
                            Symbology = BarcodeSymbology.DataMatrix,
                            ShowHumanReadableText = false,
                            XDimensionMm = 0.40,
                            PrintMethod = BarcodePrintMethod.Native,
                            Segments = new List<DataSegment> { DataSegment.Fixed("1P12345") }
                        },
                        new BarcodeElement
                        {
                            Id = "el_c128",
                            XMm = 4, YMm = 28, WidthMm = 50, HeightMm = 12,
                            Symbology = BarcodeSymbology.Code128,
                            ShowHumanReadableText = true,
                            XDimensionMm = 0.35,
                            PrintMethod = BarcodePrintMethod.Native,
                            Segments = new List<DataSegment> { DataSegment.Fixed("000101") }
                        }
                    }
                };
                var nativeJob = new PrintJobContext
                {
                    Template = nativeTemplate,
                    TargetDpi = 203,
                    Rows = new[]
                    {
                        new PrintRow
                        {
                            RowIndex = 0,
                            Slots = new[]
                            {
                                new ExpandedLabelData
                                {
                                    ElementValues =
                                    {
                                        ["el_qr"] = "LABELCRAFT-QR",
                                        ["el_dm"] = "1P12345",
                                        ["el_c128"] = "000101"
                                    }
                                }
                            }
                        }
                    }
                };
                var zplText = Encoding.UTF8.GetString(zplGen.GenerateJob(nativeJob, new PrinterCapability { Dpi = 203 }));
                var expectedQrMag = SkiaLabelRenderer.MmToDots(0.40, 203); // 3
                var expectedC128Dots = SkiaLabelRenderer.MmToDots(0.35, 203); // 3
                Assert.Contains($"^BQN,2,{expectedQrMag}^FDLA,", zplText);
                Assert.Contains($"^BXN,{expectedQrMag},200^FD1P12345^FS", zplText);
                Assert.Contains($"^BY{expectedC128Dots},", zplText);

                // [NB-R2-1] 90°-rotated 1D barcode ZPL bar height must use local bar height (WidthMm=12), not canvas HeightMm=50
                var rotTemplate = new LabelTemplate
                {
                    Name = "T28-Rot90-Zpl",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 80 },
                    Elements = new List<LabelElement>
                    {
                        new BarcodeElement
                        {
                            Id = "el_c128_rot90",
                            XMm = 10, YMm = 10, WidthMm = 12, HeightMm = 50,
                            Rotation = RotationDegrees.Deg90,
                            Symbology = BarcodeSymbology.Code128,
                            ShowHumanReadableText = true,
                            XDimensionMm = 0.35,
                            PrintMethod = BarcodePrintMethod.Native,
                            Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                        }
                    }
                };
                var rotJob = new PrintJobContext
                {
                    Template = rotTemplate,
                    TargetDpi = 203,
                    Rows = backend.SubmittedJobs[0].Rows
                };
                var rotZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(rotJob, new PrinterCapability { Dpi = 203 }));
                var expectedLocalBarH = SkiaLabelRenderer.MmToDots(12.0, 203);
                Assert.Contains($"^BY{expectedC128Dots},2.5,{expectedLocalBarH}^BCR,{expectedLocalBarH},Y,N,N^FD123456^FS", rotZpl);

                // Now make CodeSetC data invalid (odd length) and verify pipeline blocks BEFORE persisting serial progress
                var invalidPath = Path.Combine(dir, "t28_invalid.albl");
                var badLoaded = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                ((BarcodeElement)badLoaded.Template.Elements[2]).Segments = new List<DataSegment> { DataSegment.Fixed("12345") };
                await repo.SaveTemplateAsync(invalidPath, badLoaded, ct: TestContext.Current.CancellationToken);

                var failRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = invalidPath,
                    PrinterName = "Zebra-T28",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1
                    }
                }, TestContext.Current.CancellationToken);
                Assert.False(failRes.Submitted);
                Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, failRes.ErrorCode);
                var afterFail = await repo.LoadAsync(invalidPath, TestContext.Current.CancellationToken);
                Assert.Equal(101, afterFail.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber); // unchanged!
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_BC_07_B2_Rotated90And270_FixedXBarcode_Bounds_Render_ResizeHandles_AndSingleUndo()
        {
            RunOnSta(() =>
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T28_B2_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var backend = new FakePrintBackend();
                    var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-T28" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 17, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        win.LoadDemoSampleTemplateForTest();
                        win.CurrentLoaded!.Template.Page.LabelWidthMm = 80;
                        win.CurrentLoaded.Template.Page.LabelHeightMm = 80;
                        win.CurrentLoaded.Template.Elements.Clear();
                        win.RefreshDesignerFromTemplateForTest();
                        Assert.True(win.IsDesignModeForTest);

                        // 1. Add 1D barcode (X=0.30, local H=12.0, W=NaturalWidth > 25)
                        RequireControl<Button>(win, "AddBarcode1DElementBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(75, 50), new CanvasSize(400, 250), isCtrlPressed: false));
                        var bc1d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        bc1d.XMm = 15;
                        bc1d.YMm = 10;
                        var origNaturalW = bc1d.WidthMm;
                        Assert.True(origNaturalW > 20.0);
                        Assert.Equal(12.0, bc1d.HeightMm, 2);

                        // Rotate 1D barcode to 90° via ElementPropertiesDialog Position page
                        var dlg1d = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 0,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });
                        RequireControl<ComboBox>(dlg1d, "DlgRotationCombo").SelectedIndex = 1; // 90 deg
                        Assert.True(dlg1d.ApplyChangesForTest());

                        Assert.Equal(RotationDegrees.Deg90, bc1d.Rotation);
                        Assert.Equal(12.0, bc1d.WidthMm, 2); // Canvas W now holds local bar height
                        Assert.Equal(origNaturalW, bc1d.HeightMm, 2); // Canvas H now holds natural symbol length
                        Assert.Equal("12", RequireControl<TextBox>(dlg1d, "DlgBarcodeHeightBox").Text);

                        // Render rotated 1D barcode -> should stay inside canvas without clipping
                        var renderer = new SkiaLabelRenderer();
                        using (var bmp = renderer.RenderLabel(win.CurrentLoaded.Template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
                        {
                            Assert.True(bmp.Width > 0 && bmp.Height > 0);
                        }

                        // Canvas drag on Right handle of 90°-rotated 1D barcode -> changes local bar height (WidthMm), keeps XDimensionMm unchanged
                        var surface = new CanvasSize(800, 800);
                        win.SelectElementForTest(0);
                        var beforeRightXDim = bc1d.XDimensionMm!.Value;
                        var beforeRightW = bc1d.WidthMm;
                        var hRight = win.CanvasInteraction.GetResizeHandleCenters(bc1d, win.CurrentLoaded.Template, surface)[ResizeHandle.Right];
                        win.CanvasInteraction.PointerDown(win.CurrentLoaded.Template, true, hRight, surface, win.UndoRedo, selectedElementIndex: 0);
                        win.CanvasInteraction.PointerMove(win.CurrentLoaded.Template, true, new CanvasPoint(hRight.X + 50, hRight.Y), surface); // +5mm
                        win.CompleteCanvasDrag();

                        Assert.Equal(beforeRightXDim, bc1d.XDimensionMm);
                        Assert.True(bc1d.WidthMm > beforeRightW + 4.0);

                        // Canvas drag on Top handle of 90°-rotated 1D barcode -> updates XDimensionMm & HeightMm, keeps bottom edge anchored!
                        var beforeTopXDim = bc1d.XDimensionMm!.Value;
                        var beforeTopY = bc1d.YMm;
                        var beforeTopH = bc1d.HeightMm;
                        var expectedBottomEdge = beforeTopY + beforeTopH;
                        var hTop = win.CanvasInteraction.GetResizeHandleCenters(bc1d, win.CurrentLoaded.Template, surface)[ResizeHandle.Top];
                        win.CanvasInteraction.PointerDown(win.CurrentLoaded.Template, true, hTop, surface, win.UndoRedo, selectedElementIndex: 0);
                        win.CanvasInteraction.PointerMove(win.CurrentLoaded.Template, true, new CanvasPoint(hTop.X, hTop.Y - 80), surface); // +8mm height upward
                        win.CompleteCanvasDrag();

                        Assert.True(bc1d.XDimensionMm!.Value > beforeTopXDim);
                        Assert.True(bc1d.HeightMm > beforeTopH);
                        Assert.Equal(expectedBottomEdge, bc1d.YMm + bc1d.HeightMm, 1);

                        // Single Ctrl+Z undo restores XDimensionMm, YMm, HeightMm
                        win.UndoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var restored1d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        Assert.Equal(beforeTopXDim, restored1d.XDimensionMm);
                        Assert.Equal(beforeTopY, restored1d.YMm, 2);
                        Assert.Equal(beforeTopH, restored1d.HeightMm, 2);

                        // 2. Add 2D rectangular DataMatrix (AutoRectangle) & rotate to 270°
                        RequireControl<Button>(win, "AddBarcode2DElementBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(225, 100), new CanvasSize(400, 250), isCtrlPressed: false));
                        var bc2d = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                        bc2d.XMm = 45;
                        bc2d.YMm = 20;
                        bc2d.DataMatrixShape = DataMatrixShapeMode.AutoRectangle;
                        bc2d.Segments = new List<DataSegment> { DataSegment.Fixed("12345") };
                        var dmMetrics = BarcodeLayoutCalculator.CalculateLayout(bc2d, "12345");
                        Assert.True(dmMetrics.NaturalWidthMm > dmMetrics.NaturalHeightMm);
                        bc2d.WidthMm = dmMetrics.NaturalWidthMm;
                        bc2d.HeightMm = dmMetrics.NaturalHeightMm;

                        var dlg2d = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 1,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });
                        RequireControl<ComboBox>(dlg2d, "DlgRotationCombo").SelectedIndex = 3; // 270 deg
                        Assert.True(dlg2d.ApplyChangesForTest());

                        Assert.Equal(RotationDegrees.Deg270, bc2d.Rotation);
                        Assert.Equal(dmMetrics.NaturalHeightMm, bc2d.WidthMm, 2);
                        Assert.Equal(dmMetrics.NaturalWidthMm, bc2d.HeightMm, 2);
                        Assert.True(bc2d.HeightMm > bc2d.WidthMm);

                        // Drag Left handle on 270°-rotated 2D rectangular barcode -> updates XDimensionMm, keeps right edge anchored
                        win.SelectElementForTest(1);
                        var beforeLeftX2d = bc2d.XDimensionMm!.Value;
                        var expectedRight2d = bc2d.XMm + bc2d.WidthMm;
                        var hLeft2d = win.CanvasInteraction.GetResizeHandleCenters(bc2d, win.CurrentLoaded.Template, surface)[ResizeHandle.Left];
                        win.CanvasInteraction.PointerDown(win.CurrentLoaded.Template, true, hLeft2d, surface, win.UndoRedo, selectedElementIndex: 1);
                        win.CanvasInteraction.PointerMove(win.CurrentLoaded.Template, true, new CanvasPoint(hLeft2d.X - 60, hLeft2d.Y), surface); // +6mm width leftward
                        win.CompleteCanvasDrag();

                        Assert.True(bc2d.XDimensionMm!.Value > beforeLeftX2d);
                        Assert.Equal(expectedRight2d, bc2d.XMm + bc2d.WidthMm, 1);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            });
        }

        [Fact]
        public void TC_BC_07_B4_CrossPageSync_QuickInspectorSync_AndQrAutoEncodingNoPollution()
        {
            RunOnSta(() =>
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T28_B4_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var backend = new FakePrintBackend();
                    var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-T28" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 17, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        win.LoadDemoSampleTemplateForTest();
                        win.CurrentLoaded!.Template.Elements.Clear();
                        win.RefreshDesignerFromTemplateForTest();
                        Assert.True(win.IsDesignModeForTest);

                        // Sub-test 1: Cross-page sync in ElementPropertiesDialog (Position page <-> Barcode page)
                        RequireControl<Button>(win, "AddBarcode1DElementBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(25, 90), new CanvasSize(400, 250), isCtrlPressed: false));
                        var bc = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        var dlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 0,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });

                        // Change H on Position page from 12 -> 18
                        RequireControl<TextBox>(dlg, "DlgHBox").Text = "18";
                        Assert.True(dlg.ApplyChangesForTest());
                        Assert.Equal(18.0, bc.HeightMm, 2);
                        Assert.Equal("18", RequireControl<TextBox>(dlg, "DlgBarcodeHeightBox").Text);

                        // Now commit on Barcode page -> must NOT roll back height to 12!
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(18.0, bc.HeightMm, 2);

                        // Change W on Position page to larger width -> reverse-calculates XDimensionMm and updates Barcode page X box
                        var oldXDim = bc.XDimensionMm!.Value;
                        RequireControl<TextBox>(dlg, "DlgWBox").Text = (bc.WidthMm + 15.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        Assert.True(dlg.ApplyChangesForTest());
                        Assert.True(bc.XDimensionMm!.Value > oldXDim);
                        Assert.Equal(bc.XDimensionMm.Value.ToString("0.00##", System.Globalization.CultureInfo.InvariantCulture), RequireControl<TextBox>(dlg, "DlgBarcodeXDimBox").Text);

                        // Sub-test 2: MainWindow right-hand quick inspector sync (1D -> 2D switch + W edit)
                        win.SelectElementForTest(0);
                        bc.XDimensionMm = BarcodeLayoutCalculator.Default1DXDimensionMm;
                        bc.ShowHumanReadableText = true;
                        win.SelectElementForTest(0);

                        var symCombo = RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo");
                        symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.QrCode);
                        Assert.True(win.CommitInspectorChangesForTest());

                        Assert.Equal(BarcodeSymbology.QrCode, bc.Symbology);
                        Assert.False(bc.ShowHumanReadableText);
                        Assert.Equal(BarcodeLayoutCalculator.Default2DXDimensionMm, bc.XDimensionMm);
                        Assert.Equal(bc.WidthMm, bc.HeightMm, 2);

                        // Edit PropWBox in right-hand inspector -> back-calculates XDimensionMm & keeps 2D square
                        var qrOldX = bc.XDimensionMm!.Value;
                        RequireControl<TextBox>(win, "PropWBox").Text = (bc.WidthMm + 8.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        Assert.True(win.CommitInspectorChangesForTest());
                        Assert.True(bc.XDimensionMm!.Value > qrOldX);
                        Assert.Equal(bc.WidthMm, bc.HeightMm, 2);

                        // Sub-test 3: QR StartMode Binary(ISO-8859-1) -> Kanji -> Auto must not pollute Auto UTF-8 encoding
                        bc.Segments = new List<DataSegment> { DataSegment.Fixed("中文测试123") };
                        var qrDlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 0,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });

                        var modeCombo = RequireControl<ComboBox>(qrDlg, "DlgQrStartModeCombo");
                        var encCombo = RequireControl<ComboBox>(qrDlg, "DlgQrEncodingCombo");

                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        encCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Iso8859_1);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bc.TextEncoding);

                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Kanji);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bc.TextEncoding); // Stored Binary preference not overwritten

                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Auto);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.False(encCombo.IsEnabled);
                        var displayedEnc = Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem);
                        Assert.Equal(BarcodeTextEncoding.Utf8, displayedEnc.Value);

                        // Encoding Simplified Chinese under Auto mode must succeed!
                        var enc = new ZXingBarcodeEncoder();
                        var matrix = enc.Encode(bc, "中文测试123");
                        Assert.True(matrix.ModulesWidth > 0);

                        // [R2-B1] Path A: Binary(Iso8859_1) -> Kanji -> Auto -> switch BACK to Binary
                        // Must preserve stored Iso8859_1 instead of being overwritten by Auto's Utf8 display value
                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bc.TextEncoding);
                        Assert.True(encCombo.IsEnabled);
                        var restoredEnc = Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, restoredEnc.Value);

                        // Then changing encoding while already in Binary mode must update normally to Gb2312
                        encCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Gb2312);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bc.TextEncoding);

                        // [R2-B1] Path B: Fresh default QR (Auto, Utf8) -> Kanji (displays ShiftJis) -> Binary
                        // Must keep Utf8 (never polluted by ShiftJis) and encode "中文测试123" cleanly
                        var freshQr = new BarcodeElement
                        {
                            Id = "el_qr_fresh",
                            XMm = 5, YMm = 5, WidthMm = 18, HeightMm = 18,
                            Symbology = BarcodeSymbology.QrCode,
                            ShowHumanReadableText = false,
                            XDimensionMm = 0.40,
                            QrStartMode = QrStartMode.Auto,
                            TextEncoding = BarcodeTextEncoding.Utf8,
                            Segments = new List<DataSegment> { DataSegment.Fixed("中文测试123") }
                        };
                        win.CurrentLoaded.Template.Elements.Add(freshQr);
                        var freshQrDlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: win.CurrentLoaded.Template.Elements.Count - 1,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });

                        var freshModeCombo = RequireControl<ComboBox>(freshQrDlg, "DlgQrStartModeCombo");
                        var freshEncCombo = RequireControl<ComboBox>(freshQrDlg, "DlgQrEncodingCombo");

                        freshModeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Kanji);
                        Assert.True(freshQrDlg.CommitBarcodeDetailsForTest());
                        Assert.False(freshEncCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, Assert.IsType<BarcodeTextEncodingOptionItem>(freshEncCombo.SelectedItem).Value);

                        freshModeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(freshQrDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Utf8, freshQr.TextEncoding);
                        Assert.True(freshEncCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeTextEncodingOptionItem>(freshEncCombo.SelectedItem).Value);

                        var utf8Matrix = enc.Encode(freshQr, "中文测试123");
                        Assert.True(utf8Matrix.ModulesWidth > 0);
                        var decodedText = DecodeQrMatrix(utf8Matrix);
                        Assert.Equal("中文测试123", decodedText);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            });
        }

        [Fact]
        public void TC_BT2_BT3_BT4_ElementPropertiesDialog_BartenderUiAlignment_And_Gs1ParenthesesDefault()
        {
            RunOnSta(() =>
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BT234_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var backend = new FakePrintBackend();
                    var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-T28" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 17, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        win.LoadDemoSampleTemplateForTest();
                        win.CurrentLoaded!.Template.Elements.Clear();
                        win.RefreshDesignerFromTemplateForTest();
                        Assert.True(win.IsDesignModeForTest);

                        // Add 2D barcode (X=0.40)
                        RequireControl<Button>(win, "AddBarcode2DElementBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(280, 70), new CanvasSize(400, 250), isCtrlPressed: false));
                        var bc = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);

                        var dlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 0,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });

                        // [BT-2] Spin buttons have Padding=0 and Width>=28
                        var incBtn = RequireControl<Button>(dlg, "DlgBarcodeXDimIncBtn");
                        var decBtn = RequireControl<Button>(dlg, "DlgBarcodeXDimDecBtn");
                        Assert.Equal(new Thickness(0), incBtn.Padding);
                        Assert.Equal(new Thickness(0), decBtn.Padding);
                        Assert.True(incBtn.Width >= 28);
                        Assert.True(decBtn.Width >= 28);

                        // [BT-3] Window Height=630, MinHeight=500; X-dim formatted as "0.40"; 2D Height box empty; QR Model="2"
                        Assert.Equal(630, dlg.Height);
                        Assert.Equal(500, dlg.MinHeight);
                        Assert.Equal("0.40", RequireControl<TextBox>(dlg, "DlgBarcodeXDimBox").Text);
                        Assert.Equal(string.Empty, RequireControl<TextBox>(dlg, "DlgBarcodeHeightBox").Text);

                        var qrModelCombo = RequireControl<ComboBox>(dlg, "DlgQrModelCombo");
                        Assert.Equal("2", Assert.IsType<ComboBoxItem>(qrModelCombo.SelectedItem).Content);

                        // [BT-4] Switching into GS1 DataMatrix via ElementPropertiesDialog defaults HriGs1Parentheses = true
                        bc.HriGs1Parentheses = false;
                        var symCombo = RequireControl<ComboBox>(dlg, "DlgSymbologyCombo");
                        symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Gs1DataMatrix);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.True(bc.HriGs1Parentheses);
                        Assert.True(RequireControl<CheckBox>(dlg, "DlgHriGs1ParenCheck").IsChecked == true);

                        // Unchecking HriGs1Parentheses while staying on GS1 DataMatrix persists false
                        RequireControl<CheckBox>(dlg, "DlgHriGs1ParenCheck").IsChecked = false;
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.False(bc.HriGs1Parentheses);

                        // Switching into GS1-128 via MainWindow quick inspector also defaults HriGs1Parentheses = true
                        win.SelectElementForTest(0);
                        var quickSymCombo = RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo");
                        quickSymCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Gs1_128);
                        Assert.True(win.CommitInspectorChangesForTest());
                        Assert.Equal(BarcodeSymbology.Gs1_128, bc.Symbology);
                        Assert.True(bc.HriGs1Parentheses);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            });
        }

        [Fact]
        public void TC_BC_09_New2DBarcodes_DefaultIso8859_1_And_PreserveExplicitUserSelection()
        {
            RunOnSta(() =>
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC09_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var backend = new FakePrintBackend();
                    var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-T28RC1" },
                        clock: new FixedClock(new DateTime(2026, 12, 15, 10, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        win.LoadDemoSampleTemplateForTest();
                        win.CurrentLoaded!.Template.Elements.Clear();
                        win.RefreshDesignerFromTemplateForTest();
                        Assert.True(win.IsDesignModeForTest);

                        // 1. Newly created 1D barcode keeps Utf8 default; toolbar 2D button (DataMatrix) defaults to Iso8859_1
                        RequireControl<Button>(win, "AddBarcode1DElementBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(25, 90), new CanvasSize(400, 250), isCtrlPressed: false));
                        var bc1D = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[0]);
                        Assert.Equal(BarcodeTextEncoding.Utf8, bc1D.TextEncoding);

                        RequireControl<Button>(win, "AddBarcode2DElementBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(280, 70), new CanvasSize(400, 250), isCtrlPressed: false));
                        var bcDmBtn = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                        Assert.Equal(BarcodeSymbology.DataMatrix, bcDmBtn.Symbology);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcDmBtn.TextEncoding);

                        // 2. All 4 supported 2D symbologies created new default to Iso8859_1
                        var bcQr = win.AddBarcodeElementForTest(BarcodeSymbology.QrCode)!;
                        var bcDm = win.AddBarcodeElementForTest(BarcodeSymbology.DataMatrix)!;
                        var bcGs1Dm = win.AddBarcodeElementForTest(BarcodeSymbology.Gs1DataMatrix)!;
                        var bcPdf = win.AddBarcodeElementForTest(BarcodeSymbology.Pdf417)!;

                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcQr.TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcDm.TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcGs1Dm.TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcPdf.TextEncoding);

                        // 3. Check dialog display for each 2D symbology (QR switched to Binary shows Iso8859_1)
                        var qrIdx = win.CurrentLoaded.Template.Elements.IndexOf(bcQr);
                        var qrDlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: qrIdx,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });
                        var qrModeCombo = RequireControl<ComboBox>(qrDlg, "DlgQrStartModeCombo");
                        var qrEncCombo = RequireControl<ComboBox>(qrDlg, "DlgQrEncodingCombo");
                        qrModeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.True(qrEncCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(qrEncCombo.SelectedItem).Value);

                        // Explicitly set UTF-8 on QR (Binary)
                        qrEncCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Utf8);
                        Assert.True(qrDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Utf8, bcQr.TextEncoding);

                        // Check Data Matrix shows Iso8859_1, then explicitly choose GB2312
                        var dmIdx = win.CurrentLoaded.Template.Elements.IndexOf(bcDm);
                        var dmDlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: dmIdx,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });
                        var dmEncCombo = RequireControl<ComboBox>(dmDlg, "DlgDmEncodingCombo");
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(dmEncCombo.SelectedItem).Value);
                        dmEncCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Gb2312);
                        Assert.True(dmDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bcDm.TextEncoding);

                        // Check GS1 DataMatrix shows Iso8859_1, then explicitly choose ShiftJis
                        var gs1Idx = win.CurrentLoaded.Template.Elements.IndexOf(bcGs1Dm);
                        var gs1Dlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: gs1Idx,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });
                        var gs1EncCombo = RequireControl<ComboBox>(gs1Dlg, "DlgDmEncodingCombo");
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(gs1EncCombo.SelectedItem).Value);
                        gs1EncCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.ShiftJis);
                        Assert.True(gs1Dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, bcGs1Dm.TextEncoding);

                        // Check PDF417 shows Iso8859_1, then explicitly choose Utf8
                        var pdfIdx = win.CurrentLoaded.Template.Elements.IndexOf(bcPdf);
                        var pdfDlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: pdfIdx,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });
                        var pdfEncCombo = RequireControl<ComboBox>(pdfDlg, "DlgPdf417EncodingCombo");
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(pdfEncCombo.SelectedItem).Value);
                        pdfEncCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Utf8);
                        Assert.True(pdfDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Utf8, bcPdf.TextEncoding);

                        // 4. Duplicate objects -> preserve explicit encodings (never overwritten by Iso8859_1)
                        var dupIndices = CanvasSnapAndEditService.DuplicateSelectedElements(
                            win.CurrentLoaded.Template,
                            new[] { qrIdx, dmIdx, gs1Idx, pdfIdx });
                        Assert.Equal(4, dupIndices.Count);
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[dupIndices[0]]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Gb2312, Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[dupIndices[1]]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[dupIndices[2]]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[dupIndices[3]]).TextEncoding);

                        // 5. Switch symbologies on existing objects -> explicit encodings must NOT be overwritten
                        var dmSymCombo = RequireControl<ComboBox>(dmDlg, "DlgSymbologyCombo");
                        dmSymCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Pdf417);
                        Assert.True(dmDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bcDm.TextEncoding);
                        dmSymCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.QrCode);
                        Assert.True(dmDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bcDm.TextEncoding);
                        dmSymCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.DataMatrix);
                        Assert.True(dmDlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bcDm.TextEncoding);

                        // Switching via MainWindow quick inspector also preserves explicit encoding
                        win.RefreshDesignerFromTemplateForTest();
                        win.SelectElementForTest(gs1Idx);
                        var quickSymCombo = RequireControl<ComboBox>(win, "PropBarcodeSymbologyCombo");
                        quickSymCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Pdf417);
                        Assert.True(win.CommitInspectorChangesForTest());
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, bcGs1Dm.TextEncoding);

                        // 6. Save and reopen .albl -> all default and explicit encodings preserved
                        var repo = new AlblTemplateRepository();
                        var alblPath = Path.Combine(dir, "tc_bc_09.albl");
                        repo.SaveTemplateAsync(alblPath, win.CurrentLoaded).GetAwaiter().GetResult();
                        var reopened = repo.LoadAsync(alblPath).GetAwaiter().GetResult();

                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeElement>(reopened.Template.Elements[0]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeElement>(reopened.Template.Elements[1]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeElement>(reopened.Template.Elements[qrIdx]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Gb2312, Assert.IsType<BarcodeElement>(reopened.Template.Elements[dmIdx]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, Assert.IsType<BarcodeElement>(reopened.Template.Elements[gs1Idx]).TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeElement>(reopened.Template.Elements[pdfIdx]).TextEncoding);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            });
        }

        [Fact]
        public void TC_BC_11_NewQrCode_StartMode_And_EncodingLinkage_UiAndEncoding()
        {
            RunOnSta(() =>
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC11_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var backend = new FakePrintBackend();
                    var cfg = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var win = new MainWindow(
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-T28RC1" },
                        clock: new FixedClock(new DateTime(2026, 12, 15, 10, 5, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        win.LoadDemoSampleTemplateForTest();
                        win.CurrentLoaded!.Template.Elements.Clear();
                        win.RefreshDesignerFromTemplateForTest();

                        var bcQr = win.AddBarcodeElementForTest(BarcodeSymbology.QrCode)!;
                        Assert.Equal(QrStartMode.Auto, bcQr.QrStartMode);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcQr.TextEncoding);

                        var dlg = new ElementPropertiesDialog(
                            win.CurrentLoaded.Template,
                            elementIndex: 0,
                            fontChecker: new SkiaFontChecker(),
                            onBeforeMutate: () => win.UndoRedo.PushSnapshot(win.CurrentLoaded.Template),
                            onMutated: () => { });

                        var modeCombo = RequireControl<ComboBox>(dlg, "DlgQrStartModeCombo");
                        var encCombo = RequireControl<ComboBox>(dlg, "DlgQrEncodingCombo");
                        var encoder = new ZXingBarcodeEncoder();

                        // Auto mode: displays UTF-8 (disabled), stored TextEncoding remains Iso8859_1, encodes Chinese via UTF-8
                        Assert.False(encCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcQr.TextEncoding);
                        var autoZhMatrix = encoder.Encode(bcQr, "中文自动模式123");
                        Assert.Equal("中文自动模式123", DecodeQrMatrix(autoZhMatrix));

                        // Numeric mode: displays ISO-8859-1 (disabled)
                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Numeric);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.False(encCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);

                        // Alphanumeric mode: displays ISO-8859-1 (disabled)
                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Alphanumeric);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.False(encCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);

                        // Kanji mode: displays SHIFT-JIS (disabled)
                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Kanji);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.False(encCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);

                        // Binary mode: restores default stored Iso8859_1 (enabled); Chinese must throw BarcodeDataInvalid (no replacement)
                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.True(encCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);
                        Assert.Equal(BarcodeTextEncoding.Iso8859_1, bcQr.TextEncoding);

                        var ex = Assert.Throws<LabelCraftException>(() => encoder.Encode(bcQr, "中文二进制拦截"));
                        Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, ex.ErrorCode);

                        // Binary explicitly selects GB2312 -> cycle through Auto/Numeric/Kanji -> back to Binary restores GB2312
                        encCombo.SelectedItem = ElementPropertyService.BarcodeTextEncodingOptions.First(o => o.Value == BarcodeTextEncoding.Gb2312);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bcQr.TextEncoding);

                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Auto);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);

                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Kanji);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.Equal(BarcodeTextEncoding.ShiftJis, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);

                        modeCombo.SelectedItem = ElementPropertyService.QrStartModeOptions.First(o => o.Value == QrStartMode.Binary);
                        Assert.True(dlg.CommitBarcodeDetailsForTest());
                        Assert.True(encCombo.IsEnabled);
                        Assert.Equal(BarcodeTextEncoding.Gb2312, bcQr.TextEncoding);
                        Assert.Equal(BarcodeTextEncoding.Gb2312, Assert.IsType<BarcodeTextEncodingOptionItem>(encCombo.SelectedItem).Value);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            });
        }

        [Fact]
        public async Task TC_BC_12_DesktopAndSdkPipeline_DefaultIso8859_1_InterceptAndUtf8Success_Net10()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC12_Net10_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var clock = new FixedClock(new DateTime(2026, 12, 15, 10, 10, 0));
                var logger = new FakeLogger();

                var symbologies = new[]
                {
                    (Symbology: BarcodeSymbology.QrCode, QrMode: QrStartMode.Binary, ValidAscii: "QR-ASCII-01", ValidLatin: "CAFÉ-01", Chinese: "中文QR"),
                    (Symbology: BarcodeSymbology.DataMatrix, QrMode: QrStartMode.Auto, ValidAscii: "DM-ASCII-01", ValidLatin: "CAFÉ-02", Chinese: "中文DM"),
                    (Symbology: BarcodeSymbology.Gs1DataMatrix, QrMode: QrStartMode.Auto, ValidAscii: "(01)09501101530003(10)ABC1", ValidLatin: "(01)09501101530003(10)CAFÉ", Chinese: "(01)09501101530003(10)中文"),
                    (Symbology: BarcodeSymbology.Pdf417, QrMode: QrStartMode.Auto, ValidAscii: "PDF-ASCII-01", ValidLatin: "CAFÉ-04", Chinese: "中文PDF")
                };

                foreach (var tc in symbologies)
                {
                    var tplPath = Path.Combine(dir, $"bc12_{tc.Symbology}.albl");
                    var bc = BarcodeElement.CreateNew(tc.Symbology);
                    bc.Id = $"bc_{tc.Symbology}";
                    bc.XMm = 4;
                    bc.YMm = 4;
                    bc.WidthMm = 60;
                    bc.HeightMm = 35;
                    bc.XDimensionMm = BarcodeLayoutCalculator.Default2DXDimensionMm;
                    bc.QrStartMode = tc.QrMode;
                    bc.Segments = new List<DataSegment> { DataSegment.Field("f_val") };

                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = $"BC12_{tc.Symbology}",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_val", DisplayName = "Val", SourceType = FieldSourceType.ManualInput, SdkFieldName = "Val", DefaultValue = tc.ValidAscii },
                                new TemplateField { Id = "f_sn", DisplayName = "SN", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "S", DigitLength = 4, InitialStart = 1 } }
                            },
                            Elements = new List<LabelElement>
                            {
                                bc,
                                new TextElement
                                {
                                    Id = "txt_sn",
                                    XMm = 4, YMm = 42, WidthMm = 40, HeightMm = 6,
                                    FontFamily = "Arial", FontSizePt = 8,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 10,
                        RulePrefixSnapshot = "S",
                        RuleSuffixSnapshot = string.Empty,
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                    var backend = new FakePrintBackend();
                    var pipeline = new PrintPipeline(repo, new CrossProcessTemplateLockProvider(), backend: backend, clock: clock, logger: logger);

                    // 1. Default ISO-8859-1 with Chinese -> intercepted BEFORE serial progress persistence & queue submission
                    var badDesktopRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-T28RC1",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SerialIncrement,
                            SerialCount = 2,
                            CopiesPerSerial = 1,
                            ResolvedManualInputs = new Dictionary<string, string> { ["f_val"] = tc.Chinese }
                        }
                    }, TestContext.Current.CancellationToken);
                    Assert.False(badDesktopRes.Submitted);
                    Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, badDesktopRes.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    var afterFail = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                    Assert.Equal(10, afterFail.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // SDK (net10.0) with Chinese under default ISO-8859-1 -> intercepted
                    var badSdkRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-T28RC1",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SdkFixedSerial,
                            FixedQuantity = 1
                        },
                        SdkFieldValues = new Dictionary<string, string> { ["Val"] = tc.Chinese }
                    }, TestContext.Current.CancellationToken);
                    Assert.False(badSdkRes.Submitted);
                    Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, badSdkRes.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);

                    // 2. Default ISO-8859-1 with extended Latin -> succeeds on both Desktop & SDK (net10.0)
                    var okLatinDesk = await pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-T28RC1",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.FixedContent,
                            FixedQuantity = 1,
                            ResolvedManualInputs = new Dictionary<string, string> { ["f_val"] = tc.ValidLatin }
                        }
                    }, TestContext.Current.CancellationToken);
                    Assert.True(okLatinDesk.Submitted, $"Desktop Latin failed for {tc.Symbology}: {okLatinDesk.ErrorCode} {okLatinDesk.ErrorMessage}");

                    var okLatinSdk = await pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-T28RC1",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SdkFixedSerial,
                            FixedQuantity = 1
                        },
                        SdkFieldValues = new Dictionary<string, string> { ["Val"] = tc.ValidLatin }
                    }, TestContext.Current.CancellationToken);
                    Assert.True(okLatinSdk.Submitted, $"SDK Latin failed for {tc.Symbology}: {okLatinSdk.ErrorCode} {okLatinSdk.ErrorMessage}");

                    // 3. Explicit UTF-8 with Chinese -> succeeds on both Desktop & SDK (net10.0)
                    bc.TextEncoding = BarcodeTextEncoding.Utf8;
                    await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                    var okUtf8Desk = await pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-T28RC1",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.FixedContent,
                            FixedQuantity = 1,
                            ResolvedManualInputs = new Dictionary<string, string> { ["f_val"] = tc.Chinese }
                        }
                    }, TestContext.Current.CancellationToken);
                    Assert.True(okUtf8Desk.Submitted, $"Desktop UTF-8 Chinese failed for {tc.Symbology}: {okUtf8Desk.ErrorCode} {okUtf8Desk.ErrorMessage}");

                    var okUtf8Sdk = await pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-T28RC1",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SdkFixedSerial,
                            FixedQuantity = 1
                        },
                        SdkFieldValues = new Dictionary<string, string> { ["Val"] = tc.Chinese }
                    }, TestContext.Current.CancellationToken);
                    Assert.True(okUtf8Sdk.Submitted, $"SDK UTF-8 Chinese failed for {tc.Symbology}: {okUtf8Sdk.ErrorCode} {okUtf8Sdk.ErrorMessage}");
                }
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
