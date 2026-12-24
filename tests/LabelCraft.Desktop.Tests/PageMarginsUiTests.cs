using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class PageMarginsUiTests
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
        public void T2_5_P2_DriverPaperMatch_ComparesAgainstTotalPaperDimensionsWithMargins()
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

            // Zero margins (80x50) vs 82x53 GDI driver -> DriverPaperLarger (neutral info, never auto-guessed as Matched)
            var zeroMarginPage = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 };
            var larger = PageSetupService.EvaluateDriverPaperMatch(zeroMarginPage, media82x53);
            Assert.Equal(DriverPaperCheckState.DriverPaperLarger, larger.State);

            // Explicit margins L=1, R=1, T=1.5, B=1.5 => Paper 82x53 -> Matched!
            var withMargins = new PageSetup
            {
                LabelWidthMm = 80,
                LabelHeightMm = 50,
                Columns = 1,
                MarginLeftMm = 1.0,
                MarginRightMm = 1.0,
                MarginTopMm = 1.5,
                MarginBottomMm = 1.5
            };
            var matched = PageSetupService.EvaluateDriverPaperMatch(withMargins, media82x53);
            Assert.Equal(DriverPaperCheckState.Matched, matched.State);
            Assert.Equal(82.0, matched.ExpectedTotalRowWidthMm, 6);
            Assert.Equal(53.0, matched.ExpectedHeightMm, 6);
        }

        [Fact]
        public void T2_5_P2_PageSetupDialog_EditsMargins_UpdatesDriverCheck_AndRejectsNegative()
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
                    new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    new PrintOffset(),
                    "sample_ES3DB_80x50.albl",
                    queryDriverMedia: () => media82x53,
                    suppressModalDialogs: true);

                Assert.Equal(DriverPaperCheckState.DriverPaperLarger, dlg.LastDriverCheck?.State);

                dlg.MarginTopBox.Text = "1.5";
                dlg.MarginBottomBox.Text = "1.5";
                dlg.MarginLeftBox.Text = "1";
                dlg.MarginRightBox.Text = "1";

                Assert.Equal(DriverPaperCheckState.Matched, dlg.LastDriverCheck?.State);
                Assert.Contains("82 × 53 mm", dlg.TotalRowWidthText.Text);
                Assert.True(dlg.TryCommitChangesForTest());
                Assert.Equal(1.0, dlg.ResultPage.MarginLeftMm, 6);
                Assert.Equal(1.0, dlg.ResultPage.MarginRightMm, 6);
                Assert.Equal(1.5, dlg.ResultPage.MarginTopMm, 6);
                Assert.Equal(1.5, dlg.ResultPage.MarginBottomMm, 6);

                // Negative margin rejected
                dlg.MarginLeftBox.Text = "-1";
                Assert.False(dlg.TryCommitChangesForTest());
                Assert.Contains("左边距", dlg.ValidationErrorMessage);
            });
        }

        [Fact]
        public void PageSetup_EmptyOptionalNumericInputs_DefaultToZeroAndKeepPreviewValid()
        {
            var serviceResult = PageSetupService.ValidateAndParseWithMode(
                manualTemplateSize: true,
                labelWidthText: "80",
                labelHeightText: "50",
                paperWidthText: null,
                paperHeightText: null,
                rowsText: "1",
                columnsText: "2",
                columnGapText: "",
                rowGapText: "   ",
                offsetXText: "",
                offsetYText: " ",
                marginLeftText: "",
                marginRightText: " ",
                marginTopText: "",
                marginBottomText: " ",
                orientation: PageOrientation.Portrait,
                labelShape: LabelPageShape.RoundedRectangle,
                cornerRadiusText: "",
                printOrder: PagePrintOrder.TopLeftHorizontal);

            Assert.True(serviceResult.IsValid);
            Assert.NotNull(serviceResult.Page);
            Assert.NotNull(serviceResult.Offset);
            Assert.Equal(0.0, serviceResult.Page!.MarginTopMm, 6);
            Assert.Equal(0.0, serviceResult.Page.MarginBottomMm, 6);
            Assert.Equal(0.0, serviceResult.Page.MarginLeftMm, 6);
            Assert.Equal(0.0, serviceResult.Page.MarginRightMm, 6);
            Assert.Equal(0.0, serviceResult.Page.ColumnGapMm, 6);
            Assert.Equal(0.0, serviceResult.Page.RowGapMm, 6);
            Assert.Equal(0.0, serviceResult.Page.CornerRadiusMm, 6);
            Assert.Equal(0.0, serviceResult.Offset!.OffsetXMm, 6);
            Assert.Equal(0.0, serviceResult.Offset.OffsetYMm, 6);

            // Empty width/height/rows/columns are still rejected
            Assert.False(PageSetupService.ValidateAndParse("", "50", "1", "", "", "", "").IsValid);
            Assert.False(PageSetupService.ValidateAndParse("80", "", "1", "", "", "", "").IsValid);
            Assert.False(PageSetupService.ValidateAndParse("80", "50", "", "", "", "", "").IsValid);

            RunOnSta(() =>
            {
                var dlg = new PageSetupDialog(
                    new PageSetup
                    {
                        LabelWidthMm = 80,
                        LabelHeightMm = 50,
                        Columns = 2,
                        ColumnGapMm = 2,
                        RowGapMm = 2,
                        MarginLeftMm = 1,
                        MarginRightMm = 1,
                        MarginTopMm = 1.5,
                        MarginBottomMm = 1.5,
                        LabelShape = LabelPageShape.RoundedRectangle,
                        CornerRadiusMm = 3
                    },
                    new PrintOffset { OffsetXMm = 0.5, OffsetYMm = -0.5 },
                    "empty_zero_test.albl",
                    suppressModalDialogs: true);

                dlg.MarginTopBox.Text = "";
                dlg.MarginLeftBox.Text = "";
                dlg.ColGapBox.Text = "";
                dlg.RowGapBox.Text = "";
                dlg.CornerRadiusBox.Text = "";
                dlg.OffsetXBox.Text = "";
                dlg.OffsetYBox.Text = "";

                Assert.Equal(string.Empty, dlg.ValidationErrorMessage);
                Assert.Equal("0", dlg.MarginBottomBox.Text);
                Assert.Equal("0", dlg.MarginRightBox.Text);
                Assert.True(dlg.TryCommitChangesForTest());
                Assert.Equal(0.0, dlg.ResultPage.MarginTopMm, 6);
                Assert.Equal(0.0, dlg.ResultPage.MarginBottomMm, 6);
                Assert.Equal(0.0, dlg.ResultPage.MarginLeftMm, 6);
                Assert.Equal(0.0, dlg.ResultPage.MarginRightMm, 6);
                Assert.Equal(0.0, dlg.ResultPage.ColumnGapMm, 6);
                Assert.Equal(0.0, dlg.ResultPage.RowGapMm, 6);
                Assert.Equal(0.0, dlg.ResultPage.CornerRadiusMm, 6);
                Assert.Equal(0.0, dlg.ResultOffset.OffsetXMm, 6);
                Assert.Equal(0.0, dlg.ResultOffset.OffsetYMm, 6);
            });
        }
    }
}
