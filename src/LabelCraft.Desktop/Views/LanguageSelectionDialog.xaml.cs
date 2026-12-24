using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LabelCraft.Core.Localization;
using LabelCraft.Desktop.Services;

namespace LabelCraft.Desktop.Views
{
    /// <summary>
    /// UI-14: Display language selector (zh-CN / en-US / vi-VN) used both on
    /// first-run installation setup and from the Help menu (REQ-I18N-01..03).
    /// </summary>
    public partial class LanguageSelectionDialog : Window
    {
        private readonly bool _isFirstRun;
        private readonly string _initialLanguage;
        private bool _isInitializing = true;
        private bool _confirmed;

        public string SelectedLanguage { get; private set; }

        public LanguageSelectionDialog(string? currentLanguage = null, bool isFirstRun = false)
        {
            InitializeComponent();
            LocalizationService.AttachWindow(this);
            _isFirstRun = isFirstRun;
            _initialLanguage = CoreLocalization.ResolveOrDefault(currentLanguage ?? LocalizationService.CurrentLanguage);
            SelectedLanguage = _initialLanguage;

            if (_isFirstRun)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                Title = LocalizationService.Get("Str.Lang.FirstRunTitle");
                CancelBtn.Visibility = Visibility.Collapsed;
            }

            SelectRadioForLanguage(_initialLanguage);
            _isInitializing = false;
            UpdateCardSelectionVisuals();
        }

        private void SelectRadioForLanguage(string lang)
        {
            switch (CoreLocalization.ResolveOrDefault(lang))
            {
                case CoreLocalization.EnglishUs:
                    EnRadio.IsChecked = true;
                    break;
                case CoreLocalization.VietnameseVn:
                    ViRadio.IsChecked = true;
                    break;
                default:
                    ZhRadio.IsChecked = true;
                    break;
            }
        }

        private string GetCheckedLanguage()
        {
            if (EnRadio.IsChecked == true) return CoreLocalization.EnglishUs;
            if (ViRadio.IsChecked == true) return CoreLocalization.VietnameseVn;
            return CoreLocalization.ChineseSimplified;
        }

        private void UpdateCardSelectionVisuals()
        {
            var selectedBrush = TryFindResource("BrandPrimaryBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x00, 0x66, 0xCC));
            var defaultBrush = TryFindResource("StructuralBorderBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0xC9, 0xD2, 0xDD));
            var selectedBg = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF));
            var defaultBg = TryFindResource("SurfaceCardBrush") as Brush ?? Brushes.White;

            ZhCard.BorderBrush = ZhRadio.IsChecked == true ? selectedBrush : defaultBrush;
            ZhCard.Background = ZhRadio.IsChecked == true ? selectedBg : defaultBg;

            EnCard.BorderBrush = EnRadio.IsChecked == true ? selectedBrush : defaultBrush;
            EnCard.Background = EnRadio.IsChecked == true ? selectedBg : defaultBg;

            ViCard.BorderBrush = ViRadio.IsChecked == true ? selectedBrush : defaultBrush;
            ViCard.Background = ViRadio.IsChecked == true ? selectedBg : defaultBg;
        }

        private void OnLanguageRadioChecked(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            SelectedLanguage = GetCheckedLanguage();
            UpdateCardSelectionVisuals();
            // Live preview inside the dialog before confirming
            LocalizationService.ApplyLanguage(SelectedLanguage, persist: false);
            if (_isFirstRun)
            {
                Title = LocalizationService.Get("Str.Lang.FirstRunTitle");
            }
        }

        private void OnZhCardClick(object sender, MouseButtonEventArgs e) => ZhRadio.IsChecked = true;
        private void OnEnCardClick(object sender, MouseButtonEventArgs e) => EnRadio.IsChecked = true;
        private void OnViCardClick(object sender, MouseButtonEventArgs e) => ViRadio.IsChecked = true;

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            SelectedLanguage = GetCheckedLanguage();
            _confirmed = true;
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            _confirmed = false;
            LocalizationService.ApplyLanguage(_initialLanguage, persist: false);
            DialogResult = false;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (!_confirmed && !_isFirstRun)
            {
                LocalizationService.ApplyLanguage(_initialLanguage, persist: false);
            }
            base.OnClosed(e);
        }
    }
}
