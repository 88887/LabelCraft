using System.Windows;
using AutoLabel.Core.Configuration;

namespace AutoLabel.Desktop.Views
{
    public partial class AboutVersionDialog : Window
    {
        private readonly AppVersionSnapshot _snapshot;

        public AboutVersionDialog(AppVersionSnapshot snapshot)
        {
            InitializeComponent();
            _snapshot = snapshot;

            ProductNameText.Text = snapshot.ProductName;
            MainVersionText.Text = snapshot.ShortTag;
            FileVersionText.Text = snapshot.FileVersion;
            SchemaVersionText.Text = $".albl Schema v{snapshot.TemplateSchemaVersion}";
            RuntimeText.Text = $"{snapshot.FrameworkDescription} ({snapshot.ProcessArchitecture})";
            OsText.Text = snapshot.OsDescription;
            ComponentsList.ItemsSource = snapshot.Components;
        }

        private void OnCopyVersionClick(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_snapshot.ToClipboardSummary());
                CopyStatusText.Text = "已复制版本信息到剪贴板";
            }
            catch
            {
                CopyStatusText.Text = "复制失败，请重试";
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
