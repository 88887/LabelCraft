using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class PageSetupLayoutAndRulerTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var t = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (captured != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        [Fact]
        public void TC_UI_41_ForwardAndReverseCalculation_RoundTripsAndPreservesSingleColumnGap()
        {
            // Multi-column with non-zero margins and gap
            var (paperW, paperH) = PageSetupService.ComputePaperSizeFromTemplate(
                labelWidthMm: 40.0,
                labelHeightMm: 30.0,
                columns: 2,
                columnGapMm: 2.0,
                marginLeftMm: 1.5,
                marginRightMm: 1.5,
                marginTopMm: 1.0,
                marginBottomMm: 1.0);

            Assert.Equal(85.0, paperW, 6); // 1.5 + 2*40 + 2 + 1.5
            Assert.Equal(32.0, paperH, 6); // 1 + 30 + 1

            Assert.True(PageSetupService.TryComputeTemplateSizeFromPaper(
                paperW, paperH, 2, 2.0, 1.5, 1.5, 1.0, 1.0,
                out var revW, out var revH, out var err));
            Assert.Null(err);
            Assert.Equal(40.0, revW, 6);
            Assert.Equal(30.0, revH, 6);

            // Single column ignores columnGapMm in paper width, but preserves ColumnGapMm and RowGapMm
            var singleRes = PageSetupService.ValidateAndParseWithMode(
                manualTemplateSize: false,
                labelWidthText: null,
                labelHeightText: null,
                paperWidthText: "82",
                paperHeightText: "53",
                columnsText: "1",
                columnGapText: "3.5",
                rowGapText: "2.0",
                offsetXText: "0",
                offsetYText: "0",
                marginLeftText: "1",
                marginRightText: "1",
                marginTopText: "1.5",
                marginBottomText: "1.5");

            Assert.True(singleRes.IsValid);
            Assert.NotNull(singleRes.Page);
            Assert.Equal(80.0, singleRes.Page!.LabelWidthMm, 6);
            Assert.Equal(50.0, singleRes.Page.LabelHeightMm, 6);
            Assert.Equal(3.5, singleRes.Page.ColumnGapMm, 6);
            Assert.Equal(2.0, singleRes.Page.RowGapMm, 6);
            Assert.Equal(53.0, singleRes.Page.TotalPaperHeightMm, 6); // RowGap not counted in single-row paper height

            // Restoring Columns=2 in UI re-enables ColGapBox with preserved value
            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    singleRes.Page,
                    new PrintOffset(),
                    "single_col.albl",
                    suppressModalDialogs: true);

                Assert.False(dlg.ColGapBox.IsEnabled);
                Assert.Equal("3.5", dlg.ColGapBox.Text);
                Assert.Contains("单列禁用", dlg.ColGapLabelText.Text);

                dlg.ColumnsBox.Text = "2";
                Assert.True(dlg.ColGapBox.IsEnabled);
                Assert.Equal("3.5", dlg.ColGapBox.Text);
                Assert.Equal("165.5", dlg.PaperWidthBox.Text); // 1 + 80*2 + 3.5 + 1
            });
        }

        [Fact]
        public void TC_UI_42_InvalidReversePaperAndNonFiniteValues_AreRejectedAndPreserveUserInput()
        {
            // Paper too narrow for margins + column gap (reverse label width <= 0)
            var narrow = PageSetupService.ValidateAndParseWithMode(
                manualTemplateSize: false,
                labelWidthText: null,
                labelHeightText: null,
                paperWidthText: "5",
                paperHeightText: "50",
                columnsText: "2",
                columnGapText: "3",
                rowGapText: "0",
                offsetXText: "0",
                offsetYText: "0",
                marginLeftText: "1",
                marginRightText: "1",
                marginTopText: "0",
                marginBottomText: "0");
            Assert.False(narrow.IsValid);
            Assert.Contains("不足", narrow.ErrorMessage);

            // Paper height too short for top+bottom margins
            var shortH = PageSetupService.ValidateAndParseWithMode(
                manualTemplateSize: false,
                labelWidthText: null,
                labelHeightText: null,
                paperWidthText: "80",
                paperHeightText: "4",
                columnsText: "1",
                columnGapText: "0",
                rowGapText: "0",
                offsetXText: "0",
                offsetYText: "0",
                marginLeftText: "0",
                marginRightText: "0",
                marginTopText: "2",
                marginBottomText: "2");
            Assert.False(shortH.IsValid);
            Assert.Contains("不足", shortH.ErrorMessage);

            // Non-numeric, NaN/Infinity, and sub-rounding positive residual (rounds to 0 at 6 decimals)
            Assert.False(PageSetupService.TryComputeTemplateSizeFromPaper(double.NaN, 50, 1, 0, 0, 0, 0, 0, out _, out _, out _));
            Assert.False(PageSetupService.TryComputeTemplateSizeFromPaper(double.PositiveInfinity, 50, 1, 0, 0, 0, 0, 0, out _, out _, out _));
            Assert.False(PageSetupService.TryComputeTemplateSizeFromPaper(4.0000004, 50, 1, 0, 2, 2, 0, 0, out var zeroRoundedW, out _, out var zeroRoundedWErr));
            Assert.Equal(0, zeroRoundedW);
            Assert.Contains("不足", zeroRoundedWErr);
            Assert.False(PageSetupService.TryComputeTemplateSizeFromPaper(80, 4.0000004, 1, 0, 0, 0, 2, 2, out _, out var zeroRoundedH, out var zeroRoundedHErr));
            Assert.Equal(0, zeroRoundedH);
            Assert.Contains("不足", zeroRoundedHErr);

            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 2, MarginRightMm = 2 },
                    new PrintOffset(),
                    "invalid_rev.albl",
                    suppressModalDialogs: true);

                dlg.ManualTemplateSizeCheck.IsChecked = false;
                dlg.PaperWidthBox.Text = "3"; // less than L(2)+R(2)=4
                Assert.False(dlg.TryCommitChangesForTest());
                Assert.Equal("3", dlg.PaperWidthBox.Text); // user input preserved
                Assert.Contains("不足", dlg.ValidationErrorMessage);

                dlg.PaperWidthBox.Text = "abc";
                Assert.False(dlg.TryCommitChangesForTest());
                Assert.Equal("abc", dlg.PaperWidthBox.Text);
            });
        }

        [Fact]
        public void TC_UI_43_SymmetricMarginsSwitch_LinksAndPreservesAsymmetricLoadedTemplates()
        {
            RunOnSta(() =>
            {
                // Symmetric loaded template -> checkbox defaults to checked, bottom/right read-only and linked
                var symDlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 1, MarginRightMm = 1, MarginTopMm = 1.5, MarginBottomMm = 1.5 },
                    new PrintOffset(),
                    "sym.albl",
                    suppressModalDialogs: true);

                Assert.True(symDlg.SymmetricMarginsCheck.IsChecked);
                Assert.True(symDlg.MarginBottomBox.IsReadOnly);
                Assert.True(symDlg.MarginRightBox.IsReadOnly);

                symDlg.MarginTopBox.Text = "2.5";
                Assert.Equal("2.5", symDlg.MarginBottomBox.Text);
                symDlg.MarginLeftBox.Text = "2";
                Assert.Equal("2", symDlg.MarginRightBox.Text);

                // Uncheck -> independent editing enabled
                symDlg.SymmetricMarginsCheck.IsChecked = false;
                Assert.False(symDlg.MarginBottomBox.IsReadOnly);
                Assert.False(symDlg.MarginRightBox.IsReadOnly);
                symDlg.MarginRightBox.Text = "3";
                Assert.Equal("2", symDlg.MarginLeftBox.Text);
                Assert.Equal("3", symDlg.MarginRightBox.Text);

                // Loading an asymmetric template auto-unchecks symmetric toggle without mutating values
                var asymDlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 1, MarginRightMm = 2.5, MarginTopMm = 1, MarginBottomMm = 3 },
                    new PrintOffset(),
                    "asym.albl",
                    suppressModalDialogs: true);

                Assert.False(asymDlg.SymmetricMarginsCheck.IsChecked);
                Assert.Equal("1", asymDlg.MarginLeftBox.Text);
                Assert.Equal("2.5", asymDlg.MarginRightBox.Text);
                Assert.Equal("1", asymDlg.MarginTopBox.Text);
                Assert.Equal("3", asymDlg.MarginBottomBox.Text);

                // User explicitly re-enables symmetric -> bottom=top, right=left
                asymDlg.SymmetricMarginsCheck.IsChecked = true;
                Assert.Equal("1", asymDlg.MarginBottomBox.Text);
                Assert.Equal("1", asymDlg.MarginRightBox.Text);
            });
        }

        [Fact]
        public void TC_UI_44_FocusRuler_RendersForAllDimensionMarginGapAndOffsetTargetsIncludingZeroAndNegative()
        {
            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    new PageSetup
                    {
                        LabelWidthMm = 80,
                        LabelHeightMm = 50,
                        Columns = 2,
                        ColumnGapMm = 2,
                        RowGapMm = 1.5,
                        MarginLeftMm = 0, // zero margin must still render visible ruler
                        MarginRightMm = 0,
                        MarginTopMm = 1.5,
                        MarginBottomMm = 1.5
                    },
                    new PrintOffset { OffsetXMm = -0.5, OffsetYMm = 0.8 },
                    "ruler.albl",
                    suppressModalDialogs: true);

                Assert.Equal("162 × 53 mm", dlg.PaperSizeSummaryText.Text);
                Assert.Equal("80 × 50 mm", dlg.TemplateSizeSummaryText.Text);

                var targets = new[]
                {
                    (PageSetupFocusTarget.MarginLeft, "左 0 mm"),
                    (PageSetupFocusTarget.MarginRight, "右 0 mm"),
                    (PageSetupFocusTarget.MarginTop, "上 1.5 mm"),
                    (PageSetupFocusTarget.MarginBottom, "下 1.5 mm"),
                    (PageSetupFocusTarget.ColumnGap, "列间距 2 mm"),
                    (PageSetupFocusTarget.RowGap, "行间距 1.5 mm"),
                    (PageSetupFocusTarget.LabelWidth, "模板宽 80 mm"),
                    (PageSetupFocusTarget.LabelHeight, "模板高 50 mm"),
                    (PageSetupFocusTarget.PaperWidth, "纸张宽 162 mm"),
                    (PageSetupFocusTarget.PaperHeight, "纸张高 53 mm"),
                    (PageSetupFocusTarget.OffsetX, "偏移 X -0.5 mm"),
                    (PageSetupFocusTarget.OffsetY, "偏移 Y +0.8 mm")
                };

                foreach (var (target, expectedBadge) in targets)
                {
                    dlg.SetFocusTargetForTest(target);
                    Assert.NotNull(dlg.LastRulerDescriptor);
                    Assert.Equal(target, dlg.LastRulerDescriptor!.Target);
                    Assert.Equal(expectedBadge, dlg.LastRulerDescriptor.LabelText);

                    var rulerElements = dlg.SchematicCanvas.Children
                        .OfType<FrameworkElement>()
                        .Where(e => string.Equals(e.Tag as string, "FocusRuler", StringComparison.Ordinal))
                        .ToList();
                    Assert.NotEmpty(rulerElements);
                }
            });
        }

        [Fact]
        public void TC_UI_45_ModeSwitchingContinuousEditingAndPresetApplication_HasNoDriftOrRecursion()
        {
            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 2, ColumnGapMm = 2, MarginLeftMm = 1, MarginRightMm = 1, MarginTopMm = 1.5, MarginBottomMm = 1.5 },
                    new PrintOffset(),
                    "mode_switch.albl",
                    suppressModalDialogs: true);

                // Toggle manual <-> reverse repeatedly
                for (var i = 0; i < 6; i++)
                {
                    dlg.ManualTemplateSizeCheck.IsChecked = false;
                    dlg.ManualTemplateSizeCheck.IsChecked = true;
                }

                Assert.Equal("80", dlg.WidthBox.Text);
                Assert.Equal("50", dlg.HeightBox.Text);
                Assert.Equal("164", dlg.PaperWidthBox.Text);
                Assert.Equal("53", dlg.PaperHeightBox.Text);

                // Reverse mode edit paper width -> recomputes label width cleanly
                dlg.ManualTemplateSizeCheck.IsChecked = false;
                dlg.PaperWidthBox.Text = "104"; // (104 - 1 - 1 - 2) / 2 = 50
                Assert.Equal("50", dlg.WidthBox.Text);
                Assert.True(dlg.TryCommitChangesForTest());
                Assert.Equal(50.0, dlg.ResultPage.LabelWidthMm, 6);
            });
        }

        [Fact]
        public void TC_UI_46_CustomMediaPresets_PersistReloadDeleteValidateAndDoNotBumpTemplateSchema()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T220_Presets_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var cfgPath = Path.Combine(tempDir, "config.json");
                var cfgService = new LocalAppConfigService(cfgPath);

                // Built-in preset cannot be deleted or shadowed
                Assert.Throws<LabelCraftException>(() => cfgService.DeleteCustomMediaPreset("80×50"));
                Assert.Throws<LabelCraftException>(() => cfgService.SaveCustomMediaPreset(new LabelMediaPreset { Name = "80×50", LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 }));
                Assert.Throws<LabelCraftException>(() => cfgService.SaveCustomMediaPreset(new LabelMediaPreset { Name = "   ", LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 }));

                RunOnSta(() =>
                {
                    var dlg = new PageSetupDialog(
                        new PageSetup { LabelWidthMm = 40, LabelHeightMm = 30, Columns = 2, ColumnGapMm = 2, RowGapMm = 2 },
                        new PrintOffset(),
                        "preset.albl",
                        suppressModalDialogs: true,
                        configService: cfgService);

                    // Save custom preset
                    Assert.True(dlg.TrySaveCustomPresetForTest("产线双排40x30"));
                    // Duplicate name rejected
                    Assert.False(dlg.TrySaveCustomPresetForTest("产线双排40x30"));
                    // Built-in deletion rejected
                    Assert.False(dlg.TryDeleteCustomPresetForTest("40×30"));
                });

                // Reload in fresh config service instance
                var reloadedService = new LocalAppConfigService(cfgPath);
                var presets = reloadedService.GetCustomMediaPresets();
                Assert.Single(presets);
                Assert.Equal("产线双排40x30", presets[0].Name);
                Assert.Equal(2, presets[0].Columns);
                Assert.Equal(2.0, presets[0].ColumnGapMm, 6);

                // Applying zero-margin preset keeps template at schema v1 (never bumped by local presets)
                var tplZeroMargin = new LabelTemplate
                {
                    Page = new PageSetup
                    {
                        LabelWidthMm = presets[0].LabelWidthMm,
                        LabelHeightMm = presets[0].LabelHeightMm,
                        Columns = presets[0].Columns,
                        ColumnGapMm = presets[0].ColumnGapMm,
                        RowGapMm = presets[0].RowGapMm
                    }
                };
                Assert.Equal(TemplateManifest.CurrentSchemaVersion, TemplateManifest.ComputeRequiredSchemaVersion(tplZeroMargin));

                // Delete custom preset
                Assert.True(reloadedService.DeleteCustomMediaPreset("产线双排40x30"));
                Assert.Empty(reloadedService.GetCustomMediaPresets());
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void TC_UI_47_DriverCheckInReverseMode_MatchesTotalPaperAndRemainsNonBlocking()
        {
            RunOnSta(() =>
            {
                var media82x53 = new PrinterMediaInfo
                {
                    PrinterName = "Zebra ZT410 (300 dpi)",
                    IsAvailable = true,
                    DpiX = 304,
                    DpiY = 304,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 82.0,
                    PaperHeightMm = 53.0
                };

                var dlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1, MarginLeftMm = 1, MarginRightMm = 1, MarginTopMm = 1.5, MarginBottomMm = 1.5 },
                    new PrintOffset { OffsetXMm = 0.5, OffsetYMm = -0.3 },
                    "driver_rev.albl",
                    queryDriverMedia: () => media82x53,
                    suppressModalDialogs: true);

                Assert.Equal(DriverPaperCheckState.Matched, dlg.LastDriverCheck?.State);
                Assert.True(dlg.LastDriverCheck?.CanSubmit);

                // Switch to reverse mode and change paper size to mismatch -> non-blocking yellow warning
                dlg.ManualTemplateSizeCheck.IsChecked = false;
                dlg.PaperWidthBox.Text = "90";
                Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, dlg.LastDriverCheck?.State);
                Assert.True(dlg.LastDriverCheck?.CanSubmit); // REQ-VAL-01 non-blocking
                var warningBg = Assert.IsType<System.Windows.Media.SolidColorBrush>(dlg.DriverPaperStatusBorder.Background);
                Assert.Equal(System.Windows.Media.Color.FromRgb(255, 251, 235), warningBg.Color);

                // Commit preserves offset without touching element coordinates
                Assert.True(dlg.TryCommitChangesForTest());
                Assert.Equal(88.0, dlg.ResultPage.LabelWidthMm, 6);
                Assert.Equal(0.5, dlg.ResultOffset.OffsetXMm, 6);
                Assert.Equal(-0.3, dlg.ResultOffset.OffsetYMm, 6);
            });
        }

        [Fact]
        public void TC_UI_50_P2LayoutFields_AndCustomMediaPresetRoundTripWithLegacyCompat()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T220_P2_Presets_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var cfgPath = Path.Combine(tempDir, "config.json");
                // Seed legacy P1 custom preset JSON missing P2 fields -> must load safely with defaults
                File.WriteAllText(cfgPath, "{\"customMediaPresets\":[{\"name\":\"旧版预设\",\"labelWidthMm\":50,\"labelHeightMm\":30,\"columns\":2,\"columnGapMm\":2,\"rowGapMm\":1}]}");
                var cfg = new LocalAppConfigService(cfgPath);
                var legacyLoaded = cfg.GetCustomMediaPresets();
                Assert.Single(legacyLoaded);
                Assert.Equal(1, legacyLoaded[0].Rows);
                Assert.Equal(PageOrientation.Portrait, legacyLoaded[0].Orientation);
                Assert.Equal(LabelPageShape.Rectangle, legacyLoaded[0].LabelShape);
                Assert.Equal(PagePrintOrder.TopLeftHorizontal, legacyLoaded[0].PrintOrder);

                RunOnSta(() =>
                {
                    var dlg = new PageSetupDialog(
                        new PageSetup
                        {
                            LabelWidthMm = 40,
                            LabelHeightMm = 30,
                            Rows = 2,
                            Columns = 2,
                            ColumnGapMm = 2,
                            RowGapMm = 1.5,
                            Orientation = PageOrientation.Landscape,
                            LabelShape = LabelPageShape.RoundedRectangle,
                            CornerRadiusMm = 3.0,
                            PrintOrder = PagePrintOrder.BottomRightVertical
                        },
                        new PrintOffset(),
                        "p2_ui50.albl",
                        suppressModalDialogs: true,
                        configService: cfg);

                    Assert.True(dlg.TrySaveCustomPresetForTest("A4双行双列圆角"));
                    Assert.True(dlg.TryCommitChangesForTest());
                    Assert.Equal(2, dlg.ResultPage.Rows);
                    Assert.Equal(PageOrientation.Landscape, dlg.ResultPage.Orientation);
                    Assert.Equal(LabelPageShape.RoundedRectangle, dlg.ResultPage.LabelShape);
                    Assert.Equal(3.0, dlg.ResultPage.CornerRadiusMm, 6);
                    Assert.Equal(PagePrintOrder.BottomRightVertical, dlg.ResultPage.PrintOrder);
                });

                var reloaded = new LocalAppConfigService(cfgPath).GetCustomMediaPresets().First(p => p.Name == "A4双行双列圆角");
                Assert.Equal(2, reloaded.Rows);
                Assert.Equal(PageOrientation.Landscape, reloaded.Orientation);
                Assert.Equal(LabelPageShape.RoundedRectangle, reloaded.LabelShape);
                Assert.Equal(3.0, reloaded.CornerRadiusMm, 6);
                Assert.Equal(PagePrintOrder.BottomRightVertical, reloaded.PrintOrder);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_UI_51_MultiRowGridPreview_RendersOrderNumbersShapesOrientationAndTruncationNote()
        {
            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    new PageSetup
                    {
                        LabelWidthMm = 40,
                        LabelHeightMm = 25,
                        Rows = 2,
                        Columns = 3,
                        ColumnGapMm = 2,
                        RowGapMm = 2,
                        Orientation = PageOrientation.Landscape,
                        LabelShape = LabelPageShape.Ellipse,
                        PrintOrder = PagePrintOrder.TopRightHorizontal
                    },
                    new PrintOffset(),
                    "p2_ui51.albl",
                    suppressModalDialogs: true);

                var ellipses = dlg.SchematicCanvas.Children
                    .OfType<System.Windows.Shapes.Ellipse>()
                    .Where(e => string.Equals(e.Tag as string, "SchematicLabelShape", StringComparison.Ordinal))
                    .ToList();
                Assert.Equal(6, ellipses.Count);

                var orderTexts = dlg.SchematicCanvas.Children
                    .OfType<System.Windows.Controls.TextBlock>()
                    .Where(t => string.Equals(t.Tag as string, "PrintOrderNumber", StringComparison.Ordinal))
                    .Select(t => t.Text)
                    .ToList();
                Assert.Equal(6, orderTexts.Count);
                Assert.Contains("1", orderTexts);
                Assert.Contains("6", orderTexts);
                Assert.Contains("横向 90°", dlg.PaperSizeSummaryText.Text);
                Assert.Contains("椭圆", dlg.TemplateSizeSummaryText.Text);

                // Large grid (5 rows x 7 cols) shows explicit truncation note
                dlg.RowsBox.Text = "5";
                dlg.ColumnsBox.Text = "7";
                Assert.Contains("仅示意前 4 行 × 6 列", dlg.SchematicRowHeaderText.Text);
            });
        }

        [Fact]
        public void TC_UI_52_MultiRowReverseCalculationAndRowGapFocusRuler()
        {
            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    new PageSetup
                    {
                        LabelWidthMm = 40,
                        LabelHeightMm = 20,
                        Rows = 3,
                        Columns = 2,
                        ColumnGapMm = 2,
                        RowGapMm = 2,
                        MarginLeftMm = 1,
                        MarginRightMm = 1,
                        MarginTopMm = 1,
                        MarginBottomMm = 1
                    },
                    new PrintOffset(),
                    "p2_ui52.albl",
                    suppressModalDialogs: true);

                // Paper height = 1 + 3*20 + 2*2 + 1 = 66
                Assert.Equal("66", dlg.PaperHeightBox.Text);

                // Reverse mode: set PaperHeight = 96 -> (96 - 2 - 4) / 3 = 30
                dlg.ManualTemplateSizeCheck.IsChecked = false;
                dlg.PaperHeightBox.Text = "96";
                Assert.Equal("30", dlg.HeightBox.Text);

                // Focus RowGap -> renders multi-row vertical gap ruler
                dlg.SetFocusTargetForTest(PageSetupFocusTarget.RowGap);
                Assert.Equal("行间距 2 mm", dlg.LastRulerDescriptor?.LabelText);
                Assert.Contains("相邻两行标签", dlg.LastRulerDescriptor?.HintText);

                // Invalid reverse height (too small for margins + row gaps) preserves user input and rejects commit
                dlg.PaperHeightBox.Text = "5";
                Assert.False(dlg.TryCommitChangesForTest());
                Assert.Equal("5", dlg.PaperHeightBox.Text);
            });
        }

        [Fact]
        public void PageSetupDialog_CachesDriverMediaDuringEditsAndFocusChanges_AndRefreshesOnExplicitActions()
        {
            RunOnSta(() =>
            {
                var queryCount = 0;
                var media = new PrinterMediaInfo
                {
                    PrinterName = "Zebra ZT410 (300 dpi)",
                    IsAvailable = true,
                    DpiX = 304,
                    DpiY = 304,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 82.0,
                    PaperHeightMm = 53.0
                };

                var dlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    new PrintOffset(),
                    "perf_cache.albl",
                    queryDriverMedia: () =>
                    {
                        queryCount++;
                        return media;
                    },
                    suppressModalDialogs: true);

                // Initial load queries driver once (82x53 GDI driver > 80x50 template -> DriverPaperLarger)
                Assert.Equal(1, queryCount);
                Assert.Equal(1, dlg.DriverQueryCountForTest);
                Assert.Equal(DriverPaperCheckState.DriverPaperLarger, dlg.LastDriverCheck?.State);

                // Continuous edits, mode switches, and focus changes must NOT re-query Windows driver (0 blocking calls)
                dlg.MarginTopBox.Text = "1.5";
                dlg.MarginLeftBox.Text = "1.0";
                dlg.SetFocusTargetForTest(PageSetupFocusTarget.MarginLeft);
                dlg.SetFocusTargetForTest(PageSetupFocusTarget.MarginTop);
                dlg.SetFocusTargetForTest(PageSetupFocusTarget.LabelWidth);
                dlg.ManualTemplateSizeCheck.IsChecked = false;
                dlg.ManualTemplateSizeCheck.IsChecked = true;
                dlg.ColumnsBox.Text = "2";
                dlg.ColumnsBox.Text = "1";

                Assert.Equal(1, queryCount);
                Assert.Equal(DriverPaperCheckState.Matched, dlg.LastDriverCheck?.State);

                // Explicit driver preferences invocation refreshes cached driver media
                dlg.InvokeOpenDriverPreferencesForTest();
                Assert.Equal(2, queryCount);
                Assert.Equal(2, dlg.DriverQueryCountForTest);
            });
        }

        [Fact]
        public void MainWindow_DoubleClickBlankCanvas_OpensPageSetupInDesignMode_AndBlockedInDailyMode()
        {
            RunOnSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                var surface = new CanvasSize(400, 250);

                // Design mode: double-click blank area opens Page Setup dialog
                var before = win.PageSetupOpenAttemptCountForTest;
                Assert.True(win.HandleCanvasLeftClickForTest(new CanvasPoint(395, 245), surface, clickCount: 2));
                Assert.Equal(before + 1, win.PageSetupOpenAttemptCountForTest);

                // Daily print mode: read-only guard blocks opening Page Setup on double-click
                win.SetDesignMode(false);
                var beforeDaily = win.PageSetupOpenAttemptCountForTest;
                Assert.False(win.HandleCanvasLeftClickForTest(new CanvasPoint(395, 245), surface, clickCount: 2));
                Assert.Equal(beforeDaily, win.PageSetupOpenAttemptCountForTest);
            });
        }

        [Fact]
        public void TC_UI_57_PageSetupDialog_PrintableAreaRisk_SafeZone_UnreliableMedia_AndLandscape()
        {
            var elements = new List<LabelElement>
            {
                new TextElement { Id = "t1", XMm = 2.0, YMm = 5.0, WidthMm = 30.0, HeightMm = 8.0 }
            };

            var zt410Media = new PrinterMediaInfo
            {
                PrinterName = "ZDesigner ZT410-300dpi ZPL",
                IsAvailable = true,
                IsHardwareDpiMeasured = true,
                DpiX = 304,
                DpiY = 304,
                PaperSizeAvailable = true,
                PaperWidthMm = 82.0,
                PaperHeightMm = 50.0,
                PhysicalOffsetXDots = 36, // ~3.01 mm
                PhysicalOffsetYDots = 0
            };

            RunOnSta(() =>
            {
                var queryCount = 0;

                // 1. 可靠物理偏移且内容侵入：显示非阻塞风险横幅与示意图风险带，但保存按钮保持可用
                var dlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 0, MarginRightMm = 0 },
                    new PrintOffset(),
                    "ui57_risk.albl",
                    queryDriverMedia: () =>
                    {
                        queryCount++;
                        return zt410Media;
                    },
                    suppressModalDialogs: true,
                    templateElements: elements);

                Assert.Equal(1, queryCount);
                Assert.NotNull(dlg.LastPrintableAreaRisk);
                Assert.True(dlg.LastPrintableAreaRisk!.HasReliablePrintableArea);
                Assert.True(dlg.LastPrintableAreaRisk.HasContentRisk);
                Assert.True(dlg.LastPrintableAreaRisk.IsLeftRisk);
                Assert.True(dlg.IsPrintableAreaRiskBannerVisible);
                Assert.True(dlg.SaveBtn.IsEnabled);
                Assert.Contains(
                    dlg.SchematicCanvas.Children.OfType<System.Windows.FrameworkElement>(),
                    e => string.Equals(e.Tag as string, "PrintableAreaRiskBand", StringComparison.Ordinal));
                Assert.True(dlg.TryCommitChangesForTest());

                // 2. 在对话框内增大左边距至 1.5 mm（1.5 + 2.0 = 3.5 mm > 3.01 mm）：实时解除风险且不触发额外驱动查询
                dlg.MarginLeftBox.Text = "1.5";
                Assert.Equal(1, queryCount);
                Assert.False(dlg.LastPrintableAreaRisk!.HasContentRisk);
                Assert.False(dlg.IsPrintableAreaRiskBannerVisible);
                Assert.DoesNotContain(
                    dlg.SchematicCanvas.Children.OfType<System.Windows.FrameworkElement>(),
                    e => string.Equals(e.Tag as string, "PrintableAreaRiskBand", StringComparison.Ordinal));

                // 3. 不可靠媒体（未实测硬件 DPI / Generic / 零物理偏移 / 离线）：横幅 Collapsed，无风险带
                var unreliableCases = new[]
                {
                    new PrinterMediaInfo { PrinterName = "Generic / Text Only", IsAvailable = true, IsHardwareDpiMeasured = false, DpiX = 203, DpiY = 203, PhysicalOffsetXDots = 36 },
                    new PrinterMediaInfo { PrinterName = "ZeroOffset", IsAvailable = true, IsHardwareDpiMeasured = true, DpiX = 203, DpiY = 203, PhysicalOffsetXDots = 0, PhysicalOffsetYDots = 0 },
                    new PrinterMediaInfo { PrinterName = "Offline", IsAvailable = false, IsHardwareDpiMeasured = true, DpiX = 304, DpiY = 304, PhysicalOffsetXDots = 36 }
                };

                foreach (var media in unreliableCases)
                {
                    var uDlg = new PageSetupDialog(
                        new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                        new PrintOffset(),
                        "ui57_unreliable.albl",
                        queryDriverMedia: () => media,
                        suppressModalDialogs: true,
                        templateElements: elements);

                    Assert.NotNull(uDlg.LastPrintableAreaRisk);
                    Assert.False(uDlg.LastPrintableAreaRisk!.HasReliablePrintableArea);
                    Assert.False(uDlg.IsPrintableAreaRiskBannerVisible);
                    Assert.DoesNotContain(
                        uDlg.SchematicCanvas.Children.OfType<System.Windows.FrameworkElement>(),
                        e => string.Equals(e.Tag as string, "PrintableAreaRiskBand", StringComparison.Ordinal));
                }

                // 4. Landscape 90°：MarginBottom 成为有效左边距；元素距底边 2 mm 时，MarginBottom=0 触发风险，MarginBottom=2 解除风险
                var bottomElements = new List<LabelElement>
                {
                    new TextElement { Id = "b1", XMm = 5.0, YMm = 42.0, WidthMm = 20.0, HeightMm = 6.0 }
                };
                var landDlg = new PageSetupDialog(
                    new PageSetup
                    {
                        LabelWidthMm = 80,
                        LabelHeightMm = 50,
                        MarginLeftMm = 4.0,
                        MarginRightMm = 4.0,
                        MarginTopMm = 0.0,
                        MarginBottomMm = 0.0,
                        Orientation = PageOrientation.Landscape
                    },
                    new PrintOffset(),
                    "ui57_landscape.albl",
                    queryDriverMedia: () => zt410Media,
                    suppressModalDialogs: true,
                    templateElements: bottomElements);

                Assert.True(landDlg.LastPrintableAreaRisk!.HasContentRisk);
                Assert.True(landDlg.LastPrintableAreaRisk.IsLeftRisk);
                Assert.True(landDlg.IsPrintableAreaRiskBannerVisible);

                // Landscape 90° 下 IsLeftRisk 必须绘制在未旋转示意图的底边（水平宽带），而不是左边
                var landRiskBand = Assert.Single(
                    landDlg.SchematicCanvas.Children.OfType<System.Windows.Shapes.Rectangle>(),
                    r => string.Equals(r.Tag as string, "PrintableAreaRiskBand", StringComparison.Ordinal));
                Assert.True(landRiskBand.Width > landRiskBand.Height,
                    $"Landscape IsLeftRisk 应为底边水平风险带，实际 Width={landRiskBand.Width:0.##}, Height={landRiskBand.Height:0.##}");
                var bandTop = System.Windows.Controls.Canvas.GetTop(landRiskBand);
                Assert.True(bandTop > 60, $"Landscape IsLeftRisk 应位于示意图底边，实际 Top={bandTop:0.##}");

                landDlg.SymmetricMarginsCheck.IsChecked = false;
                landDlg.MarginBottomBox.Text = "2.0";
                Assert.False(landDlg.LastPrintableAreaRisk.HasContentRisk);
                Assert.False(landDlg.IsPrintableAreaRiskBannerVisible);

                // 5. 空白模板（无元素）初始化时，即使驱动上报物理不可打印区，也不误报内容风险或显示红色阴影
                var blankDlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 0, MarginTopMm = 0 },
                    new PrintOffset(),
                    "空白模板",
                    queryDriverMedia: () => zt410Media,
                    suppressModalDialogs: true,
                    templateElements: Array.Empty<LabelElement>());

                Assert.NotNull(blankDlg.LastPrintableAreaRisk);
                Assert.True(blankDlg.LastPrintableAreaRisk!.HasReliablePrintableArea);
                Assert.False(blankDlg.LastPrintableAreaRisk.HasContentRisk);
                Assert.False(blankDlg.IsPrintableAreaRiskBannerVisible);
                Assert.DoesNotContain(
                    blankDlg.SchematicCanvas.Children.OfType<System.Windows.FrameworkElement>(),
                    e => string.Equals(e.Tag as string, "PrintableAreaRiskBand", StringComparison.Ordinal));

                // 6. 驱动介质查询抛出异常时，PageSetupDialog 应安全降级打开且不崩溃、不显示风险横幅
                var throwingDlg = new PageSetupDialog(
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                    new PrintOffset(),
                    "ui57_throwing.albl",
                    queryDriverMedia: () => throw new InvalidOperationException("模拟驱动查询失败"),
                    suppressModalDialogs: true,
                    templateElements: elements);

                Assert.NotNull(throwingDlg.LastPrintableAreaRisk);
                Assert.False(throwingDlg.LastPrintableAreaRisk!.HasReliablePrintableArea);
                Assert.False(throwingDlg.IsPrintableAreaRiskBannerVisible);
            });
        }
    }
}
