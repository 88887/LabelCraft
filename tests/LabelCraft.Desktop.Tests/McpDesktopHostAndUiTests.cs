using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Desktop.Services;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class McpDesktopHostAndUiTests
    {
        private sealed class CapturingLogger : IDiagnosticLogger
        {
            public List<(string Category, string Code, string Message, Exception? Ex)> Errors { get; } = new();
            public List<(string Category, string Message)> Infos { get; } = new();

            public void LogInfo(string category, string message) => Infos.Add((category, message));

            public void LogError(string category, string errorCode, string message, Exception? exception = null)
                => Errors.Add((category, errorCode, message, exception));
        }

        private static int AllocateFreeLoopbackPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static void RunOnStaThread(Func<Task> asyncAction)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var frame = new DispatcherFrame();

                async void Execute()
                {
                    try
                    {
                        await asyncAction();
                    }
                    catch (Exception ex)
                    {
                        captured = ex;
                    }
                    finally
                    {
                        frame.Continue = false;
                    }
                }

                dispatcher.BeginInvoke(new Action(Execute));
                Dispatcher.PushFrame(frame);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        [Fact]
        public void TC_MCP_11_DualModeBadge_Ui09ToggleHotRestart_ReadOnlyGuard_AutoStartConflictAndExitRelease()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "LabelCraftDesktopMcp_" + Guid.NewGuid().ToString("N"));
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            var configPath = Path.Combine(tempRoot, "config.json");
            Directory.CreateDirectory(workspaceDir);

            try
            {
                RunOnStaThread(async () =>
                {
                    var logger = new CapturingLogger();
                    var configService = new LocalAppConfigService(configPath);
                    var port1 = AllocateFreeLoopbackPort();
                    var port2 = AllocateFreeLoopbackPort();

                    // 1. Default startup: Stopped, no port listening, badge visible in both Design Mode and Daily Print Mode
                    var win = new MainWindow(
                        configService: configService,
                        installedPrintersProvider: () => Array.Empty<string>(),
                        logger: logger,
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(win.IsDesignModeForTest);
                        Assert.Equal(McpHostState.Stopped, win.McpHostControllerForTest.CurrentStatus.State);
                        Assert.Equal(Visibility.Visible, win.McpStatusBadgeBtn.Visibility);
                        Assert.Equal("MCP 已关闭", win.McpStatusBadgeText.Text);

                        // Switch to Daily Print Mode (UI-01) -> badge remains visible and clickable
                        win.SetDesignMode(false);
                        Assert.False(win.IsDesignModeForTest);
                        Assert.Equal(Visibility.Visible, win.McpStatusBadgeBtn.Visibility);
                        Assert.Equal("MCP 已关闭", win.McpStatusBadgeText.Text);

                        // 2. Open UI-09 in Daily Print Mode, configure workspace + port1, enable service
                        string? copiedText = null;
                        var dlg = win.CreateMcpSettingsDialogForTest(text => copiedText = text);
                        dlg.WorkspaceRootBox.Text = workspaceDir;
                        dlg.PortBox.Text = port1.ToString();
                        dlg.EnableMcpToggle.IsChecked = true;
                        Assert.True(dlg.ApplyCurrentInputs());

                        Assert.Equal(McpHostState.Running, win.McpHostControllerForTest.CurrentStatus.State);
                        Assert.Equal($"MCP 运行中 · {port1}", win.McpStatusBadgeText.Text);
                        Assert.Contains($"http://127.0.0.1:{port1}/mcp", dlg.StatusPillText.Text, StringComparison.Ordinal);

                        // Verify live HTTP MCP request works
                        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                        using (var initResp = await http.PostAsync(
                            $"http://127.0.0.1:{port1}/mcp",
                            new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json")))
                        {
                            Assert.Equal(HttpStatusCode.OK, initResp.StatusCode);
                            var body = await initResp.Content.ReadAsStringAsync();
                            Assert.Contains("create_label", body, StringComparison.Ordinal);
                            Assert.Contains("print_label", body, StringComparison.Ordinal);
                        }

                        // Verify copy HTTP URL and stdio JSON buttons
                        dlg.CopyHttpUrlForTest();
                        Assert.Equal($"http://127.0.0.1:{port1}/mcp", copiedText);
                        dlg.CopyStdioJsonForTest();
                        Assert.NotNull(copiedText);
                        using (var stdioDoc = JsonDocument.Parse(copiedText!))
                        {
                            var srv = stdioDoc.RootElement.GetProperty("mcpServers").GetProperty("labelcraft");
                            Assert.Equal("LabelCraft.Mcp.exe", srv.GetProperty("command").GetString());
                            var args = srv.GetProperty("args").EnumerateArray().Select(e => e.GetString()).ToArray();
                            Assert.Equal(new[] { "--workspace-root", workspaceDir }, args);
                        }

                        // Verify Daily Print Mode read-only guard on template/canvas is completely unaffected
                        var countBefore = win.CurrentLoaded!.Template.Elements.Count;
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.Equal(countBefore, win.CurrentLoaded.Template.Elements.Count);
                        Assert.False(win.IsDesignModeForTest);

                        // Hot-restart to port2 via Save & Apply while running
                        dlg.PortBox.Text = port2.ToString();
                        dlg.AutoStartCheckBox.IsChecked = true;
                        Assert.True(dlg.ApplyCurrentInputs());
                        Assert.Equal(McpHostState.Running, win.McpHostControllerForTest.CurrentStatus.State);
                        Assert.Equal($"MCP 运行中 · {port2}", win.McpStatusBadgeText.Text);

                        using (var resp2 = await http.PostAsync(
                            $"http://127.0.0.1:{port2}/mcp",
                            new StringContent("""{"jsonrpc":"2.0","id":2,"method":"ping"}""", Encoding.UTF8, "application/json")))
                        {
                            Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
                        }

                        // Verify port1 was released
                        using (var checkPort1 = new TcpListener(IPAddress.Loopback, port1))
                        {
                            checkPort1.Start();
                            checkPort1.Stop();
                        }

                        // Manual toggle OFF stops server immediately
                        dlg.EnableMcpToggle.IsChecked = false;
                        Assert.True(dlg.ApplyCurrentInputs());
                        Assert.Equal(McpHostState.Stopped, win.McpHostControllerForTest.CurrentStatus.State);
                        Assert.Equal("MCP 已关闭", win.McpStatusBadgeText.Text);
                    }
                    finally
                    {
                        win.Close();
                    }

                    // 3. AutoStart=true restarts cleanly on new MainWindow, and closing window releases TCP port immediately
                    var port3 = AllocateFreeLoopbackPort();
                    configService.SaveMcpSettings(new McpServerSettings
                    {
                        Enabled = true,
                        AutoStart = true,
                        Port = port3,
                        WorkspaceRoot = workspaceDir
                    });

                    var winAuto = new MainWindow(
                        configService: configService,
                        installedPrintersProvider: () => Array.Empty<string>(),
                        logger: logger,
                        suppressModalDialogs: true);

                    Assert.Equal(McpHostState.Running, winAuto.McpHostControllerForTest.CurrentStatus.State);
                    Assert.Equal($"MCP 运行中 · {port3}", winAuto.McpStatusBadgeText.Text);

                    // Close MainWindow while running -> port3 MUST be released immediately
                    winAuto.Close();
                    Assert.Equal(McpHostState.Stopped, winAuto.McpHostControllerForTest.CurrentStatus.State);
                    using (var verifyReleased = new TcpListener(IPAddress.Loopback, port3))
                    {
                        verifyReleased.Start();
                        verifyReleased.Stop();
                    }

                    // 4. Port conflict on startup -> desktop starts without crashing, enters Faulted, logs error & shows sanitized hint
                    using (var blocker = new HttpListener())
                    {
                        blocker.Prefixes.Add($"http://127.0.0.1:{port3}/mcp/");
                        blocker.Start();

                        var conflictWin = new MainWindow(
                            configService: configService,
                            installedPrintersProvider: () => Array.Empty<string>(),
                            logger: logger,
                            suppressModalDialogs: true);
                        try
                        {
                            Assert.Equal(McpHostState.Faulted, conflictWin.McpHostControllerForTest.CurrentStatus.State);
                            Assert.Equal("MCP 异常", conflictWin.McpStatusBadgeText.Text);
                            Assert.Contains(logger.Errors, e => e.Category == "McpHost");

                            var conflictDlg = conflictWin.CreateMcpSettingsDialogForTest();
                            Assert.False(string.IsNullOrWhiteSpace(conflictDlg.CurrentErrorBannerText));
                            Assert.Contains(port3.ToString(), conflictDlg.CurrentErrorBannerText!, StringComparison.Ordinal);
                        }
                        finally
                        {
                            conflictWin.Close();
                            blocker.Stop();
                        }
                    }

                    // 5. Invalid/missing workspace root with AutoStart=true -> desktop starts without crashing, enters Faulted with sanitized message
                    var missingDir = Path.Combine(tempRoot, "does_not_exist");
                    configService.SaveMcpSettings(new McpServerSettings
                    {
                        Enabled = true,
                        AutoStart = true,
                        Port = port3,
                        WorkspaceRoot = missingDir
                    });

                    var invalidDirWin = new MainWindow(
                        configService: configService,
                        installedPrintersProvider: () => Array.Empty<string>(),
                        logger: logger,
                        suppressModalDialogs: true);
                    try
                    {
                        Assert.Equal(McpHostState.Faulted, invalidDirWin.McpHostControllerForTest.CurrentStatus.State);
                        Assert.Equal("MCP 异常", invalidDirWin.McpStatusBadgeText.Text);
                        var errMsg = invalidDirWin.McpHostControllerForTest.CurrentStatus.ErrorMessage ?? string.Empty;
                        Assert.False(string.IsNullOrWhiteSpace(errMsg));
                        Assert.DoesNotContain(missingDir, errMsg, StringComparison.OrdinalIgnoreCase);
                    }
                    finally
                    {
                        invalidDirWin.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }
}
