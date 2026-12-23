using System.Windows;

namespace AutoLabel.Desktop.Views
{
    public partial class ShortcutGuideDialog : Window
    {
        public ShortcutGuideDialog()
        {
            InitializeComponent();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
