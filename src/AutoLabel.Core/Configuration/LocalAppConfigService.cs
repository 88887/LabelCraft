using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoLabel.Core.Configuration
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
            VerifiedConfigFingerprint = VerifiedConfigFingerprint ?? string.Empty
        };
    }

    public sealed class LocalAppConfig
    {
        public Dictionary<string, string> TemplatePrinterBindings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> RecentTemplates { get; set; } = new List<string>();
        public McpServerSettings Mcp { get; set; } = new McpServerSettings();
        public AiAssistantSettings Ai { get; set; } = new AiAssistantSettings();
        public Dictionary<string, PrinterProfile> PrinterProfiles { get; set; } = new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class LocalAppConfigService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private readonly string _configFilePath;

        public LocalAppConfigService(string? configFilePath = null)
        {
            _configFilePath = string.IsNullOrWhiteSpace(configFilePath)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoLabel", "config.json")
                : configFilePath!;
        }

        public string ConfigFilePath => _configFilePath;

        public LocalAppConfig Load()
        {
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
                    throw new Errors.AutoLabelException(
                        Errors.AutoLabelErrorCode.TemplateCorrupted,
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
                return cfg;
            }
            catch (Errors.AutoLabelException)
            {
                throw;
            }
            catch (Exception)
            {
                // Fail-closed: reject corrupted local config without exposing file paths.
                throw new Errors.AutoLabelException(
                    Errors.AutoLabelErrorCode.TemplateCorrupted,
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
                throw new Errors.AutoLabelException(
                    Errors.AutoLabelErrorCode.InvalidArgument,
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
                throw new Errors.AutoLabelException(
                    Errors.AutoLabelErrorCode.InvalidArgument,
                    $"AI 请求超时必须在 {AiAssistantSettings.MinTimeoutSeconds} 到 {AiAssistantSettings.MaxTimeoutSeconds} 秒之间。");
            }
            if (!AiAssistantSettings.IsValidEndpointUrl(settings.EndpointUrl))
            {
                throw new Errors.AutoLabelException(
                    Errors.AutoLabelErrorCode.InvalidArgument,
                    "AI 接口地址必须为有效的 http:// 或 https:// URL。");
            }

            var cfg = Load();
            cfg.Ai = new AiAssistantSettings
            {
                EndpointUrl = (settings.EndpointUrl ?? string.Empty).Trim(),
                Model = (settings.Model ?? string.Empty).Trim(),
                ProtectedApiKey = (settings.ProtectedApiKey ?? string.Empty).Trim(),
                TimeoutSeconds = settings.TimeoutSeconds,
                IncludeCanvasSnapshotDefault = settings.IncludeCanvasSnapshotDefault
            };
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
                throw new Errors.AutoLabelException(
                    Errors.AutoLabelErrorCode.InvalidArgument,
                    "打印机名称不能为空。");
            }
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            var cfg = Load();
            cfg.PrinterProfiles ??= new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);
            cfg.PrinterProfiles[printerName.Trim()] = PrinterProfile.Sanitize(profile);
            Save(cfg);
        }
    }
}
