using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using Velopack;
using Velopack.Sources;

namespace LabelCraft.Desktop.Services
{
    public enum AppUpdateStatusKind
    {
        Idle = 0,
        Disabled = 1,
        NotInstalled = 2,
        Checking = 3,
        UpToDate = 4,
        UpdateAvailable = 5,
        Downloading = 6,
        ReadyToRestart = 7,
        Failed = 8
    }

    public sealed class AppUpdateCheckResult
    {
        public AppUpdateStatusKind Status { get; init; }
        public string CurrentVersion { get; init; } = string.Empty;
        public string? TargetVersion { get; init; }
        public string? ReleaseNotesSummary { get; init; }
        public string Message { get; init; } = string.Empty;
        public string? MessageKey { get; init; }
        public object?[]? MessageArgs { get; init; }
        public string SourceLabel { get; init; } = string.Empty;
        public bool IsInstalled { get; init; }
        public bool IsSilentBackground { get; init; }
    }

    public sealed class AppUpdateRestartGuardResult
    {
        public bool CanRestart { get; init; }
        public string Message { get; init; } = string.Empty;
        public string? MessageKey { get; init; }
        public object?[]? MessageArgs { get; init; }
    }

    public sealed class ResolvedUpdateSource
    {
        public bool IsValid { get; init; }
        public bool IsDisabled { get; init; }
        public AppUpdateSourceMode Mode { get; init; }
        public string SourceLabel { get; init; } = string.Empty;
        public string? ErrorMessage { get; init; }
        public IUpdateSource? VelopackSource { get; init; }
    }

    public sealed class EngineUpdateCheckOutput
    {
        public bool IsInstalled { get; init; }
        public string? CurrentVersion { get; init; }
        public bool HasUpdate { get; init; }
        public string? TargetVersion { get; init; }
        public string? ReleaseNotesSummary { get; init; }
        public object? NativeHandle { get; init; }
    }

    public interface IAppUpdateEngine
    {
        Task<EngineUpdateCheckOutput> CheckForUpdatesAsync(ResolvedUpdateSource source, CancellationToken ct);
        Task DownloadUpdatesAsync(ResolvedUpdateSource source, object nativeHandle, Action<int>? onProgress, CancellationToken ct);
        void ApplyUpdatesAndRestart(ResolvedUpdateSource source, object nativeHandle);
    }

    public sealed class VelopackAppUpdateEngine : IAppUpdateEngine
    {
        private sealed class NativeUpdateContext
        {
            public required UpdateManager Manager { get; init; }
            public required UpdateInfo UpdateInfo { get; init; }
        }

        public async Task<EngineUpdateCheckOutput> CheckForUpdatesAsync(ResolvedUpdateSource source, CancellationToken ct)
        {
            if (source.VelopackSource == null)
            {
                throw new InvalidOperationException("更新源未初始化。");
            }

            ct.ThrowIfCancellationRequested();
            var manager = new UpdateManager(source.VelopackSource);
            if (!manager.IsInstalled)
            {
                return new EngineUpdateCheckOutput
                {
                    IsInstalled = false,
                    CurrentVersion = AppUpdateService.GetCurrentProductVersion(),
                    HasUpdate = false
                };
            }

            var info = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var currentVersion = manager.CurrentVersion?.ToString() ?? AppUpdateService.GetCurrentProductVersion();
            if (info == null)
            {
                return new EngineUpdateCheckOutput
                {
                    IsInstalled = true,
                    CurrentVersion = currentVersion,
                    HasUpdate = false
                };
            }

            var notes = ExtractReleaseNotesSummary(info.TargetFullRelease?.NotesMarkdown);
            return new EngineUpdateCheckOutput
            {
                IsInstalled = true,
                CurrentVersion = currentVersion,
                HasUpdate = true,
                TargetVersion = info.TargetFullRelease?.Version?.ToString(),
                ReleaseNotesSummary = notes,
                NativeHandle = new NativeUpdateContext
                {
                    Manager = manager,
                    UpdateInfo = info
                }
            };
        }

        public async Task DownloadUpdatesAsync(
            ResolvedUpdateSource source,
            object nativeHandle,
            Action<int>? onProgress,
            CancellationToken ct)
        {
            if (nativeHandle is not NativeUpdateContext ctx)
            {
                throw new InvalidOperationException("未找到待下载的更新元数据，请重新检查更新。");
            }

            await ctx.Manager.DownloadUpdatesAsync(ctx.UpdateInfo, onProgress, ct).ConfigureAwait(false);
        }

        public void ApplyUpdatesAndRestart(ResolvedUpdateSource source, object nativeHandle)
        {
            if (nativeHandle is not NativeUpdateContext ctx)
            {
                throw new InvalidOperationException("未找到已下载的更新包，请重新检查并下载更新。");
            }

            ctx.Manager.ApplyUpdatesAndRestart(ctx.UpdateInfo.TargetFullRelease);
        }

        private static string? ExtractReleaseNotesSummary(string? markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown))
            {
                return null;
            }

            var trimmed = markdown.Trim();
            const int maxChars = 600;
            return trimmed.Length <= maxChars ? trimmed : trimmed.Substring(0, maxChars) + "...";
        }
    }

    public sealed class AppUpdateService
    {
        private readonly IAppUpdateEngine _engine;
        private ResolvedUpdateSource? _lastResolvedSource;
        private object? _pendingNativeHandle;
        private string? _pendingTargetVersion;
        private bool _isDownloaded;

        public AppUpdateService(IAppUpdateEngine? engine = null)
        {
            _engine = engine ?? new VelopackAppUpdateEngine();
        }

        public bool HasPendingUpdate => _pendingNativeHandle != null && !string.IsNullOrWhiteSpace(_pendingTargetVersion);
        public bool IsDownloaded => _isDownloaded;
        public string? PendingTargetVersion => _pendingTargetVersion;

        public static string GetCurrentProductVersion()
        {
            var assembly = typeof(AppUpdateService).Assembly;
            var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                var plusIndex = infoVersion.IndexOf('+');
                return plusIndex > 0 ? infoVersion.Substring(0, plusIndex) : infoVersion;
            }

            var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            if (!string.IsNullOrWhiteSpace(fileVersion))
            {
                return fileVersion;
            }

            return assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        }

        public static ResolvedUpdateSource ResolveSource(AppUpdateSettings? rawSettings)
        {
            var settings = AppUpdateSettings.Sanitize(rawSettings);
            if (!AppUpdateSettings.TryValidate(settings, out var error))
            {
                return new ResolvedUpdateSource
                {
                    IsValid = false,
                    Mode = settings.SourceMode,
                    SourceLabel = GetSourceDisplayLabel(settings.SourceMode),
                    ErrorMessage = error ?? "自动更新配置无效。"
                };
            }

            switch (settings.SourceMode)
            {
                case AppUpdateSourceMode.Disabled:
                    return new ResolvedUpdateSource
                    {
                        IsValid = true,
                        IsDisabled = true,
                        Mode = AppUpdateSourceMode.Disabled,
                        SourceLabel = GetSourceDisplayLabel(AppUpdateSourceMode.Disabled)
                    };

                case AppUpdateSourceMode.GitHub:
                {
                    var repoUrl = string.IsNullOrWhiteSpace(settings.GitHubRepositoryUrl)
                        ? AppUpdateSettings.DefaultGitHubRepositoryUrl
                        : settings.GitHubRepositoryUrl.Trim();
                    return new ResolvedUpdateSource
                    {
                        IsValid = true,
                        Mode = AppUpdateSourceMode.GitHub,
                        SourceLabel = GetSourceDisplayLabel(AppUpdateSourceMode.GitHub),
                        VelopackSource = new GithubSource(repoUrl, accessToken: null, prerelease: settings.IncludePrerelease)
                    };
                }

                case AppUpdateSourceMode.Http:
                    return new ResolvedUpdateSource
                    {
                        IsValid = true,
                        Mode = AppUpdateSourceMode.Http,
                        SourceLabel = GetSourceDisplayLabel(AppUpdateSourceMode.Http),
                        VelopackSource = new SimpleWebSource(settings.HttpFeedUrl.Trim())
                    };

                case AppUpdateSourceMode.LocalDirectory:
                    return new ResolvedUpdateSource
                    {
                        IsValid = true,
                        Mode = AppUpdateSourceMode.LocalDirectory,
                        SourceLabel = GetSourceDisplayLabel(AppUpdateSourceMode.LocalDirectory),
                        VelopackSource = new SimpleFileSource(new DirectoryInfo(settings.LocalFeedPath.Trim()))
                    };

                default:
                    return new ResolvedUpdateSource
                    {
                        IsValid = false,
                        Mode = settings.SourceMode,
                        SourceLabel = LocalizationService.Get("Str.UpdSvc.SourceUnknown"),
                        ErrorMessage = LocalizationService.Get("Str.UpdSvc.UnsupportedSource")
                    };
            }
        }

        public static string GetSourceDisplayLabel(AppUpdateSourceMode mode) => mode switch
        {
            AppUpdateSourceMode.GitHub => "GitHub Releases",
            AppUpdateSourceMode.Http => LocalizationService.Get("Str.UpdSvc.SourceHttp"),
            AppUpdateSourceMode.LocalDirectory => LocalizationService.Get("Str.UpdSvc.SourceLocal"),
            AppUpdateSourceMode.Disabled => LocalizationService.Get("Str.UpdSvc.SourceDisabled"),
            _ => LocalizationService.Get("Str.UpdSvc.SourceUnknown")
        };

        public static AppUpdateRestartGuardResult EvaluateRestartGuard(bool isPrinting, bool hasUnsavedChanges)
        {
            if (isPrinting)
            {
                return new AppUpdateRestartGuardResult
                {
                    CanRestart = false,
                    MessageKey = "Str.UpdSvc.GuardPrinting",
                    Message = LocalizationService.Get("Str.UpdSvc.GuardPrinting")
                };
            }

            if (hasUnsavedChanges)
            {
                return new AppUpdateRestartGuardResult
                {
                    CanRestart = false,
                    MessageKey = "Str.UpdSvc.GuardUnsaved",
                    Message = LocalizationService.Get("Str.UpdSvc.GuardUnsaved")
                };
            }

            return new AppUpdateRestartGuardResult
            {
                CanRestart = true,
                MessageKey = "Str.UpdSvc.GuardReady",
                Message = LocalizationService.Get("Str.UpdSvc.GuardReady")
            };
        }

        public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
            AppUpdateSettings? rawSettings,
            bool isSilentBackground = false,
            CancellationToken ct = default)
        {
            var currentVersion = GetCurrentProductVersion();
            var resolved = ResolveSource(rawSettings);
            if (!resolved.IsValid)
            {
                ClearPendingState();
                WriteSanitizedDiagnosticLog("check", $"mode={resolved.Mode} result=invalid-config");
                var isZh = string.Equals(LabelCraft.Core.Localization.CoreLocalization.CurrentLanguage, LabelCraft.Core.Localization.CoreLocalization.ChineseSimplified, StringComparison.OrdinalIgnoreCase);
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Failed,
                    CurrentVersion = currentVersion,
                    SourceLabel = resolved.SourceLabel,
                    MessageKey = isZh && !string.IsNullOrWhiteSpace(resolved.ErrorMessage) ? null : "Str.UpdSvc.InvalidConfig",
                    Message = isZh && !string.IsNullOrWhiteSpace(resolved.ErrorMessage)
                        ? resolved.ErrorMessage!
                        : LocalizationService.Get("Str.UpdSvc.InvalidConfig"),
                    IsSilentBackground = isSilentBackground
                };
            }

            if (resolved.IsDisabled)
            {
                ClearPendingState();
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Disabled,
                    CurrentVersion = currentVersion,
                    SourceLabel = resolved.SourceLabel,
                    MessageKey = "Str.UpdSvc.Disabled",
                    Message = LocalizationService.Get("Str.UpdSvc.Disabled"),
                    IsSilentBackground = isSilentBackground
                };
            }

            try
            {
                var output = await _engine.CheckForUpdatesAsync(resolved, ct).ConfigureAwait(false);
                var effectiveCurrent = string.IsNullOrWhiteSpace(output.CurrentVersion)
                    ? currentVersion
                    : output.CurrentVersion!;

                if (!output.IsInstalled)
                {
                    ClearPendingState();
                    WriteSanitizedDiagnosticLog("check", $"mode={resolved.Mode} result=not-installed");
                    return new AppUpdateCheckResult
                    {
                        Status = AppUpdateStatusKind.NotInstalled,
                        CurrentVersion = effectiveCurrent,
                        SourceLabel = resolved.SourceLabel,
                        IsInstalled = false,
                        MessageKey = "Str.UpdSvc.NotInstalled",
                        Message = LocalizationService.Get("Str.UpdSvc.NotInstalled"),
                        IsSilentBackground = isSilentBackground
                    };
                }

                if (!output.HasUpdate || string.IsNullOrWhiteSpace(output.TargetVersion))
                {
                    ClearPendingState();
                    WriteSanitizedDiagnosticLog("check", $"mode={resolved.Mode} result=up-to-date version={effectiveCurrent}");
                    return new AppUpdateCheckResult
                    {
                        Status = AppUpdateStatusKind.UpToDate,
                        CurrentVersion = effectiveCurrent,
                        SourceLabel = resolved.SourceLabel,
                        IsInstalled = true,
                        MessageKey = "Str.UpdSvc.UpToDate",
                        MessageArgs = new object?[] { effectiveCurrent },
                        Message = LocalizationService.Format("Str.UpdSvc.UpToDate", effectiveCurrent),
                        IsSilentBackground = isSilentBackground
                    };
                }

                _lastResolvedSource = resolved;
                _pendingNativeHandle = output.NativeHandle;
                _pendingTargetVersion = output.TargetVersion;
                _isDownloaded = false;

                WriteSanitizedDiagnosticLog("check", $"mode={resolved.Mode} result=update-available target={output.TargetVersion}");
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.UpdateAvailable,
                    CurrentVersion = effectiveCurrent,
                    TargetVersion = output.TargetVersion,
                    ReleaseNotesSummary = output.ReleaseNotesSummary,
                    SourceLabel = resolved.SourceLabel,
                    IsInstalled = true,
                    MessageKey = "Str.UpdSvc.UpdateAvailable",
                    MessageArgs = new object?[] { output.TargetVersion, effectiveCurrent },
                    Message = LocalizationService.Format("Str.UpdSvc.UpdateAvailable", output.TargetVersion, effectiveCurrent),
                    IsSilentBackground = isSilentBackground
                };
            }
            catch (OperationCanceledException)
            {
                WriteSanitizedDiagnosticLog("check", $"mode={resolved.Mode} result=cancelled");
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Idle,
                    CurrentVersion = currentVersion,
                    SourceLabel = resolved.SourceLabel,
                    MessageKey = "Str.UpdSvc.CheckCancelled",
                    Message = LocalizationService.Get("Str.UpdSvc.CheckCancelled"),
                    IsSilentBackground = isSilentBackground
                };
            }
            catch (Exception ex)
            {
                ClearPendingState();
                var errKey = GetSanitizedExceptionMessageKey(ex, resolved.Mode);
                WriteSanitizedDiagnosticLog("check", $"mode={resolved.Mode} result=failed errorType={ex.GetType().Name}");
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Failed,
                    CurrentVersion = currentVersion,
                    SourceLabel = resolved.SourceLabel,
                    MessageKey = errKey,
                    Message = LocalizationService.Get(errKey),
                    IsSilentBackground = isSilentBackground
                };
            }
        }

        public async Task<AppUpdateCheckResult> DownloadPendingUpdateAsync(
            Action<int>? onProgress = null,
            CancellationToken ct = default)
        {
            var currentVersion = GetCurrentProductVersion();
            if (_lastResolvedSource == null || _pendingNativeHandle == null || string.IsNullOrWhiteSpace(_pendingTargetVersion))
            {
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Failed,
                    CurrentVersion = currentVersion,
                    MessageKey = "Str.UpdSvc.NoPendingDownload",
                    Message = LocalizationService.Get("Str.UpdSvc.NoPendingDownload")
                };
            }

            try
            {
                await _engine.DownloadUpdatesAsync(_lastResolvedSource, _pendingNativeHandle, onProgress, ct).ConfigureAwait(false);
                _isDownloaded = true;
                WriteSanitizedDiagnosticLog("download", $"mode={_lastResolvedSource.Mode} target={_pendingTargetVersion} result=ready");
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.ReadyToRestart,
                    CurrentVersion = currentVersion,
                    TargetVersion = _pendingTargetVersion,
                    SourceLabel = _lastResolvedSource.SourceLabel,
                    IsInstalled = true,
                    MessageKey = "Str.UpdSvc.DownloadedReady",
                    MessageArgs = new object?[] { _pendingTargetVersion },
                    Message = LocalizationService.Format("Str.UpdSvc.DownloadedReady", _pendingTargetVersion)
                };
            }
            catch (OperationCanceledException)
            {
                WriteSanitizedDiagnosticLog("download", $"mode={_lastResolvedSource.Mode} result=cancelled");
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.UpdateAvailable,
                    CurrentVersion = currentVersion,
                    TargetVersion = _pendingTargetVersion,
                    SourceLabel = _lastResolvedSource.SourceLabel,
                    IsInstalled = true,
                    MessageKey = "Str.UpdSvc.DownloadCancelled",
                    Message = LocalizationService.Get("Str.UpdSvc.DownloadCancelled")
                };
            }
            catch (Exception ex)
            {
                var errKey = GetSanitizedExceptionMessageKey(ex, _lastResolvedSource.Mode);
                WriteSanitizedDiagnosticLog("download", $"mode={_lastResolvedSource.Mode} result=failed errorType={ex.GetType().Name}");
                return new AppUpdateCheckResult
                {
                    Status = AppUpdateStatusKind.Failed,
                    CurrentVersion = currentVersion,
                    TargetVersion = _pendingTargetVersion,
                    SourceLabel = _lastResolvedSource.SourceLabel,
                    IsInstalled = true,
                    MessageKey = errKey,
                    Message = LocalizationService.Get(errKey)
                };
            }
        }

        public AppUpdateRestartGuardResult TryApplyUpdateAndRestart(bool isPrinting, bool hasUnsavedChanges)
        {
            var guard = EvaluateRestartGuard(isPrinting, hasUnsavedChanges);
            if (!guard.CanRestart)
            {
                WriteSanitizedDiagnosticLog("restart", $"blocked printing={isPrinting} unsaved={hasUnsavedChanges}");
                return guard;
            }

            if (!_isDownloaded || _lastResolvedSource == null || _pendingNativeHandle == null)
            {
                return new AppUpdateRestartGuardResult
                {
                    CanRestart = false,
                    MessageKey = "Str.UpdSvc.NotDownloaded",
                    Message = LocalizationService.Get("Str.UpdSvc.NotDownloaded")
                };
            }

            try
            {
                WriteSanitizedDiagnosticLog("restart", $"applying target={_pendingTargetVersion ?? "unknown"}");
                _engine.ApplyUpdatesAndRestart(_lastResolvedSource, _pendingNativeHandle);
                return new AppUpdateRestartGuardResult
                {
                    CanRestart = true,
                    MessageKey = "Str.UpdSvc.ApplyingRestart",
                    Message = LocalizationService.Get("Str.UpdSvc.ApplyingRestart")
                };
            }
            catch (Exception ex)
            {
                WriteSanitizedDiagnosticLog("restart", $"failed errorType={ex.GetType().Name}");
                return new AppUpdateRestartGuardResult
                {
                    CanRestart = false,
                    MessageKey = "Str.UpdSvc.ApplyFailed",
                    Message = LocalizationService.Get("Str.UpdSvc.ApplyFailed")
                };
            }
        }

        public void ClearPendingState()
        {
            _lastResolvedSource = null;
            _pendingNativeHandle = null;
            _pendingTargetVersion = null;
            _isDownloaded = false;
        }

        public static string GetSanitizedExceptionMessageKey(Exception ex, AppUpdateSourceMode mode)
        {
            return ex switch
            {
                HttpRequestException => mode == AppUpdateSourceMode.GitHub ? "Str.UpdSvc.ErrGitHub" : "Str.UpdSvc.ErrHttp",
                TaskCanceledException => "Str.UpdSvc.ErrTimeout",
                DirectoryNotFoundException or FileNotFoundException => "Str.UpdSvc.ErrNotFound",
                UnauthorizedAccessException => "Str.UpdSvc.ErrUnauthorized",
                IOException => "Str.UpdSvc.ErrIo",
                _ => "Str.UpdSvc.ErrGeneric"
            };
        }

        public static string SanitizeExceptionMessage(Exception ex, AppUpdateSourceMode mode)
        {
            return LocalizationService.Get(GetSanitizedExceptionMessageKey(ex, mode));
        }

        internal const long MaxDiagnosticLogBytes = 5 * 1024 * 1024;
        internal const int DiagnosticLogRetentionDays = 14;
        private static readonly object DiagnosticLogSync = new();

        public static void WriteSanitizedDiagnosticLog(string action, string summary)
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LabelCraft",
                "logs");
            WriteSanitizedDiagnosticLogToDirectory(logDir, action, summary, DateTime.Now);
        }

        internal static void WriteSanitizedDiagnosticLogToDirectory(
            string logDir,
            string action,
            string summary,
            DateTime timestamp,
            long maxFileBytes = MaxDiagnosticLogBytes,
            int retentionDays = DiagnosticLogRetentionDays)
        {
            try
            {
                lock (DiagnosticLogSync)
                {
                    Directory.CreateDirectory(logDir);
                    CleanupExpiredUpdaterLogs(logDir, timestamp, retentionDays);

                    var logFile = Path.Combine(logDir, $"updater-{timestamp:yyyyMMdd}.log");
                    if (File.Exists(logFile))
                    {
                        var info = new FileInfo(logFile);
                        if (info.Length >= maxFileBytes)
                        {
                            var archiveFile = Path.Combine(logDir, $"updater-{timestamp:yyyyMMdd}.1.log");
                            if (File.Exists(archiveFile))
                            {
                                File.Delete(archiveFile);
                            }
                            File.Move(logFile, archiveFile);
                        }
                    }

                    var safeSummary = (summary ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
                    var line = $"[{timestamp:yyyy-MM-dd HH:mm:ss}] [Update:{action}] {safeSummary}{Environment.NewLine}";
                    File.AppendAllText(logFile, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Diagnostic logging must never break app startup or printing.
            }
        }

        private static void CleanupExpiredUpdaterLogs(string logDir, DateTime now, int retentionDays)
        {
            if (retentionDays <= 0)
            {
                return;
            }

            var cutoff = now.Date.AddDays(-retentionDays);
            foreach (var file in Directory.GetFiles(logDir, "updater-*.log"))
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    // updater-YYYYMMDD or updater-YYYYMMDD.1
                    if (name.Length >= 16 &&
                        name.StartsWith("updater-", StringComparison.OrdinalIgnoreCase) &&
                        DateTime.TryParseExact(
                            name.Substring(8, 8),
                            "yyyyMMdd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None,
                            out var fileDate))
                    {
                        if (fileDate < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                }
                catch
                {
                    // Best-effort retention cleanup.
                }
            }
        }
    }
}
