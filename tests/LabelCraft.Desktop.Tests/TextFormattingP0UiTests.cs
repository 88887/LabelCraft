using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class TextFormattingP0UiTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    }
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
                throw new AggregateException(captured);
            }
        }

        [Fact]
        public void TC_TXT_07_ElementPropertiesDialog_FiveTextNavCategories_LiveSync_AndInvalidInputBlocking()
        {
            RunOnSta(() =>
            {
                var textEl = new TextElement
                {
                    Id = "txt_ui",
                    Name = "文本 1",
                    XMm = 4,
                    YMm = 4,
                    WidthMm = 45,
                    HeightMm = 14,
                    FontFamily = "Arial",
                    FontSizePt = 10,
                    Segments = new List<DataSegment> { DataSegment.Fixed("UI-TEST") }
                };
                var tpl = new LabelTemplate
                {
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                    Elements = new List<LabelElement> { textEl }
                };

                var beforeCount = 0;
                var mutatedCount = 0;
                var dlg = new ElementPropertiesDialog(
                    tpl,
                    0,
                    new SkiaFontChecker(),
                    onBeforeMutate: () => beforeCount++,
                    onMutated: () => mutatedCount++);

                // 1. Verify 5 top-level text categories: 字体 / 文本格式 / 边框 / 位置与旋转 / 数据源（1）
                var navList = Assert.IsType<ListBox>(dlg.FindName("CategoryListBox"));
                var navItems = navList.ItemsSource.Cast<ElementPropertiesDialog.NavItem>().ToList();
                Assert.Contains(navItems, n => n.Key == "text" && n.Label == "字体");
                Assert.Contains(navItems, n => n.Key == "text_format" && n.Label == "文本格式");
                Assert.Contains(navItems, n => n.Key == "text_border" && n.Label == "边框");
                Assert.Contains(navItems, n => n.Key == "position" && n.Label == "位置与旋转");
                Assert.Contains(navItems, n => n.Key == "datasource");

                // 2. Edit P0 text controls and commit live
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextUnderlineCheck")).IsChecked = true;
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextStrikethroughCheck")).IsChecked = true;
                Assert.IsType<TextBox>(dlg.FindName("DlgTextFontScaleXBox")).Text = "75";
                Assert.IsType<TextBox>(dlg.FindName("DlgTextLetterSpacingBox")).Text = "0.6";
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextInvertCheck")).IsChecked = true;
                Assert.IsType<ComboBox>(dlg.FindName("DlgTextVerticalAlignCombo")).SelectedItem =
                    ElementPropertyService.TextVerticalAlignmentOptions.First(o => o.Value == TextVerticalAlignment.Center);
                Assert.IsType<ComboBox>(dlg.FindName("DlgTextAutoFitCombo")).SelectedItem =
                    ElementPropertyService.TextAutoFitModeOptions.First(o => o.Value == TextAutoFitMode.ShrinkFontSizeThenScaleX);
                Assert.IsType<TextBox>(dlg.FindName("DlgTextAutoFitMinFontBox")).Text = "5";
                Assert.IsType<TextBox>(dlg.FindName("DlgTextAutoFitMinScaleXBox")).Text = "40";
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextBorderEnabledCheck")).IsChecked = true;
                Assert.IsType<TextBox>(dlg.FindName("DlgTextBorderWidthBox")).Text = "0.5";
                Assert.IsType<ComboBox>(dlg.FindName("DlgTextBorderDashCombo")).SelectedItem =
                    ElementPropertyService.ShapeDashStyleOptions.First(o => o.Value == ShapeDashStyle.Dot);
                Assert.IsType<TextBox>(dlg.FindName("DlgTextBorderCornerRadiusBox")).Text = "1.2";
                Assert.IsType<TextBox>(dlg.FindName("DlgTextBorderPaddingBox")).Text = "0.7";

                Assert.True(dlg.ApplyChangesForTest());
                Assert.True(beforeCount > 0);
                Assert.Equal(beforeCount, mutatedCount);

                Assert.True(textEl.IsUnderline);
                Assert.True(textEl.IsStrikethrough);
                Assert.Equal(75.0, textEl.FontScaleXPercent, 6);
                Assert.Equal(0.6, textEl.LetterSpacingMm, 6);
                Assert.True(textEl.InvertColors);
                Assert.Equal(TextVerticalAlignment.Center, textEl.VerticalAlignment);
                Assert.Equal(TextAutoFitMode.ShrinkFontSizeThenScaleX, textEl.AutoFitMode);
                Assert.Equal(5.0, textEl.AutoFitMinFontSizePt);
                Assert.Equal(40.0, textEl.AutoFitMinScaleXPercent);
                Assert.True(textEl.BorderEnabled);
                Assert.Equal(0.5, textEl.BorderWidthMm, 6);
                Assert.Equal(ShapeDashStyle.Dot, textEl.BorderDashStyle);
                Assert.Equal(1.2, textEl.BorderCornerRadiusMm, 6);
                Assert.Equal(0.7, textEl.BorderPaddingMm, 6);

                // 3. Invalid FontScaleXPercent shows inline error and does not mutate element
                Assert.IsType<TextBox>(dlg.FindName("DlgTextFontScaleXBox")).Text = "10";
                Assert.False(dlg.ApplyChangesForTest());
                Assert.Equal(Visibility.Visible, Assert.IsType<Border>(dlg.FindName("DialogErrorBanner")).Visibility);
                Assert.Equal(75.0, textEl.FontScaleXPercent, 6);

                // 4. Disabling border resets BorderWidthMm / BorderDashStyle / BorderCornerRadiusMm (keeps BorderPaddingMm)
                Assert.IsType<TextBox>(dlg.FindName("DlgTextFontScaleXBox")).Text = "100";
                Assert.IsType<TextBox>(dlg.FindName("DlgTextLetterSpacingBox")).Text = "0";
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextUnderlineCheck")).IsChecked = false;
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextStrikethroughCheck")).IsChecked = false;
                Assert.IsType<CheckBox>(dlg.FindName("DlgTextInvertCheck")).IsChecked = false;
                Assert.IsType<ComboBox>(dlg.FindName("DlgTextVerticalAlignCombo")).SelectedItem = ElementPropertyService.TextVerticalAlignmentOptions[0];
                Assert.IsType<ComboBox>(dlg.FindName("DlgTextAutoFitCombo")).SelectedItem = ElementPropertyService.TextAutoFitModeOptions[0];
                Assert.IsType<TextBox>(dlg.FindName("DlgTextAutoFitMinFontBox")).Text = "";
                Assert.IsType<TextBox>(dlg.FindName("DlgTextAutoFitMinScaleXBox")).Text = "";
                Assert.IsType<TextBox>(dlg.FindName("DlgTextBorderPaddingBox")).Text = "0";
                var borderCheck = Assert.IsType<CheckBox>(dlg.FindName("DlgTextBorderEnabledCheck"));
                borderCheck.IsChecked = false;
                borderCheck.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(textEl.BorderEnabled);
                Assert.Equal(0.0, textEl.BorderWidthMm, 6);
                Assert.Equal(ShapeDashStyle.Solid, textEl.BorderDashStyle);
                Assert.Equal(0.0, textEl.BorderCornerRadiusMm, 6);
                Assert.False(textEl.UsesTextFormattingP0Features);

                // 5. Reducing FontSizePt via ElementPropertyService without passing AutoFitMinFontSizePtText clamps floor down safely
                textEl.FontSizePt = 14;
                textEl.AutoFitMode = TextAutoFitMode.ShrinkFontSize;
                textEl.AutoFitMinFontSizePt = 10;
                var clampInput = new ElementPropertyEditInput(
                    XText: "4", YText: "4", WText: "45", HText: "14", Rotation: RotationDegrees.Deg0,
                    FontFamily: "Arial", FontSizePtText: "8", IsBold: false, IsItalic: false,
                    Alignment: Core.Models.TextAlignment.Left, LineSpacingText: "1", WordWrap: true,
                    Symbology: BarcodeSymbology.Code128, ShowHumanReadableText: true, HriPosition: HriPosition.Bottom,
                    HriFontSizePtText: "8", HriFontFamily: "Arial", KeepAspectRatio: true, LineIsHorizontal: true,
                    LineStrokeThicknessText: "0.2", RectStrokeThicknessText: "0.2", RectCornerRadiusText: "0");
                Assert.True(ElementPropertyService.TryValidate(textEl, clampInput, out var clampPatch, out _));
                ElementPropertyService.ApplyPatch(textEl, clampPatch!);
                Assert.Equal(8.0, textEl.FontSizePt, 6);
                Assert.Equal(8.0, textEl.AutoFitMinFontSizePt);
            });
        }
    }
}
