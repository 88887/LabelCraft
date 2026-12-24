using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class ExtendedBarcodeUiTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? caught = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    caught = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (caught != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(caught).Throw();
            }
        }

        [Fact]
        public void TC_BC_25_SymbologyOptionsIncludeAll19AndDialogSwitchesExtendedPanels()
        {
            Assert.Equal(19, ElementPropertyService.SymbologyOptions.Count);
            foreach (var sym in Enum.GetValues<BarcodeSymbology>())
            {
                Assert.Contains(ElementPropertyService.SymbologyOptions, o => o.Value == sym);
            }

            RunOnSta(() =>
            {
                var bc = BarcodeElement.CreateNew(BarcodeSymbology.Code128);
                bc.Id = "bc_ui";
                bc.XMm = 4;
                bc.YMm = 4;
                bc.WidthMm = 40;
                bc.HeightMm = 12;
                bc.XDimensionMm = 0.30;
                bc.Segments = new List<DataSegment> { DataSegment.Fixed("123456") };

                var tpl = new LabelTemplate
                {
                    Name = "UI_T227",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40, Columns = 1 },
                    Elements = new List<LabelElement> { bc }
                };

                var dlg = new ElementPropertiesDialog(
                    tpl,
                    elementIndex: 0,
                    onBeforeMutate: () => { },
                    onMutated: () => { },
                    fontChecker: new LabelCraft.Rendering.Fonts.SkiaFontChecker());

                var symCombo = Assert.IsType<ComboBox>(dlg.FindName("DlgSymbologyCombo"));
                var panelQr = Assert.IsType<StackPanel>(dlg.FindName("PanelQrOptions"));
                var panelAztec = Assert.IsType<StackPanel>(dlg.FindName("PanelAztecOptions"));
                var panelItf = Assert.IsType<StackPanel>(dlg.FindName("PanelInterleaved2Of5Options"));
                var panelCodabar = Assert.IsType<StackPanel>(dlg.FindName("PanelCodabarOptions"));

                // Switch to Aztec & commit custom EC + compact layers
                symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Aztec);
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.Equal(BarcodeSymbology.Aztec, bc.Symbology);
                Assert.Equal(Visibility.Visible, panelAztec.Visibility);
                Assert.Equal(Visibility.Collapsed, panelQr.Visibility);

                var azEcBox = Assert.IsType<TextBox>(dlg.FindName("DlgAztecEcPercentBox"));
                var azLayersCombo = Assert.IsType<ComboBox>(dlg.FindName("DlgAztecLayersCombo"));
                azEcBox.Text = "35";
                azLayersCombo.SelectedItem = ElementPropertyService.AztecLayersOptions.First(o => o.Value == -2);
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.Equal(35, bc.AztecErrorCorrectionPercent);
                Assert.Equal(-2, bc.AztecLayers);

                // Switch to GS1 QR Code -> shows PanelQrOptions and turns on HriGs1Parentheses
                symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Gs1QrCode);
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.Equal(BarcodeSymbology.Gs1QrCode, bc.Symbology);
                Assert.Equal(Visibility.Visible, panelQr.Visibility);
                Assert.True(bc.HriGs1Parentheses);

                // Switch to Interleaved2Of5 -> shows PanelInterleaved2Of5Options
                symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Interleaved2Of5);
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.Equal(Visibility.Visible, panelItf.Visibility);
                var itfCheck = Assert.IsType<CheckBox>(dlg.FindName("DlgItfIncludeCheckDigitCheck"));
                itfCheck.IsChecked = true;
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.True(bc.ItfIncludeCheckDigit);

                // Switch to Codabar -> shows PanelCodabarOptions
                symCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.Codabar);
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.Equal(Visibility.Visible, panelCodabar.Visibility);
                var cbStart = Assert.IsType<ComboBox>(dlg.FindName("DlgCodabarStartCombo"));
                var cbStop = Assert.IsType<ComboBox>(dlg.FindName("DlgCodabarStopCombo"));
                cbStart.SelectedItem = "B";
                cbStop.SelectedItem = "D";
                Assert.True(dlg.CommitBarcodeDetailsForTest());
                Assert.Equal('B', bc.CodabarStartChar);
                Assert.Equal('D', bc.CodabarStopChar);
            });
        }
    }
}
