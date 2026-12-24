using System.Windows;

namespace LabelCraft.Desktop.Views
{
    public partial class ShortcutGuideDialog : Window
    {
        public ShortcutGuideDialog()
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
