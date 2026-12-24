using System;
using System.Windows;
using LabelCraft.Core.Configuration;
using LabelCraft.Desktop.Services;

namespace LabelCraft.Desktop.Views
{
    public partial class AboutVersionDialog : Window
    {
        private readonly AppVersionSnapshot _snapshot;
        private readonly Action<string> _clipboardSetter;
        private readonly Action? _checkUpdatesAction;

        public AboutVersionDialog(
            AppVersionSnapshot snapshot,
            Action<string>? clipboardSetter = null,
            Action? checkUpdatesAction = null)
        {
            InitializeComponent();
            LocalizationService.AttachWindow(this);
            _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            _clipboardSetter = clipboardSetter ?? Clipboard.SetText;
            _checkUpdatesAction = checkUpdatesAction;

            ProductNameText.Text = _snapshot.ProductName;
            MainVersionText.Text = _snapshot.ShortTag;
            FileVersionText.Text = _snapshot.FileVersion;
            SchemaVersionText.Text = $".albl Schema v{_snapshot.TemplateSchemaVersion}";
            RuntimeText.Text = $"{_snapshot.FrameworkDescription} ({_snapshot.ProcessArchitecture})";
            OsText.Text = _snapshot.OsDescription;
            ComponentsList.ItemsSource = _snapshot.Components;
            CheckUpdatesBtn.Visibility = _checkUpdatesAction != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
        {
            var action = _checkUpdatesAction;
            Close();
            action?.Invoke();
        }

        private void OnCopyVersionClick(object sender, RoutedEventArgs e)
        {
            try
            {
                _clipboardSetter(_snapshot.ToClipboardSummary());
                CopyStatusText.Text = LocalizationService.Get("Str.About.CopySuccess");
            }
            catch
            {
                CopyStatusText.Text = LocalizationService.Get("Str.About.CopyFailed");
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
