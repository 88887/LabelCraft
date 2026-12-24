using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LabelCraft.Core.Configuration;
using LabelCraft.Desktop.Services;
using Microsoft.Win32;

namespace LabelCraft.Desktop.Views
{
    public partial class UpdateSettingsDialog : Window
    {
        private readonly LocalAppConfigService _configService;
        private readonly AppUpdateService _updateService;
        private readonly Func<bool> _isPrintingProvider;
        private readonly Func<bool> _hasUnsavedChangesProvider;
        private CancellationTokenSource? _activeOperationCts;

        public AppUpdateSettings? SavedSettings { get; private set; }
        public AppUpdateCheckResult? LatestCheckResult { get; private set; }

        public UpdateSettingsDialog(
            LocalAppConfigService configService,
            AppUpdateService updateService,
            Func<bool>? isPrintingProvider = null,
            Func<bool>? hasUnsavedChangesProvider = null,
            AppUpdateCheckResult? initialCheckResult = null)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));
            _isPrintingProvider = isPrintingProvider ?? (() => false);
            _hasUnsavedChangesProvider = hasUnsavedChangesProvider ?? (() => false);

            CurrentVersionText.Text = AppUpdateService.GetCurrentProductVersion();
            LoadSettingsToUi();

            if (initialCheckResult != null)
            {
                ApplyCheckResultToUi(initialCheckResult);
            }
            else if (_updateService.IsDownloaded && !string.IsNullOrWhiteSpace(_updateService.PendingTargetVersion))
            {
                ApplyCheckResultToUi(new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.ReadyToRestart,
                    CurrentVersion = AppUpdateService.GetCurrentProductVersion(),
                    TargetVersion = _updateService.PendingTargetVersion,
                    IsInstalled = true,
                    MessageKey = "Str.Upd.ReadyToRestartMsg",
                    MessageArgs = new object?[] { _updateService.PendingTargetVersion },
                    Message = LocalizationService.Format("Str.Upd.ReadyToRestartMsg", _updateService.PendingTargetVersion)
                });
            }

            Closed += (_, _) => CancelActiveOperation();
        }

        private void LoadSettingsToUi()
        {
            AppUpdateSettings settings;
            try
            {
                settings = AppUpdateSettings.Sanitize(_configService.Load().Update);
            }
            catch
            {
                settings = new AppUpdateSettings();
            }

            SelectModeInCombo(settings.SourceMode);
            GitHubRepoUrlBox.Text = string.IsNullOrWhiteSpace(settings.GitHubRepositoryUrl)
                ? AppUpdateSettings.DefaultGitHubRepositoryUrl
                : settings.GitHubRepositoryUrl;
            HttpFeedUrlBox.Text = settings.HttpFeedUrl;
            LocalFeedPathBox.Text = settings.LocalFeedPath;
            AutoCheckStartupCheck.IsChecked = settings.AutoCheckOnStartup;
            IncludePrereleaseCheck.IsChecked = settings.IncludePrerelease;
            UpdateSourcePanelsVisibility(settings.SourceMode);
        }

        private void SelectModeInCombo(AppUpdateSourceMode mode)
        {
            var tag = mode.ToString();
            foreach (var item in SourceModeCombo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    SourceModeCombo.SelectedItem = cbi;
                    return;
                }
            }

            SourceModeCombo.SelectedIndex = 0;
        }

        public AppUpdateSourceMode GetSelectedMode()
        {
            if (SourceModeCombo.SelectedItem is ComboBoxItem cbi &&
                Enum.TryParse<AppUpdateSourceMode>(cbi.Tag as string, ignoreCase: true, out var parsed))
            {
                return parsed;
            }

            return AppUpdateSourceMode.GitHub;
        }

        public AppUpdateSettings BuildSettingsFromUi()
        {
            return new AppUpdateSettings
            {
                SourceMode = GetSelectedMode(),
                AutoCheckOnStartup = AutoCheckStartupCheck.IsChecked == true,
                GitHubRepositoryUrl = (GitHubRepoUrlBox.Text ?? string.Empty).Trim(),
                HttpFeedUrl = (HttpFeedUrlBox.Text ?? string.Empty).Trim(),
                LocalFeedPath = (LocalFeedPathBox.Text ?? string.Empty).Trim(),
                IncludePrerelease = IncludePrereleaseCheck.IsChecked == true
            };
        }

        private void OnSourceModeSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded && GitHubSourcePanel == null)
            {
                return;
            }

            ClearValidationError();
            UpdateSourcePanelsVisibility(GetSelectedMode());
        }

        private void UpdateSourcePanelsVisibility(AppUpdateSourceMode mode)
        {
            if (GitHubSourcePanel == null || HttpSourcePanel == null || LocalDirSourcePanel == null || DisabledSourceHint == null)
            {
                return;
            }

            GitHubSourcePanel.Visibility = mode == AppUpdateSourceMode.GitHub ? Visibility.Visible : Visibility.Collapsed;
            HttpSourcePanel.Visibility = mode == AppUpdateSourceMode.Http ? Visibility.Visible : Visibility.Collapsed;
            LocalDirSourcePanel.Visibility = mode == AppUpdateSourceMode.LocalDirectory ? Visibility.Visible : Visibility.Collapsed;
            DisabledSourceHint.Visibility = mode == AppUpdateSourceMode.Disabled ? Visibility.Visible : Visibility.Collapsed;
            AutoCheckStartupCheck.IsEnabled = mode != AppUpdateSourceMode.Disabled;
            IncludePrereleaseCheck.IsEnabled = mode == AppUpdateSourceMode.GitHub;
        }

        private void OnBrowseLocalDirClick(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = LocalizationService.Get("Str.Upd.BrowseDirTitle"),
                Multiselect = false
            };

            if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                LocalFeedPathBox.Text = dialog.FolderName;
                ClearValidationError();
            }
        }

        private void OnSaveSettingsClick(object sender, RoutedEventArgs e)
        {
            TrySaveCurrentSettings(showSuccessFeedback: true);
        }

        public bool TrySaveCurrentSettings(bool showSuccessFeedback = true)
        {
            ClearValidationError();
            var candidate = BuildSettingsFromUi();
            if (!AppUpdateSettings.TryValidate(candidate, out var error))
            {
                ShowValidationError(LabelCraft.Core.Localization.CoreLocalization.CurrentLanguage == LabelCraft.Core.Localization.CoreLocalization.ChineseSimplified
                    ? (error ?? LocalizationService.Get("Str.Upd.InvalidConfig"))
                    : LocalizationService.Get("Str.Upd.InvalidConfig"));
                return false;
            }

            try
            {
                _configService.SaveUpdateSettings(candidate);
                SavedSettings = AppUpdateSettings.Sanitize(candidate);
                if (showSuccessFeedback)
                {
                    LocalizationService.SetLocalizedText(SaveFeedbackText, "Str.Upd.SavedFeedback");
                }
                return true;
            }
            catch (Exception ex)
            {
                ShowValidationError(LabelCraft.Core.Localization.CoreLocalization.LocalizeException(ex));
                return false;
            }
        }

        private async void OnCheckNowClick(object sender, RoutedEventArgs e)
        {
            await CheckUpdatesFromUiAsync();
        }

        public async Task<AppUpdateCheckResult> CheckUpdatesFromUiAsync()
        {
            ClearValidationError();
            HideGuardWarning();
            LocalizationService.ClearLocalizedText(SaveFeedbackText);

            var candidate = BuildSettingsFromUi();
            if (!AppUpdateSettings.TryValidate(candidate, out var error))
            {
                var localizedErr = LabelCraft.Core.Localization.CoreLocalization.CurrentLanguage == LabelCraft.Core.Localization.CoreLocalization.ChineseSimplified
                    ? (error ?? LocalizationService.Get("Str.Upd.InvalidConfigBeforeCheck"))
                    : LocalizationService.Get("Str.Upd.InvalidConfigBeforeCheck");
                ShowValidationError(localizedErr);
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Failed,
                    CurrentVersion = AppUpdateService.GetCurrentProductVersion(),
                    Message = localizedErr
                };
            }

            CancelActiveOperation();
            _activeOperationCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            SetBusyState(
                isBusy: true,
                statusBadgeKey: "Str.Upd.CheckingBadge",
                statusMessageKey: "Str.Upd.CheckingMessage");
            try
            {
                var result = await _updateService.CheckForUpdatesAsync(candidate, isSilentBackground: false, _activeOperationCts.Token);
                ApplyCheckResultToUi(result);
                return result;
            }
            finally
            {
                CheckNowBtn.IsEnabled = true;
            }
        }

        private async void OnDownloadUpdateClick(object sender, RoutedEventArgs e)
        {
            await DownloadPendingUpdateFromUiAsync();
        }

        public async Task<AppUpdateCheckResult> DownloadPendingUpdateFromUiAsync()
        {
            HideGuardWarning();
            CancelActiveOperation();
            _activeOperationCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));

            DownloadProgressPanel.Visibility = Visibility.Visible;
            DownloadProgressBar.Value = 0;
            DownloadProgressPercentText.Text = "0%";
            CheckNowBtn.IsEnabled = false;
            DownloadUpdateBtn.IsEnabled = false;
            SetBadgeKey("Str.Upd.DownloadingBadge", "#EFF6FF", "#93C5FD", "#1D4ED8");

            try
            {
                var result = await _updateService.DownloadPendingUpdateAsync(
                    progress => Dispatcher.BeginInvoke(() =>
                    {
                        var clamped = Math.Clamp(progress, 0, 100);
                        DownloadProgressBar.Value = clamped;
                        DownloadProgressPercentText.Text = $"{clamped}%";
                    }),
                    _activeOperationCts.Token);

                ApplyCheckResultToUi(result);
                return result;
            }
            finally
            {
                DownloadProgressPanel.Visibility = Visibility.Collapsed;
                CheckNowBtn.IsEnabled = true;
                DownloadUpdateBtn.IsEnabled = true;
            }
        }

        private void OnRestartUpdateClick(object sender, RoutedEventArgs e)
        {
            TryRestartToApplyUpdate();
        }

        public AppUpdateRestartGuardResult TryRestartToApplyUpdate()
        {
            HideGuardWarning();
            var isPrinting = _isPrintingProvider();
            var hasUnsaved = _hasUnsavedChangesProvider();
            var result = _updateService.TryApplyUpdateAndRestart(isPrinting, hasUnsaved);
            if (!result.CanRestart)
            {
                ShowGuardWarning(result.Message, result.MessageKey, result.MessageArgs);
            }

            return result;
        }

        private void ApplyCheckResultToUi(AppUpdateCheckResult result)
        {
            LatestCheckResult = result;
            if (!string.IsNullOrWhiteSpace(result.CurrentVersion))
            {
                CurrentVersionText.Text = result.CurrentVersion;
            }

            if (!string.IsNullOrWhiteSpace(result.MessageKey))
            {
                LocalizationService.SetLocalizedText(UpdateStatusMessageText, result.MessageKey!, result.MessageArgs ?? Array.Empty<object?>());
            }
            else
            {
                LocalizationService.ClearLocalizedText(UpdateStatusMessageText);
                UpdateStatusMessageText.Text = result.Message;
            }
            DownloadUpdateBtn.Visibility = Visibility.Collapsed;
            RestartUpdateBtn.Visibility = Visibility.Collapsed;

            if (!string.IsNullOrWhiteSpace(result.ReleaseNotesSummary))
            {
                if (string.IsNullOrWhiteSpace(result.TargetVersion))
                {
                    LocalizationService.SetLocalizedText(ReleaseNotesTitleText, "Str.Upd.ReleaseNotesDefault");
                }
                else
                {
                    LocalizationService.SetLocalizedText(ReleaseNotesTitleText, "Str.Upd.ReleaseNotesVersioned", result.TargetVersion);
                }
                ReleaseNotesBodyText.Text = result.ReleaseNotesSummary;
                ReleaseNotesCard.Visibility = Visibility.Visible;
            }
            else if (result.Status != AppUpdateStatusKind.ReadyToRestart)
            {
                ReleaseNotesCard.Visibility = Visibility.Collapsed;
            }

            switch (result.Status)
            {
                case AppUpdateStatusKind.UpToDate:
                    SetBadgeKey("Str.Upd.BadgeUpToDate", "#F0FDF4", "#86EFAC", "#15803D");
                    break;
                case AppUpdateStatusKind.UpdateAvailable:
                    SetBadgeKey("Str.Upd.BadgeAvailable", "#EFF6FF", "#93C5FD", "#1D4ED8", result.TargetVersion);
                    DownloadUpdateBtn.Visibility = Visibility.Visible;
                    break;
                case AppUpdateStatusKind.ReadyToRestart:
                    SetBadgeKey("Str.Upd.BadgeReadyToRestart", "#F0FDF4", "#86EFAC", "#15803D");
                    RestartUpdateBtn.Visibility = Visibility.Visible;
                    break;
                case AppUpdateStatusKind.NotInstalled:
                    SetBadgeKey("Str.Upd.BadgeNotInstalled", "#F1F5F9", "#CBD5E1", "#475569");
                    break;
                case AppUpdateStatusKind.Disabled:
                    SetBadgeKey("Str.Upd.BadgeDisabled", "#F1F5F9", "#CBD5E1", "#475569");
                    break;
                case AppUpdateStatusKind.Failed:
                    SetBadgeKey("Str.Upd.BadgeFailed", "#FFFBEB", "#FCD34D", "#B45309");
                    break;
                default:
                    SetBadgeKey("Str.Upd.BadgeReady", "#F1F5F9", "#CBD5E1", "#334155");
                    break;
            }
        }

        private void SetBusyState(bool isBusy, string statusBadgeKey, string statusMessageKey)
        {
            CheckNowBtn.IsEnabled = !isBusy;
            DownloadUpdateBtn.Visibility = Visibility.Collapsed;
            RestartUpdateBtn.Visibility = Visibility.Collapsed;
            LocalizationService.SetLocalizedText(UpdateStatusMessageText, statusMessageKey);
            SetBadgeKey(statusBadgeKey, "#EFF6FF", "#93C5FD", "#1D4ED8");
        }

        private void SetBadgeKey(string resourceKey, string bgHex, string borderHex, string fgHex, params object?[] args)
        {
            LocalizationService.SetLocalizedText(StatusBadgeText, resourceKey, args);
            StatusBadgeBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(borderHex));
            StatusBadgeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
        }

        private void ShowValidationError(string message)
        {
            ValidationErrorText.Text = message;
            ValidationErrorBanner.Visibility = Visibility.Visible;
            LocalizationService.ClearLocalizedText(SaveFeedbackText);
        }

        private void ClearValidationError()
        {
            ValidationErrorText.Text = string.Empty;
            ValidationErrorBanner.Visibility = Visibility.Collapsed;
        }

        private void ShowGuardWarning(string message, string? resourceKey = null, object?[]? args = null)
        {
            if (!string.IsNullOrWhiteSpace(resourceKey))
            {
                LocalizationService.SetLocalizedText(GuardWarningText, resourceKey!, args ?? Array.Empty<object?>());
            }
            else
            {
                LocalizationService.ClearLocalizedText(GuardWarningText);
                GuardWarningText.Text = message;
            }
            GuardWarningBanner.Visibility = Visibility.Visible;
        }

        private void HideGuardWarning()
        {
            LocalizationService.ClearLocalizedText(GuardWarningText);
            GuardWarningBanner.Visibility = Visibility.Collapsed;
        }

        private void CancelActiveOperation()
        {
            try
            {
                _activeOperationCts?.Cancel();
                _activeOperationCts?.Dispose();
            }
            catch
            {
            }
            finally
            {
                _activeOperationCts = null;
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
