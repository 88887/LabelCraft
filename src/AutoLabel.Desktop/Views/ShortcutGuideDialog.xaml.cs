using System.Windows;

namespace AutoLabel.Desktop.Views
{
    public partial class ShortcutGuideDialog : Window
    {
        public ShortcutGuideDialog()
        {
            InitializeComponent();
            AutoLabel.Desktop.Services.LocalizationService.AttachWindow(this);
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
