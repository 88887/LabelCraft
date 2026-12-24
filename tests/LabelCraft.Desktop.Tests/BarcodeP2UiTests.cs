using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class BarcodeP2UiTests
    {
        private static Task RunOnStaAsync(Action action)
        {
            var tcs = new TaskCompletionSource<object?>();
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                    tcs.SetResult(null);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }

        [Fact]
        public async Task TC_BC_18_Ui08_AllFiveP2Capabilities_UndoSaveReopen_And_2dBwrDisabled()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC18_UI_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                await RunOnStaAsync(() =>
                {
                    var bc = new BarcodeElement
                    {
                        Id = "bc_ui18",
                        XMm = 5, YMm = 5, WidthMm = 55, HeightMm = 18,
                        Symbology = BarcodeSymbology.Code128,
                        XDimensionMm = 0.35,
                        ShowHumanReadableText = true,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { Value = "PRE-", HriVisible = true },
                            new DataSegment { Value = "12345", HriVisible = true }
                        }
                    };
                    var txt = new TextElement
                    {
                        Id = "txt_ui18",
                        XMm = 5, YMm = 30, WidthMm = 40, HeightMm = 8,
                        Segments = new List<DataSegment> { DataSegment.Fixed("Hello") }
                    };
                    var template = new LabelTemplate
                    {
                        Name = "UI18-Test",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                        Elements = new List<LabelElement> { bc, txt }
                    };

                    var undoSnapshots = new Stack<string>();
                    var jsonOpts = new System.Text.Json.JsonSerializerOptions
                    {
                        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
                    };
                    var mutateCount = 0;

                    var dlg = new ElementPropertiesDialog(
                        template,
                        elementIndex: 0,
                        fontChecker: new SkiaFontChecker(),
                        onBeforeMutate: () => undoSnapshots.Push(System.Text.Json.JsonSerializer.Serialize(template, jsonOpts)),
                        onMutated: () => mutateCount++);

                    // 1. Verify "边框" page exists in barcode nav tree
                    var navItems = dlg.CategoryListBox.ItemsSource.Cast<ElementPropertiesDialog.NavItem>().ToList();
                    Assert.Contains(navItems, n => n.Key == "barcode_border" && n.Label == "边框");

                    // 2. Verify PrintMethod defaults to Raster1Bpp
                    Assert.Equal(BarcodePrintMethod.Raster1Bpp, bc.PrintMethod);
                    Assert.Contains("图形光栅 1bpp", dlg.DlgBarcodePrintMethodSummaryText.Text);

                    // 3. Configure Invert, BWR, Border via UI controls
                    dlg.DlgBarcodeInvertCheck.IsChecked = true;
                    dlg.DlgBarcodeBwrBox.Text = "1";
                    dlg.DlgBarcodeBorderEnabledCheck.IsChecked = true;
                    dlg.DlgBarcodeBorderWidthBox.Text = "0.4";
                    dlg.DlgBarcodeBorderDashCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.First(o => o.Value == ShapeDashStyle.Dash);
                    dlg.DlgBarcodeBorderCornerRadiusBox.Text = "1.5";
                    dlg.DlgBarcodeBorderPaddingBox.Text = "1.2";
                    Assert.True(dlg.CommitBarcodeDetailsForTest());

                    Assert.True(bc.InvertColors);
                    Assert.Equal(1, bc.BarWidthReductionDots);
                    Assert.True(bc.BorderEnabled);
                    Assert.Equal(0.4, bc.BorderWidthMm, 2);
                    Assert.Equal(ShapeDashStyle.Dash, bc.BorderDashStyle);
                    Assert.Equal(1.5, bc.BorderCornerRadiusMm, 2);
                    Assert.Equal(1.2, bc.BorderPaddingMm, 2);
                    Assert.True(mutateCount >= 1);
                    Assert.True(undoSnapshots.Count >= 1);

                    // 4. Configure PrintMethod via BarcodePrintMethodDialog + ApplyBarcodePrintMethodForTest
                    var pmDlg = new BarcodePrintMethodDialog(bc);
                    Assert.Equal(BarcodePrintMethod.Raster1Bpp, pmDlg.SelectedPrintMethod);
                    pmDlg.RadioNative.IsChecked = true;
                    Assert.Equal(BarcodePrintMethod.Native, pmDlg.SelectedPrintMethod);
                    Assert.Equal(Visibility.Visible, pmDlg.NativeFallbackNoticeBorder.Visibility);
                    Assert.Contains("回退", pmDlg.NativeFallbackNoticeText.Text);

                    dlg.ApplyBarcodePrintMethodForTest(BarcodePrintMethod.Native);
                    Assert.Equal(BarcodePrintMethod.Native, bc.PrintMethod);
                    Assert.Contains("自动整对象回退 1bpp", dlg.DlgBarcodePrintMethodSummaryText.Text);

                    // 5. Select segment 0 and toggle HriVisible checkbox
                    var seg0Nav = dlg.CategoryListBox.ItemsSource.Cast<ElementPropertiesDialog.NavItem>().First(n => n.Key == "segment" && n.SegmentIndex == 0);
                    dlg.CategoryListBox.SelectedItem = seg0Nav;
                    Assert.Equal(Visibility.Visible, dlg.SegBarcodeHriVisibleCard.Visibility);
                    Assert.True(dlg.SegHriVisibleCheck.IsChecked == true);
                    dlg.SegHriVisibleCheck.IsChecked = false;
                    dlg.SegHriVisibleCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(bc.Segments[0].HriVisible);
                    Assert.True(bc.Segments[1].HriVisible);

                    // 6. Save to .albl v5 and reopen -> all 5 P2 capabilities preserved
                    var tplPath = Path.Combine(dir, "ui18_v5.albl");
                    var repo = new AlblTemplateRepository();
                    repo.SaveTemplateAsync(tplPath, new LoadedTemplate { Template = template }).GetAwaiter().GetResult();
                    var reopened = repo.LoadAsync(tplPath).GetAwaiter().GetResult();
                    Assert.Equal(5, reopened.Manifest.SchemaVersion);
                    var rbc = Assert.IsType<BarcodeElement>(reopened.Template.Elements[0]);
                    Assert.True(rbc.InvertColors);
                    Assert.Equal(1, rbc.BarWidthReductionDots);
                    Assert.True(rbc.BorderEnabled);
                    Assert.Equal(0.4, rbc.BorderWidthMm, 2);
                    Assert.Equal(ShapeDashStyle.Dash, rbc.BorderDashStyle);
                    Assert.Equal(1.5, rbc.BorderCornerRadiusMm, 2);
                    Assert.Equal(1.2, rbc.BorderPaddingMm, 2);
                    Assert.Equal(BarcodePrintMethod.Native, rbc.PrintMethod);
                    Assert.False(rbc.Segments[0].HriVisible);

                    // 7. Switching to 2D QR Code disables BWR box and resets BWR to 0
                    dlg.DlgSymbologyCombo.SelectedItem = ElementPropertyService.SymbologyOptions.First(o => o.Value == BarcodeSymbology.QrCode);
                    Assert.True(dlg.CommitBarcodeDetailsForTest());
                    Assert.False(dlg.DlgBarcodeBwrBox.IsEnabled);
                    Assert.Equal(0, bc.BarWidthReductionDots);

                    // 8. TextElement must NOT show "边框" nav item or SegBarcodeHriVisibleCard
                    var txtDlg = new ElementPropertiesDialog(
                        template,
                        elementIndex: 1,
                        fontChecker: new SkiaFontChecker(),
                        onBeforeMutate: () => { },
                        onMutated: () => { });
                    var txtNav = txtDlg.CategoryListBox.ItemsSource.Cast<ElementPropertiesDialog.NavItem>().ToList();
                    Assert.DoesNotContain(txtNav, n => n.Key == "barcode_border");
                    var txtSeg0 = txtNav.First(n => n.Key == "segment" && n.SegmentIndex == 0);
                    txtDlg.CategoryListBox.SelectedItem = txtSeg0;
                    Assert.Equal(Visibility.Collapsed, txtDlg.SegBarcodeHriVisibleCard.Visibility);
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
