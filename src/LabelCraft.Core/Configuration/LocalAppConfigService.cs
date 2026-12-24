using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LabelCraft.Core.Configuration
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PrinterChannelOverride
    {
        Auto = 0,
        ZplRaw = 1,
        TsplRaw = 2,
        WindowsDriver = 3
    }

    public sealed class PrinterProfile
    {
        public PrinterChannelOverride ChannelOverride { get; set; } = PrinterChannelOverride.Auto;
        public double DeviceOffsetXMm { get; set; }
        public double DeviceOffsetYMm { get; set; }
        public int? DpiOverride { get; set; }
        public double? GapMmOverride { get; set; }

        public PrinterProfile Clone() => new PrinterProfile
        {
            ChannelOverride = ChannelOverride,
            DeviceOffsetXMm = DeviceOffsetXMm,
            DeviceOffsetYMm = DeviceOffsetYMm,
            DpiOverride = DpiOverride,
            GapMmOverride = GapMmOverride
        };

        public static PrinterProfile Sanitize(PrinterProfile? source)
        {
            if (source == null)
            {
                return new PrinterProfile();
            }

            var channel = Enum.IsDefined(typeof(PrinterChannelOverride), source.ChannelOverride)
                ? source.ChannelOverride
                : PrinterChannelOverride.Auto;

            var dx = IsFinite(source.DeviceOffsetXMm) ? source.DeviceOffsetXMm : 0.0;
            var dy = IsFinite(source.DeviceOffsetYMm) ? source.DeviceOffsetYMm : 0.0;
            int? dpi = source.DpiOverride.HasValue && source.DpiOverride.Value > 0 && source.DpiOverride.Value <= 2400
                ? source.DpiOverride.Value
                : (int?)null;
            double? gap = source.GapMmOverride.HasValue && IsFinite(source.GapMmOverride.Value) && source.GapMmOverride.Value >= 0.0 && source.GapMmOverride.Value <= 500.0
                ? source.GapMmOverride.Value
                : (double?)null;

            return new PrinterProfile
            {
                ChannelOverride = channel,
                DeviceOffsetXMm = dx,
                DeviceOffsetYMm = dy,
                DpiOverride = dpi,
                GapMmOverride = gap
            };
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }

    public sealed class LabelMediaPreset
    {
        public string Name { get; set; } = string.Empty;
        public double LabelWidthMm { get; set; } = 80.0;
        public double LabelHeightMm { get; set; } = 50.0;
        public int Rows { get; set; } = 1;
        public int Columns { get; set; } = 1;
        public double ColumnGapMm { get; set; }
        public double RowGapMm { get; set; }
        public double MarginLeftMm { get; set; }
        public double MarginRightMm { get; set; }
        public double MarginTopMm { get; set; }
        public double MarginBottomMm { get; set; }
        public Models.PageOrientation Orientation { get; set; } = Models.PageOrientation.Portrait;
        public Models.LabelPageShape LabelShape { get; set; } = Models.LabelPageShape.Rectangle;
        public double CornerRadiusMm { get; set; }
        public Models.PagePrintOrder PrintOrder { get; set; } = Models.PagePrintOrder.TopLeftHorizontal;

        [JsonIgnore]
        public bool IsBuiltIn { get; set; }

        public LabelMediaPreset Clone() => new LabelMediaPreset
        {
            Name = Name ?? string.Empty,
            LabelWidthMm = LabelWidthMm,
            LabelHeightMm = LabelHeightMm,
            Rows = Rows,
            Columns = Columns,
            ColumnGapMm = ColumnGapMm,
            RowGapMm = RowGapMm,
            MarginLeftMm = MarginLeftMm,
            MarginRightMm = MarginRightMm,
            MarginTopMm = MarginTopMm,
            MarginBottomMm = MarginBottomMm,
            Orientation = Orientation,
            LabelShape = LabelShape,
            CornerRadiusMm = CornerRadiusMm,
            PrintOrder = PrintOrder,
            IsBuiltIn = IsBuiltIn
        };

        public static bool TryValidate(LabelMediaPreset? preset, out string? errorMessage)
        {
            if (preset == null)
            {
                errorMessage = "耗材预设不能为空。";
                return false;
            }

            var trimmedName = (preset.Name ?? string.Empty).Trim();
            if (trimmedName.Length == 0)
            {
                errorMessage = "预设名称不能为空。";
                return false;
            }

            if (trimmedName.Length > 64)
            {
                errorMessage = "预设名称不能超过 64 个字符。";
                return false;
            }

            if (!IsFinitePositive(preset.LabelWidthMm) || !IsFinitePositive(preset.LabelHeightMm))
            {
                errorMessage = "预设单张宽高必须为大于 0 的有效数值（mm）。";
                return false;
            }

            if (preset.Rows < 1)
            {
                errorMessage = "预设行数必须为大于或等于 1 的整数。";
                return false;
            }

            if (preset.Columns < 1)
            {
                errorMessage = "预设列数必须为大于或等于 1 的整数。";
                return false;
            }

            if (!Enum.IsDefined(typeof(Models.PageOrientation), preset.Orientation) ||
                !Enum.IsDefined(typeof(Models.LabelPageShape), preset.LabelShape) ||
                !Enum.IsDefined(typeof(Models.PagePrintOrder), preset.PrintOrder))
            {
                errorMessage = "预设的方向、标签形状或打印顺序枚举值无效。";
                return false;
            }

            if (!IsFiniteNonNegative(preset.CornerRadiusMm) ||
                preset.CornerRadiusMm > Math.Min(preset.LabelWidthMm, preset.LabelHeightMm) / 2.0 + 1e-6)
            {
                errorMessage = "预设圆角半径必须为非负有效数值且不超过单张宽/高较小值的一半。";
                return false;
            }

            if (!IsFiniteNonNegative(preset.ColumnGapMm) ||
                !IsFiniteNonNegative(preset.RowGapMm) ||
                !IsFiniteNonNegative(preset.MarginLeftMm) ||
                !IsFiniteNonNegative(preset.MarginRightMm) ||
                !IsFiniteNonNegative(preset.MarginTopMm) ||
                !IsFiniteNonNegative(preset.MarginBottomMm))
            {
                errorMessage = "预设间距与底纸边距必须为大于或等于 0 的有效数值（mm）。";
                return false;
            }

            errorMessage = null;
            return true;
        }

        public static LabelMediaPreset? TrySanitize(LabelMediaPreset? source)
        {
            if (source == null || !TryValidate(source, out _))
            {
                return null;
            }

            return new LabelMediaPreset
            {
                Name = source.Name.Trim(),
                LabelWidthMm = source.LabelWidthMm,
                LabelHeightMm = source.LabelHeightMm,
                Rows = source.Rows,
                Columns = source.Columns,
                ColumnGapMm = source.ColumnGapMm,
                RowGapMm = source.RowGapMm,
                MarginLeftMm = source.MarginLeftMm,
                MarginRightMm = source.MarginRightMm,
                MarginTopMm = source.MarginTopMm,
                MarginBottomMm = source.MarginBottomMm,
                Orientation = source.Orientation,
                LabelShape = source.LabelShape,
                CornerRadiusMm = source.LabelShape == Models.LabelPageShape.RoundedRectangle ? source.CornerRadiusMm : 0.0,
                PrintOrder = source.PrintOrder,
                IsBuiltIn = false
            };
        }

        private static bool IsFinitePositive(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v > 0.0;
        private static bool IsFiniteNonNegative(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0.0;
    }
    public sealed class McpServerSettings
    {
        public const int DefaultPort = 18765;
        public const int MinPort = 1024;
        public const int MaxPort = 65535;

        public bool Enabled { get; set; }
        public bool AutoStart { get; set; }
        public int Port { get; set; } = DefaultPort;
        public string WorkspaceRoot { get; set; } = string.Empty;

        public static bool IsValidPort(int port) => port >= MinPort && port <= MaxPort;

        public McpServerSettings Clone() => new McpServerSettings
        {
            Enabled = Enabled,
            AutoStart = AutoStart,
            Port = Port,
            WorkspaceRoot = WorkspaceRoot ?? string.Empty
        };
    }

    public sealed class AiAssistantSettings
    {
        public const int DefaultTimeoutSeconds = 60;
        public const int MinTimeoutSeconds = 5;
        public const int MaxTimeoutSeconds = 300;

        public string EndpointUrl { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string ProtectedApiKey { get; set; } = string.Empty;
        public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;
        public bool IncludeCanvasSnapshotDefault { get; set; } = true;
        public bool ShowProcessingDetails { get; set; } = false;
        public string VerifiedConfigFingerprint { get; set; } = string.Empty;

        public static bool IsValidTimeoutSeconds(int seconds) =>
            seconds >= MinTimeoutSeconds && seconds <= MaxTimeoutSeconds;

        public static bool IsValidEndpointUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return true;
            }

            if (!Uri.TryCreate(url!.Trim(), UriKind.Absolute, out var uri))
            {
                return false;
            }

            return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(EndpointUrl) &&
            !string.IsNullOrWhiteSpace(Model) &&
            IsValidEndpointUrl(EndpointUrl);

        public string ComputeConnectionFingerprint()
        {
            if (!IsConfigured)
            {
                return string.Empty;
            }

            var normalizedEndpoint = (EndpointUrl ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
            var normalizedModel = (Model ?? string.Empty).Trim();
            var protectedKey = (ProtectedApiKey ?? string.Empty).Trim();
            var raw = $"{normalizedEndpoint}|{normalizedModel}|{protectedKey}";
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            return BitConverter.ToString(hash).Replace("-", string.Empty);
        }

        public bool IsConnectionVerified =>
            IsConfigured &&
            !string.IsNullOrWhiteSpace(VerifiedConfigFingerprint) &&
            string.Equals(VerifiedConfigFingerprint.Trim(), ComputeConnectionFingerprint(), StringComparison.OrdinalIgnoreCase);

        public AiAssistantSettings Clone() => new AiAssistantSettings
        {
            EndpointUrl = EndpointUrl ?? string.Empty,
            Model = Model ?? string.Empty,
            ProtectedApiKey = ProtectedApiKey ?? string.Empty,
            TimeoutSeconds = TimeoutSeconds,
            IncludeCanvasSnapshotDefault = IncludeCanvasSnapshotDefault,
            ShowProcessingDetails = ShowProcessingDetails,
            VerifiedConfigFingerprint = VerifiedConfigFingerprint ?? string.Empty
        };
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AppUpdateSourceMode
    {
        GitHub = 0,
        Http = 1,
        LocalDirectory = 2,
        Disabled = 3
    }

    public sealed class AppUpdateSettings
    {
        public const string DefaultGitHubRepositoryUrl = "https://github.com/88887/LabelCraft";
        public const string LegacyDefaultGitHubRepositoryUrl = "https://github.com/88887/AutoLabel";

        public AppUpdateSourceMode SourceMode { get; set; } = AppUpdateSourceMode.GitHub;
        public bool AutoCheckOnStartup { get; set; } = true;
        public string GitHubRepositoryUrl { get; set; } = DefaultGitHubRepositoryUrl;
        public string HttpFeedUrl { get; set; } = string.Empty;
        public string LocalFeedPath { get; set; } = string.Empty;
        public bool IncludePrerelease { get; set; } = false;

        public AppUpdateSettings Clone() => new AppUpdateSettings
        {
            SourceMode = SourceMode,
            AutoCheckOnStartup = AutoCheckOnStartup,
            GitHubRepositoryUrl = GitHubRepositoryUrl ?? string.Empty,
            HttpFeedUrl = HttpFeedUrl ?? string.Empty,
            LocalFeedPath = LocalFeedPath ?? string.Empty,
            IncludePrerelease = IncludePrerelease
        };

        public static AppUpdateSettings Sanitize(AppUpdateSettings? source)
        {
            if (source == null)
            {
                return new AppUpdateSettings();
            }

            var mode = Enum.IsDefined(typeof(AppUpdateSourceMode), source.SourceMode)
                ? source.SourceMode
                : AppUpdateSourceMode.GitHub;

            var repoUrl = (source.GitHubRepositoryUrl ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(repoUrl) ||
                string.Equals(repoUrl.TrimEnd('/'), LegacyDefaultGitHubRepositoryUrl, StringComparison.OrdinalIgnoreCase))
            {
                repoUrl = DefaultGitHubRepositoryUrl;
            }

            return new AppUpdateSettings
            {
                SourceMode = mode,
                AutoCheckOnStartup = source.AutoCheckOnStartup,
                GitHubRepositoryUrl = repoUrl,
                HttpFeedUrl = (source.HttpFeedUrl ?? string.Empty).Trim(),
                LocalFeedPath = (source.LocalFeedPath ?? string.Empty).Trim(),
                IncludePrerelease = source.IncludePrerelease
            };
        }

        public static bool TryValidate(AppUpdateSettings? settings, out string? errorMessage)
        {
            if (settings == null)
            {
                errorMessage = "更新配置不能为空。";
                return false;
            }

            if (!Enum.IsDefined(typeof(AppUpdateSourceMode), settings.SourceMode))
            {
                errorMessage = "更新源类型无效。";
                return false;
            }

            switch (settings.SourceMode)
            {
                case AppUpdateSourceMode.Disabled:
                    errorMessage = null;
                    return true;

                case AppUpdateSourceMode.GitHub:
                {
                    var repoUrl = string.IsNullOrWhiteSpace(settings.GitHubRepositoryUrl)
                        ? DefaultGitHubRepositoryUrl
                        : settings.GitHubRepositoryUrl!.Trim();
                    if (!IsValidHttpOrHttpsUrl(repoUrl, disallowQueryOrUserInfo: true, out var uri))
                    {
                        errorMessage = "GitHub 仓库地址必须为有效的 http:// 或 https:// 仓库 URL（不支持内嵌凭据或查询参数）。";
                        return false;
                    }

                    var segments = uri!.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length < 2)
                    {
                        errorMessage = "GitHub 仓库地址须包含所有者与仓库名（例如 https://github.com/owner/repo）。";
                        return false;
                    }

                    errorMessage = null;
                    return true;
                }

                case AppUpdateSourceMode.Http:
                {
                    var feedUrl = (settings.HttpFeedUrl ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(feedUrl) ||
                        !IsValidHttpOrHttpsUrl(feedUrl, disallowQueryOrUserInfo: false, out var uri))
                    {
                        errorMessage = "内网 HTTP 更新源必须为有效的 http:// 或 https:// 地址。";
                        return false;
                    }

                    if (!string.IsNullOrEmpty(uri!.UserInfo))
                    {
                        errorMessage = "内网 HTTP 更新源地址不允许内嵌用户名或密码。";
                        return false;
                    }

                    errorMessage = null;
                    return true;
                }

                case AppUpdateSourceMode.LocalDirectory:
                {
                    var path = (settings.LocalFeedPath ?? string.Empty).Trim();
                    if (!IsValidAbsoluteDirectoryPath(path))
                    {
                        errorMessage = "局域网共享目录或本地路径必须为有效的绝对路径（如 D:\\Updates\\LabelCraft 或 \\\\server\\share\\LabelCraft）。";
                        return false;
                    }

                    errorMessage = null;
                    return true;
                }

                default:
                    errorMessage = "更新源类型无效。";
                    return false;
            }
        }

        private static bool IsValidHttpOrHttpsUrl(string value, bool disallowQueryOrUserInfo, out Uri? parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(value) || ContainsControlChar(value))
            {
                return false;
            }

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                return false;
            }

            if (disallowQueryOrUserInfo && (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)))
            {
                return false;
            }

            parsed = uri;
            return true;
        }

        private static bool IsValidAbsoluteDirectoryPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || ContainsControlChar(value))
            {
                return false;
            }

            if (value.IndexOf('"') >= 0 || value.IndexOf('<') >= 0 || value.IndexOf('>') >= 0 ||
                value.IndexOf('|') >= 0 || value.IndexOf('*') >= 0 || value.IndexOf('?') >= 0)
            {
                return false;
            }

            if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var isUnc = value.StartsWith(@"\\", StringComparison.Ordinal);
            if (isUnc)
            {
                var uncParts = value.Substring(2).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                if (uncParts.Length < 2)
                {
                    return false;
                }
            }
            else
            {
                if (value.Length < 3 || !char.IsLetter(value[0]) || value[1] != ':' || (value[2] != '\\' && value[2] != '/'))
                {
                    return false;
                }
            }

            try
            {
                if (!Path.IsPathRooted(value))
                {
                    return false;
                }

                _ = Path.GetFullPath(value);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool ContainsControlChar(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsControl(value[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public sealed class LocalAppConfig
    {
        public Dictionary<string, string> TemplatePrinterBindings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> RecentTemplates { get; set; } = new List<string>();
        public McpServerSettings Mcp { get; set; } = new McpServerSettings();
        public AiAssistantSettings Ai { get; set; } = new AiAssistantSettings();
        public AppUpdateSettings Update { get; set; } = new AppUpdateSettings();
        public Dictionary<string, PrinterProfile> PrinterProfiles { get; set; } = new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);

        /// <summary>REQ-DES-11 (T2.13): optional custom file path for the global data source store; empty/null uses default %LocalAppData%\LabelCraft\global-data-sources.json.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GlobalDataSourceStorePath { get; set; }

        /// <summary>REQ-DES-01 (T2.20-P1): user-saved local thermal media presets (local machine only, never written to .albl).</summary>
        public List<LabelMediaPreset> CustomMediaPresets { get; set; } = new List<LabelMediaPreset>();

        /// <summary>REQ-I18N-01 (T2.33): optional UI language code (zh-CN / en-US / vi-VN); null means not yet configured.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? UiLanguage { get; set; }
    }

    public sealed class LocalAppConfigService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private readonly string _configFilePath;
        private readonly string? _legacyConfigFilePath;

        public LocalAppConfigService(string? configFilePath = null)
        {
            if (string.IsNullOrWhiteSpace(configFilePath))
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _configFilePath = Path.Combine(localAppData, "LabelCraft", "config.json");
                _legacyConfigFilePath = Path.Combine(localAppData, "AutoLabel", "config.json");
            }
            else
            {
                _configFilePath = configFilePath!;
                _legacyConfigFilePath = null;
            }
        }

        public string ConfigFilePath => _configFilePath;

        public LocalAppConfig Load()
        {
            if (!File.Exists(_configFilePath) && !string.IsNullOrWhiteSpace(_legacyConfigFilePath))
            {
                Storage.TemplateFileExtensions.TryMigrateLegacyFileIfNeeded(_configFilePath, _legacyConfigFilePath!);
            }

            if (!File.Exists(_configFilePath))
            {
                return new LocalAppConfig();
            }

            try
            {
                var json = File.ReadAllText(_configFilePath, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<LocalAppConfig>(json, JsonOptions);
                if (cfg == null)
                {
                    throw new Errors.LabelCraftException(
                        Errors.LabelCraftErrorCode.TemplateCorrupted,
                        "本地配置文件内容无效，请检查或重新生成本地配置文件。");
                }
                if (cfg.TemplatePrinterBindings == null)
                {
                    cfg.TemplatePrinterBindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                if (cfg.RecentTemplates == null)
                {
                    cfg.RecentTemplates = new List<string>();
                }
                if (cfg.Mcp == null)
                {
                    cfg.Mcp = new McpServerSettings();
                }
                if (cfg.Mcp.WorkspaceRoot == null)
                {
                    cfg.Mcp.WorkspaceRoot = string.Empty;
                }
                if (cfg.Ai == null)
                {
                    cfg.Ai = new AiAssistantSettings();
                }
                cfg.Ai.EndpointUrl ??= string.Empty;
                cfg.Ai.Model ??= string.Empty;
                cfg.Ai.ProtectedApiKey ??= string.Empty;
                if (!AiAssistantSettings.IsValidTimeoutSeconds(cfg.Ai.TimeoutSeconds))
                {
                    cfg.Ai.TimeoutSeconds = AiAssistantSettings.DefaultTimeoutSeconds;
                }
                cfg.Update = AppUpdateSettings.Sanitize(cfg.Update);
                var normalizedProfiles = new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);
                if (cfg.PrinterProfiles != null)
                {
                    foreach (var kv in cfg.PrinterProfiles)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                        normalizedProfiles[kv.Key.Trim()] = PrinterProfile.Sanitize(kv.Value);
                    }
                }
                cfg.PrinterProfiles = normalizedProfiles;
                cfg.GlobalDataSourceStorePath = string.IsNullOrWhiteSpace(cfg.GlobalDataSourceStorePath)
                    ? null
                    : cfg.GlobalDataSourceStorePath!.Trim();
                var normalizedPresets = new List<LabelMediaPreset>();
                var seenPresetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (cfg.CustomMediaPresets != null)
                {
                    foreach (var rawPreset in cfg.CustomMediaPresets)
                    {
                        var clean = LabelMediaPreset.TrySanitize(rawPreset);
                        if (clean == null) continue;
                        if (IsBuiltInMediaPresetName(clean.Name)) continue;
                        if (!seenPresetNames.Add(clean.Name)) continue;
                        normalizedPresets.Add(clean);
                    }
                }
                cfg.CustomMediaPresets = normalizedPresets;
                cfg.UiLanguage = Localization.CoreLocalization.NormalizeLanguageCode(cfg.UiLanguage);
                return cfg;
            }
            catch (Errors.LabelCraftException)
            {
                throw;
            }
            catch (Exception)
            {
                // Fail-closed: reject corrupted local config without exposing file paths.
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.TemplateCorrupted,
                    "本地配置文件已损坏或无法读取，请检查或重新生成本地配置文件。");
            }
        }

        public void Save(LocalAppConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            var dir = Path.GetDirectoryName(_configFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(config, JsonOptions);
            var fullPath = Path.GetFullPath(_configFilePath);
            var targetDir = Path.GetDirectoryName(fullPath);
            var tempPath = Path.Combine(
                string.IsNullOrEmpty(targetDir) ? "." : targetDir,
                $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    writer.Write(json);
                    writer.Flush();
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                {
                    File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, fullPath);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        public void RememberPrinterForTemplate(string templateKey, string printerName)
        {
            if (string.IsNullOrWhiteSpace(templateKey) || string.IsNullOrWhiteSpace(printerName)) return;
            var cfg = Load();
            cfg.TemplatePrinterBindings[templateKey] = printerName;
            Save(cfg);
        }

        public string? GetRememberedPrinter(string templateKey)
        {
            if (string.IsNullOrWhiteSpace(templateKey)) return null;
            var cfg = Load();
            return cfg.TemplatePrinterBindings.TryGetValue(templateKey, out var name) ? name : null;
        }

        public void RecordRecentTemplate(string templatePath, int maxCount = 8)
        {
            if (string.IsNullOrWhiteSpace(templatePath)) return;
            var cfg = Load();
            cfg.RecentTemplates.RemoveAll(p => string.Equals(p, templatePath, StringComparison.OrdinalIgnoreCase));
            cfg.RecentTemplates.Insert(0, templatePath);
            if (cfg.RecentTemplates.Count > maxCount)
            {
                cfg.RecentTemplates.RemoveRange(maxCount, cfg.RecentTemplates.Count - maxCount);
            }
            Save(cfg);
        }

        public void SaveMcpSettings(McpServerSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!McpServerSettings.IsValidPort(settings.Port))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    $"MCP 监听端口必须在 {McpServerSettings.MinPort} 到 {McpServerSettings.MaxPort} 之间。");
            }

            var cfg = Load();
            cfg.Mcp = new McpServerSettings
            {
                Enabled = settings.Enabled,
                AutoStart = settings.AutoStart,
                Port = settings.Port,
                WorkspaceRoot = (settings.WorkspaceRoot ?? string.Empty).Trim()
            };
            Save(cfg);
        }

        public void SaveAiSettings(AiAssistantSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!AiAssistantSettings.IsValidTimeoutSeconds(settings.TimeoutSeconds))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    $"AI 请求超时必须在 {AiAssistantSettings.MinTimeoutSeconds} 到 {AiAssistantSettings.MaxTimeoutSeconds} 秒之间。");
            }
            if (!AiAssistantSettings.IsValidEndpointUrl(settings.EndpointUrl))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    "AI 接口地址必须为有效的 http:// 或 https:// URL。");
            }

            var cfg = Load();
            cfg.Ai = new AiAssistantSettings
            {
                EndpointUrl = (settings.EndpointUrl ?? string.Empty).Trim(),
                Model = (settings.Model ?? string.Empty).Trim(),
                ProtectedApiKey = (settings.ProtectedApiKey ?? string.Empty).Trim(),
                TimeoutSeconds = settings.TimeoutSeconds,
                IncludeCanvasSnapshotDefault = settings.IncludeCanvasSnapshotDefault,
                ShowProcessingDetails = settings.ShowProcessingDetails,
                VerifiedConfigFingerprint = (settings.VerifiedConfigFingerprint ?? string.Empty).Trim()
            };
            Save(cfg);
        }

        public void SaveUpdateSettings(AppUpdateSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var sanitized = AppUpdateSettings.Sanitize(settings);
            if (!AppUpdateSettings.TryValidate(sanitized, out var error))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    error ?? "自动更新配置无效。");
            }

            var cfg = Load();
            cfg.Update = sanitized;
            Save(cfg);
        }

        public PrinterProfile? TryGetPrinterProfile(string? printerName)
        {
            if (string.IsNullOrWhiteSpace(printerName))
            {
                return null;
            }

            try
            {
                var cfg = Load();
                if (cfg.PrinterProfiles != null &&
                    cfg.PrinterProfiles.TryGetValue(printerName!.Trim(), out var profile) &&
                    profile != null)
                {
                    return PrinterProfile.Sanitize(profile);
                }
            }
            catch
            {
                // Do not block printing if optional local config cannot be read; fall back to auto detection.
            }

            return null;
        }

        public void SavePrinterProfile(string printerName, PrinterProfile profile)
        {
            if (string.IsNullOrWhiteSpace(printerName))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    "打印机名称不能为空。");
            }
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            var cfg = Load();
            cfg.PrinterProfiles ??= new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);
            cfg.PrinterProfiles[printerName.Trim()] = PrinterProfile.Sanitize(profile);
            Save(cfg);
        }

        public static IReadOnlyList<LabelMediaPreset> GetBuiltInMediaPresets() => new[]
        {
            new LabelMediaPreset { Name = "40×30", LabelWidthMm = 40.0, LabelHeightMm = 30.0, Columns = 1, IsBuiltIn = true },
            new LabelMediaPreset { Name = "60×40", LabelWidthMm = 60.0, LabelHeightMm = 40.0, Columns = 1, IsBuiltIn = true },
            new LabelMediaPreset { Name = "80×50", LabelWidthMm = 80.0, LabelHeightMm = 50.0, Columns = 1, IsBuiltIn = true },
            new LabelMediaPreset { Name = "100×60", LabelWidthMm = 100.0, LabelHeightMm = 60.0, Columns = 1, IsBuiltIn = true }
        };

        public static bool IsBuiltInMediaPresetName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            var trimmed = name!.Trim();
            foreach (var builtIn in GetBuiltInMediaPresets())
            {
                if (string.Equals(builtIn.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public IReadOnlyList<LabelMediaPreset> GetCustomMediaPresets()
        {
            var cfg = Load();
            var list = new List<LabelMediaPreset>();
            if (cfg.CustomMediaPresets != null)
            {
                foreach (var p in cfg.CustomMediaPresets)
                {
                    list.Add(p.Clone());
                }
            }

            return list;
        }

        public void SaveCustomMediaPreset(LabelMediaPreset preset)
        {
            if (!LabelMediaPreset.TryValidate(preset, out var error))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    error ?? "耗材预设参数无效。");
            }

            var clean = LabelMediaPreset.TrySanitize(preset)!;
            if (IsBuiltInMediaPresetName(clean.Name))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    $"预设名称「{clean.Name}」与内置耗材预设重名，请更换其他名称。");
            }

            var cfg = Load();
            cfg.CustomMediaPresets ??= new List<LabelMediaPreset>();
            foreach (var existing in cfg.CustomMediaPresets)
            {
                if (string.Equals(existing.Name, clean.Name, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Errors.LabelCraftException(
                        Errors.LabelCraftErrorCode.InvalidArgument,
                        $"已存在同名自定义预设「{clean.Name}」，请更换名称或先删除旧预设。");
                }
            }

            cfg.CustomMediaPresets.Add(clean);
            Save(cfg);
        }

        public bool DeleteCustomMediaPreset(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    "请选择要删除的自定义耗材预设。");
            }

            var trimmed = name!.Trim();
            if (IsBuiltInMediaPresetName(trimmed))
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    $"内置耗材预设「{trimmed}」不可删除。");
            }

            var cfg = Load();
            cfg.CustomMediaPresets ??= new List<LabelMediaPreset>();
            var removed = cfg.CustomMediaPresets.RemoveAll(
                p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                Save(cfg);
            }

            return removed;
        }

        public string? TryGetUiLanguage()
        {
            try
            {
                var cfg = Load();
                return Localization.CoreLocalization.NormalizeLanguageCode(cfg.UiLanguage);
            }
            catch
            {
                return null;
            }
        }

        public void SaveUiLanguage(string languageCode)
        {
            var normalized = Localization.CoreLocalization.NormalizeLanguageCode(languageCode);
            if (normalized == null)
            {
                throw new Errors.LabelCraftException(
                    Errors.LabelCraftErrorCode.InvalidArgument,
                    "不支持的界面语言代码，仅支持 zh-CN、en-US、vi-VN。");
            }

            var cfg = Load();
            cfg.UiLanguage = normalized;
            Save(cfg);
        }
    }
}
