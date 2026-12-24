using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering.Fonts;

namespace LabelCraft.Desktop.Services
{
    public enum McpHostState
    {
        Stopped,
        Running,
        Faulted
    }

    public sealed class McpHostStatusSnapshot
    {
        public McpHostState State { get; init; } = McpHostState.Stopped;
        public bool Enabled { get; init; }
        public bool AutoStart { get; init; }
        public int Port { get; init; } = McpServerSettings.DefaultPort;
        public string WorkspaceRoot { get; init; } = string.Empty;
        public string EndpointUrl => McpHostController.BuildHttpEndpointUrl(Port);
        public string? ErrorMessage { get; init; }
    }

    /// <summary>
    /// Manages the embedded loopback Streamable HTTP MCP server lifecycle, config persistence,
    /// and Stopped/Running/Faulted status transitions for LabelCraft.Desktop (REQ-MCP-05).
    /// </summary>
    public sealed class McpHostController : IDisposable
    {
        private readonly LocalAppConfigService _configService;
        private readonly IDiagnosticLogger _logger;
        private readonly ILabelTemplateRepository? _repository;
        private readonly ITemplateLockProvider? _lockProvider;
        private readonly IPrintBackend? _printBackend;
        private readonly IPrinterEnumerator? _printerEnumerator;
        private readonly IFontChecker? _fontChecker;
        private readonly IClock? _clock;
        private readonly object _sync = new object();

        private McpHttpServer? _server;
        private McpHostStatusSnapshot _currentStatus = new McpHostStatusSnapshot();
        private bool _disposed;

        public McpHostController(
            LocalAppConfigService configService,
            IDiagnosticLogger? logger = null,
            IPrintBackend? printBackend = null,
            IPrinterEnumerator? printerEnumerator = null,
            ILabelTemplateRepository? repository = null,
            ITemplateLockProvider? lockProvider = null,
            IFontChecker? fontChecker = null,
            IClock? clock = null)
        {
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _logger = logger ?? new FileDiagnosticLogger();
            _printBackend = printBackend;
            _printerEnumerator = printerEnumerator;
            _repository = repository;
            _lockProvider = lockProvider;
            _fontChecker = fontChecker;
            _clock = clock;
        }

        public event EventHandler<McpHostStatusSnapshot>? StatusChanged;

        public McpHostStatusSnapshot CurrentStatus
        {
            get
            {
                lock (_sync)
                {
                    return _currentStatus;
                }
            }
        }

        public static string BuildHttpEndpointUrl(int port)
        {
            var safePort = McpServerSettings.IsValidPort(port) ? port : McpServerSettings.DefaultPort;
            return $"http://127.0.0.1:{safePort}/mcp";
        }

        public static string BuildStdioConfigJson(string? workspaceRoot)
        {
            var trimmed = (workspaceRoot ?? string.Empty).Trim();
            object serverEntry = string.IsNullOrEmpty(trimmed)
                ? new { command = "LabelCraft.Mcp.exe" }
                : new { command = "LabelCraft.Mcp.exe", args = new[] { "--workspace-root", trimmed } };

            var payload = new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    ["labelcraft"] = serverEntry
                }
            };

            return JsonSerializer.Serialize(payload);
        }

        /// <summary>
        /// Loads persisted MCP settings on desktop startup. Never throws or blocks MainWindow startup.
        /// Starts listening only when AutoStart == true.
        /// </summary>
        public void InitializeOnStartup(LocalAppConfig? preloadedConfig = null)
        {
            McpServerSettings settings;
            try
            {
                var cfg = preloadedConfig ?? _configService.Load();
                settings = cfg.Mcp?.Clone() ?? new McpServerSettings();
            }
            catch (Exception ex)
            {
                _logger.LogError("McpHost", LabelCraftErrorCode.TemplateCorrupted.ToString(), "启动加载 MCP 本地配置失败。", ex);
                SetStatus(new McpHostStatusSnapshot
                {
                    State = McpHostState.Faulted,
                    Enabled = false,
                    AutoStart = false,
                    Port = McpServerSettings.DefaultPort,
                    WorkspaceRoot = string.Empty,
                    ErrorMessage = "本地配置文件损坏或无法读取，MCP 服务未启动。"
                });
                return;
            }

            if (!settings.AutoStart)
            {
                SetStatus(new McpHostStatusSnapshot
                {
                    State = McpHostState.Stopped,
                    Enabled = false,
                    AutoStart = false,
                    Port = McpServerSettings.IsValidPort(settings.Port) ? settings.Port : McpServerSettings.DefaultPort,
                    WorkspaceRoot = settings.WorkspaceRoot ?? string.Empty,
                    ErrorMessage = null
                });
                return;
            }

            // AutoStart is enabled: validate and try starting without blocking desktop startup.
            TryStartServerCore(settings.Port, settings.WorkspaceRoot ?? string.Empty, autoStart: true, persistConfig: false, out _);
        }

        /// <summary>
        /// Validates settings, persists config atomically, and starts/restarts/stops the loopback HTTP MCP server.
        /// </summary>
        public McpHostStatusSnapshot ApplySettingsAndToggle(
            bool enableService,
            bool autoStart,
            int port,
            string? workspaceRoot,
            out bool succeeded)
        {
            var trimmedRoot = (workspaceRoot ?? string.Empty).Trim();

            if (!McpServerSettings.IsValidPort(port))
            {
                succeeded = false;
                var msg = $"监听端口必须在 {McpServerSettings.MinPort} 到 {McpServerSettings.MaxPort} 之间。";
                _logger.LogError("McpHost", LabelCraftErrorCode.InvalidArgument.ToString(), msg);
                var current = CurrentStatus;
                return new McpHostStatusSnapshot
                {
                    State = current.State,
                    Enabled = current.Enabled,
                    AutoStart = current.AutoStart,
                    Port = current.Port,
                    WorkspaceRoot = current.WorkspaceRoot,
                    ErrorMessage = msg
                };
            }

            if (enableService || autoStart)
            {
                var guard = new WorkspacePathGuard(trimmedRoot);
                if (!guard.IsConfigured)
                {
                    succeeded = false;
                    var sanitized = McpErrorSanitizer.SanitizeMessage(
                        guard.InitErrorMessage,
                        "白名单目录无效，请选择本机固定磁盘 NTFS 目录。");
                    _logger.LogError("McpHost", LabelCraftErrorCode.InvalidArgument.ToString(), $"MCP 白名单目录校验失败：{sanitized}");
                    if (enableService)
                    {
                        StopServerInternal();
                        var faulted = new McpHostStatusSnapshot
                        {
                            State = McpHostState.Faulted,
                            Enabled = false,
                            AutoStart = autoStart,
                            Port = port,
                            WorkspaceRoot = trimmedRoot,
                            ErrorMessage = sanitized
                        };
                        SetStatus(faulted);
                        return faulted;
                    }

                    var current = CurrentStatus;
                    return new McpHostStatusSnapshot
                    {
                        State = current.State,
                        Enabled = current.Enabled,
                        AutoStart = current.AutoStart,
                        Port = current.Port,
                        WorkspaceRoot = current.WorkspaceRoot,
                        ErrorMessage = sanitized
                    };
                }
            }

            if (!enableService)
            {
                try
                {
                    _configService.SaveMcpSettings(new McpServerSettings
                    {
                        Enabled = false,
                        AutoStart = autoStart,
                        Port = port,
                        WorkspaceRoot = trimmedRoot
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError("McpHost", LabelCraftErrorCode.TemplateCorrupted.ToString(), "保存 MCP 配置失败。", ex);
                    succeeded = false;
                    var errSnap = new McpHostStatusSnapshot
                    {
                        State = McpHostState.Faulted,
                        Enabled = false,
                        AutoStart = autoStart,
                        Port = port,
                        WorkspaceRoot = trimmedRoot,
                        ErrorMessage = McpErrorSanitizer.SanitizeMessage(ex.Message, "保存本地配置失败。")
                    };
                    SetStatus(errSnap);
                    return errSnap;
                }

                StopServerInternal();
                var stopped = new McpHostStatusSnapshot
                {
                    State = McpHostState.Stopped,
                    Enabled = false,
                    AutoStart = autoStart,
                    Port = port,
                    WorkspaceRoot = trimmedRoot,
                    ErrorMessage = null
                };
                SetStatus(stopped);
                succeeded = true;
                return stopped;
            }

            return TryStartServerCore(port, trimmedRoot, autoStart, persistConfig: true, out succeeded);
        }

        public void Stop()
        {
            McpHostStatusSnapshot stopped;
            lock (_sync)
            {
                StopServerLocked();
                stopped = new McpHostStatusSnapshot
                {
                    State = McpHostState.Stopped,
                    Enabled = false,
                    AutoStart = _currentStatus.AutoStart,
                    Port = _currentStatus.Port,
                    WorkspaceRoot = _currentStatus.WorkspaceRoot,
                    ErrorMessage = null
                };
                _currentStatus = stopped;
            }

            StatusChanged?.Invoke(this, stopped);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                StopServerLocked();
                _currentStatus = new McpHostStatusSnapshot
                {
                    State = McpHostState.Stopped,
                    Enabled = false,
                    AutoStart = _currentStatus.AutoStart,
                    Port = _currentStatus.Port,
                    WorkspaceRoot = _currentStatus.WorkspaceRoot,
                    ErrorMessage = null
                };
            }
        }

        private McpHostStatusSnapshot TryStartServerCore(
            int port,
            string workspaceRoot,
            bool autoStart,
            bool persistConfig,
            out bool succeeded)
        {
            if (!McpServerSettings.IsValidPort(port))
            {
                var msg = $"监听端口必须在 {McpServerSettings.MinPort} 到 {McpServerSettings.MaxPort} 之间。";
                _logger.LogError("McpHost", LabelCraftErrorCode.InvalidArgument.ToString(), msg);
                StopServerInternal();
                var faulted = new McpHostStatusSnapshot
                {
                    State = McpHostState.Faulted,
                    Enabled = false,
                    AutoStart = autoStart,
                    Port = McpServerSettings.DefaultPort,
                    WorkspaceRoot = workspaceRoot,
                    ErrorMessage = msg
                };
                SetStatus(faulted);
                succeeded = false;
                return faulted;
            }

            var pathGuard = new WorkspacePathGuard(workspaceRoot);
            if (!pathGuard.IsConfigured)
            {
                var sanitized = McpErrorSanitizer.SanitizeMessage(
                    pathGuard.InitErrorMessage,
                    "白名单目录无效，请选择本机固定磁盘 NTFS 目录。");
                _logger.LogError("McpHost", LabelCraftErrorCode.InvalidArgument.ToString(), $"MCP 启动前白名单目录校验失败：{sanitized}");
                StopServerInternal();
                var faulted = new McpHostStatusSnapshot
                {
                    State = McpHostState.Faulted,
                    Enabled = false,
                    AutoStart = autoStart,
                    Port = port,
                    WorkspaceRoot = workspaceRoot,
                    ErrorMessage = sanitized
                };
                SetStatus(faulted);
                succeeded = false;
                return faulted;
            }

            if (persistConfig)
            {
                try
                {
                    _configService.SaveMcpSettings(new McpServerSettings
                    {
                        Enabled = true,
                        AutoStart = autoStart,
                        Port = port,
                        WorkspaceRoot = workspaceRoot
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError("McpHost", LabelCraftErrorCode.TemplateCorrupted.ToString(), "保存 MCP 配置失败。", ex);
                    var faulted = new McpHostStatusSnapshot
                    {
                        State = McpHostState.Faulted,
                        Enabled = false,
                        AutoStart = autoStart,
                        Port = port,
                        WorkspaceRoot = workspaceRoot,
                        ErrorMessage = McpErrorSanitizer.SanitizeMessage(ex.Message, "保存本地配置失败。")
                    };
                    SetStatus(faulted);
                    succeeded = false;
                    return faulted;
                }
            }

            McpHttpServer? newServer = null;
            try
            {
                lock (_sync)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(McpHostController));
                    }

                    // Stop any previous listener cleanly before binding the (possibly same or new) port.
                    StopServerLocked();

                    var dispatcher = new McpLabelToolDispatcher(
                        pathGuard: pathGuard,
                        repository: _repository ?? new AlblTemplateRepository(),
                        lockProvider: _lockProvider ?? new CrossProcessTemplateLockProvider(),
                        fontChecker: _fontChecker,
                        printBackend: _printBackend,
                        printerEnumerator: _printerEnumerator,
                        clock: _clock,
                        logger: _logger);

                    newServer = new McpHttpServer(dispatcher, port, _logger);
                    newServer.Start();
                    _server = newServer;
                }

                var running = new McpHostStatusSnapshot
                {
                    State = McpHostState.Running,
                    Enabled = true,
                    AutoStart = autoStart,
                    Port = port,
                    WorkspaceRoot = workspaceRoot,
                    ErrorMessage = null
                };
                SetStatus(running);
                succeeded = true;
                return running;
            }
            catch (HttpListenerException ex)
            {
                try { newServer?.Dispose(); } catch { }
                _logger.LogError("McpHost", LabelCraftErrorCode.InternalError.ToString(), $"本机端口 {port} 启动 MCP HTTP 监听失败（可能端口已被占用）。", ex);
                var faulted = new McpHostStatusSnapshot
                {
                    State = McpHostState.Faulted,
                    Enabled = false,
                    AutoStart = autoStart,
                    Port = port,
                    WorkspaceRoot = workspaceRoot,
                    ErrorMessage = $"本机端口 {port} 已被占用或无法监听，请更换端口后重试。"
                };
                SetStatus(faulted);
                succeeded = false;
                return faulted;
            }
            catch (Exception ex)
            {
                try { newServer?.Dispose(); } catch { }
                _logger.LogError("McpHost", LabelCraftErrorCode.InternalError.ToString(), "启动本机 MCP HTTP 服务失败。", ex);
                var faulted = new McpHostStatusSnapshot
                {
                    State = McpHostState.Faulted,
                    Enabled = false,
                    AutoStart = autoStart,
                    Port = port,
                    WorkspaceRoot = workspaceRoot,
                    ErrorMessage = McpErrorSanitizer.SanitizeMessage(ex.Message, "启动本机 MCP 服务失败，请检查端口与目录设置。")
                };
                SetStatus(faulted);
                succeeded = false;
                return faulted;
            }
        }

        private void StopServerInternal()
        {
            lock (_sync)
            {
                StopServerLocked();
            }
        }

        private void StopServerLocked()
        {
            if (_server != null)
            {
                try { _server.Dispose(); } catch { }
                _server = null;
            }
        }

        private void SetStatus(McpHostStatusSnapshot snapshot)
        {
            lock (_sync)
            {
                _currentStatus = snapshot;
            }

            StatusChanged?.Invoke(this, snapshot);
        }
    }
}
