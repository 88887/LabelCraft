using System;
using System.Windows;
using AutoLabel.Core.Configuration;

namespace AutoLabel.Desktop.Views
{
    public partial class AboutVersionDialog : Window
    {
        private readonly AppVersionSnapshot _snapshot;
        private readonly Action<string> _clipboardSetter;

        public AboutVersionDialog(AppVersionSnapshot snapshot, Action<string>? clipboardSetter = null)
        {
            InitializeComponent();
            _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            _clipboardSetter = clipboardSetter ?? Clipboard.SetText;

            ProductNameText.Text = _snapshot.ProductName;
            MainVersionText.Text = _snapshot.ShortTag;
            FileVersionText.Text = _snapshot.FileVersion;
            SchemaVersionText.Text = $".albl Schema v{_snapshot.TemplateSchemaVersion}";
            RuntimeText.Text = $"{_snapshot.FrameworkDescription} ({_snapshot.ProcessArchitecture})";
            OsText.Text = _snapshot.OsDescription;
            ComponentsList.ItemsSource = _snapshot.Components;
        }

        private void OnCopyVersionClick(object sender, RoutedEventArgs e)
        {
            try
            {
                _clipboardSetter(_snapshot.ToClipboardSummary());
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
