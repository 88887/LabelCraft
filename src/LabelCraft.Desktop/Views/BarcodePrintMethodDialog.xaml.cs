using System;
using System.Windows;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;

namespace LabelCraft.Desktop.Views
{
    public partial class BarcodePrintMethodDialog : Window
    {
        private readonly BarcodeElement _element;

        public BarcodePrintMethod SelectedPrintMethod { get; private set; }

        public BarcodePrintMethodDialog(BarcodeElement element)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            _element = element ?? throw new ArgumentNullException(nameof(element));
            SelectedPrintMethod = element.PrintMethod;

            if (element.PrintMethod == BarcodePrintMethod.Native)
            {
                RadioNative.IsChecked = true;
            }
            else
            {
                RadioRaster1Bpp.IsChecked = true;
            }

            UpdateFallbackNotice();
        }

        private void OnPrintMethodRadioChanged(object sender, RoutedEventArgs e)
        {
            SelectedPrintMethod = RadioNative.IsChecked == true
                ? BarcodePrintMethod.Native
                : BarcodePrintMethod.Raster1Bpp;
            UpdateFallbackNotice();
        }

        private void UpdateFallbackNotice()
        {
            if (RadioNative == null || NativeFallbackNoticeBorder == null || NativeFallbackNoticeText == null)
            {
                return;
            }

            if (RadioNative.IsChecked == true)
            {
                if (!ZplCommandGenerator.CanUseNativeBarcodeCommand(_element, out var reason))
                {
                    NativeFallbackNoticeText.Text = LocalizationService.TranslateRuntimeText("通道说明：" + reason);
                    NativeFallbackNoticeBorder.Visibility = Visibility.Visible;
                }
                else
                {
                    NativeFallbackNoticeText.Text = LocalizationService.TranslateRuntimeText("通道说明：当前条码配置在 ZPL 原生通道下可使用原生条码指令；Windows 驱动、设计与 SDK 预览仍统一使用 1bpp 光栅。");
                    NativeFallbackNoticeBorder.Visibility = Visibility.Visible;
                }
            }
            else
            {
                NativeFallbackNoticeBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            SelectedPrintMethod = RadioNative.IsChecked == true
                ? BarcodePrintMethod.Native
                : BarcodePrintMethod.Raster1Bpp;
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
