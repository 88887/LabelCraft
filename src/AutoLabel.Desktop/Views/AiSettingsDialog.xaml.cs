using System;
using System.Windows;
using System.Windows.Media;
using AutoLabel.Ai.Client;
using AutoLabel.Ai.Security;
using AutoLabel.Core.Configuration;
using AutoLabel.Core.Errors;

namespace AutoLabel.Desktop.Views
{
    public partial class AiSettingsDialog : Window
    {
        private readonly AiAssistantSettings _initialSettings;
        private readonly IAiChatClient _chatClient;
        private readonly ISecretProtector _secretProtector;

        public AiAssistantSettings? SavedSettings { get; private set; }

        public AiSettingsDialog(
            AiAssistantSettings currentSettings,
            IAiChatClient chatClient,
            ISecretProtector? secretProtector = null)
        {
            InitializeComponent();
            _initialSettings = (currentSettings ?? new AiAssistantSettings()).Clone();
            _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
            _secretProtector = secretProtector ?? DpapiSecretProtector.Instance;

            EndpointUrlBox.Text = _initialSettings.EndpointUrl;
            ModelNameBox.Text = _initialSettings.Model;
            TimeoutSecondsBox.Text = _initialSettings.TimeoutSeconds.ToString();
            IncludeCanvasSnapshotCheck.IsChecked = _initialSettings.IncludeCanvasSnapshotDefault;

            if (!string.IsNullOrWhiteSpace(_initialSettings.ProtectedApiKey))
            {
                StoredKeyHintText.Text = "已加密保存密钥（留空保持不变）";
            }
            else
            {
                StoredKeyHintText.Text = "未设置密钥";
                StoredKeyHintText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B"));
            }
        }

        private bool TryBuildCandidateSettings(out AiAssistantSettings settings, out string error)
        {
            settings = new AiAssistantSettings();
            error = string.Empty;

            var endpoint = (EndpointUrlBox.Text ?? string.Empty).Trim();
            var model = (ModelNameBox.Text ?? string.Empty).Trim();

            if (!AiAssistantSettings.IsValidEndpointUrl(endpoint))
            {
                error = "接口地址必须为有效的 http:// 或 https:// URL。";
                return false;
            }

            if (!int.TryParse((TimeoutSecondsBox.Text ?? string.Empty).Trim(), out var timeoutSec) ||
                !AiAssistantSettings.IsValidTimeoutSeconds(timeoutSec))
            {
                error = $"超时时间必须为 {AiAssistantSettings.MinTimeoutSeconds} 到 {AiAssistantSettings.MaxTimeoutSeconds} 之间的整数。";
                return false;
            }

            string protectedKey;
            if (ClearApiKeyCheck.IsChecked == true)
            {
                protectedKey = string.Empty;
            }
            else if (!string.IsNullOrWhiteSpace(ApiKeyPasswordBox.Password))
            {
                protectedKey = _secretProtector.Protect(ApiKeyPasswordBox.Password);
            }
            else
            {
                protectedKey = _initialSettings.ProtectedApiKey ?? string.Empty;
            }

            settings = new AiAssistantSettings
            {
                EndpointUrl = endpoint,
                Model = model,
                ProtectedApiKey = protectedKey,
                TimeoutSeconds = timeoutSec,
                IncludeCanvasSnapshotDefault = IncludeCanvasSnapshotCheck.IsChecked == true
            };
            return true;
        }

        private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
        {
            if (!TryBuildCandidateSettings(out var candidate, out var error))
            {
                ShowFeedback(error, isError: true);
                return;
            }

            if (!candidate.IsConfigured)
            {
                ShowFeedback("请先填写接口地址与模型名称后再测试连接。", isError: true);
                return;
            }

            TestConnectionBtn.IsEnabled = false;
            SaveAndApplyBtn.IsEnabled = false;
            ShowFeedback("正在测试与 AI 服务的连通性...", isError: false);

            try
            {
                var result = await _chatClient.TestConnectionAsync(candidate);
                ShowFeedback(result.Message, isError: !result.Succeeded);
            }
            catch (AutoLabelException ex)
            {
                ShowFeedback(AiDiagnosticSanitizer.SanitizeText(ex.Message, "连接测试失败。"), isError: true);
            }
            catch (Exception)
            {
                ShowFeedback("连接测试失败，请检查网络或配置。", isError: true);
            }
            finally
            {
                TestConnectionBtn.IsEnabled = true;
                SaveAndApplyBtn.IsEnabled = true;
            }
        }

        private void OnSaveAndApplyClick(object sender, RoutedEventArgs e)
        {
            if (!TryBuildCandidateSettings(out var candidate, out var error))
            {
                ShowFeedback(error, isError: true);
                return;
            }

            SavedSettings = candidate;
            DialogResult = true;
            Close();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void ShowFeedback(string message, bool isError)
        {
            FeedbackBanner.Visibility = Visibility.Visible;
            FeedbackText.Text = message;
            if (isError)
            {
                FeedbackBanner.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
                FeedbackBanner.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FECACA"));
                FeedbackText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B"));
            }
            else
            {
                FeedbackBanner.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0FDF4"));
                FeedbackBanner.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BBF7D0"));
                FeedbackText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));
            }
        }
    }
}
