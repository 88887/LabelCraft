using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AutoLabel.Core.Configuration
{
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

    public sealed class LocalAppConfig
    {
        public Dictionary<string, string> TemplatePrinterBindings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> RecentTemplates { get; set; } = new List<string>();
        public McpServerSettings Mcp { get; set; } = new McpServerSettings();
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
    }
}
