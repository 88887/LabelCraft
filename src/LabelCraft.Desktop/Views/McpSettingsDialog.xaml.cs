using System;
using System.Windows;
using System.Windows.Media;
using LabelCraft.Core.Configuration;
using LabelCraft.Desktop.Services;
using Microsoft.Win32;

namespace LabelCraft.Desktop.Views
{
    public partial class McpSettingsDialog : Window
    {
        private readonly McpHostController _controller;
        private readonly Action<string>? _clipboardWriter;
        private bool _isInitializing;

        public McpSettingsDialog(McpHostController controller, Action<string>? clipboardWriter = null)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _clipboardWriter = clipboardWriter;
            LoadFromSnapshot(_controller.CurrentStatus);
        }

        internal string CurrentHttpEndpointPreview => HttpEndpointBox.Text;
        internal string CurrentStdioConfigPreview => StdioConfigBox.Text;
        internal string? CurrentErrorBannerText => ErrorBanner.Visibility == Visibility.Visible ? ErrorBannerText.Text : null;

        private void LoadFromSnapshot(McpHostStatusSnapshot snapshot)
        {
            _isInitializing = true;
            try
            {
                EnableMcpToggle.IsChecked = snapshot.State == McpHostState.Running;
                AutoStartCheckBox.IsChecked = snapshot.AutoStart;
                WorkspaceRootBox.Text = snapshot.WorkspaceRoot ?? string.Empty;
                PortBox.Text = (McpServerSettings.IsValidPort(snapshot.Port) ? snapshot.Port : McpServerSettings.DefaultPort).ToString();
                RefreshStatusVisuals(snapshot);
                RefreshClientSnippets();
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private void RefreshStatusVisuals(McpHostStatusSnapshot snapshot)
        {
            switch (snapshot.State)
            {
                case McpHostState.Running:
                    StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCFCE7"));
                    StatusPillBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#86EFAC"));
                    StatusPillDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#16A34A"));
                    StatusPillText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));
                    StatusPillText.Text = LocalizationService.TranslateRuntimeText($"运行中 ({snapshot.EndpointUrl})");
                    break;
                case McpHostState.Faulted:
                    StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
                    StatusPillBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCA5A5"));
                    StatusPillDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));
                    StatusPillText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B"));
                    StatusPillText.Text = LocalizationService.TranslateRuntimeText("异常");
                    break;
                default:
                    StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F9"));
                    StatusPillBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1"));
                    StatusPillDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
                    StatusPillText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
                    StatusPillText.Text = LocalizationService.TranslateRuntimeText("已关闭");
                    break;
            }

            if (!string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                ErrorBannerText.Text = snapshot.ErrorMessage;
                ErrorBanner.Visibility = Visibility.Visible;
            }
            else
            {
                ErrorBannerText.Text = string.Empty;
                ErrorBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void RefreshClientSnippets()
        {
            var port = int.TryParse(PortBox.Text?.Trim(), out var parsed) && McpServerSettings.IsValidPort(parsed)
                ? parsed
                : McpServerSettings.DefaultPort;
            HttpEndpointBox.Text = McpHostController.BuildHttpEndpointUrl(port);
            StdioConfigBox.Text = McpHostController.BuildStdioConfigJson(WorkspaceRootBox.Text);
        }

        private void OnConfigInputChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            RefreshClientSnippets();
        }

        private void OnBrowseWorkspaceClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "选择 MCP 允许读写的本机固定 NTFS 目录",
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(WorkspaceRootBox.Text) && System.IO.Directory.Exists(WorkspaceRootBox.Text))
            {
                dlg.InitialDirectory = WorkspaceRootBox.Text;
            }

            if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                WorkspaceRootBox.Text = dlg.FolderName;
                RefreshClientSnippets();
            }
        }

        private void OnEnableMcpToggleClick(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            ApplyCurrentInputs();
        }

        private void OnSaveAndApplyClick(object sender, RoutedEventArgs e)
        {
            ApplyCurrentInputs();
        }

        internal bool ApplyCurrentInputs()
        {
            ActionFeedbackText.Text = string.Empty;

            if (!int.TryParse(PortBox.Text?.Trim(), out var port) || !McpServerSettings.IsValidPort(port))
            {
                var err = $"监听端口必须为 {McpServerSettings.MinPort} 到 {McpServerSettings.MaxPort} 之间的整数。";
                ErrorBannerText.Text = err;
                ErrorBanner.Visibility = Visibility.Visible;
                EnableMcpToggle.IsChecked = _controller.CurrentStatus.State == McpHostState.Running;
                return false;
            }

            var enableService = EnableMcpToggle.IsChecked == true;
            var autoStart = AutoStartCheckBox.IsChecked == true;
            var workspaceRoot = WorkspaceRootBox.Text ?? string.Empty;

            var snapshot = _controller.ApplySettingsAndToggle(enableService, autoStart, port, workspaceRoot, out var succeeded);
            _isInitializing = true;
            try
            {
                EnableMcpToggle.IsChecked = snapshot.State == McpHostState.Running;
                RefreshStatusVisuals(snapshot);
                RefreshClientSnippets();
            }
            finally
            {
                _isInitializing = false;
            }

            if (succeeded)
            {
                ActionFeedbackText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#15803D"));
                ActionFeedbackText.Text = snapshot.State == McpHostState.Running
                    ? $"已保存并启动（端口 {snapshot.Port}）"
                    : "已保存并停止服务";
            }

            return succeeded;
        }

        private void OnCopyHttpUrlClick(object sender, RoutedEventArgs e)
        {
            CopyTextToClipboard(HttpEndpointBox.Text, "已复制 Streamable HTTP 地址");
        }

        private void OnCopyStdioJsonClick(object sender, RoutedEventArgs e)
        {
            CopyTextToClipboard(StdioConfigBox.Text, "已复制 stdio JSON 配置");
        }

        internal void CopyHttpUrlForTest() => OnCopyHttpUrlClick(this, new RoutedEventArgs());
        internal void CopyStdioJsonForTest() => OnCopyStdioJsonClick(this, new RoutedEventArgs());

        private void CopyTextToClipboard(string text, string successMessage)
        {
            try
            {
                if (_clipboardWriter != null)
                {
                    _clipboardWriter(text);
                }
                else
                {
                    Clipboard.SetText(text);
                }
                ActionFeedbackText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#15803D"));
                ActionFeedbackText.Text = successMessage;
            }
            catch
            {
                ActionFeedbackText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B"));
                ActionFeedbackText.Text = "复制到剪贴板失败，请手动选择复制。";
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
