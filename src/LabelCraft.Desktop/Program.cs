using System;
using LabelCraft.Desktop.Services;
using Velopack;

namespace LabelCraft.Desktop
{
    public static class Program
    {
        internal static bool IsVelopackFirstRun { get; private set; }

        [STAThread]
        public static int Main(string[] args)
        {
            VelopackApp.Build()
                .OnFirstRun(_ => IsVelopackFirstRun = true)
                .OnAfterInstallFastCallback(v => HandleLifecycleShellRegistration("after-install", v?.ToString(), register: true))
                .OnAfterUpdateFastCallback(v => HandleLifecycleShellRegistration("after-update", v?.ToString(), register: true))
                .OnBeforeUninstallFastCallback(v => HandleLifecycleShellRegistration("before-uninstall", v?.ToString(), register: false))
                .Run();

            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }

        internal static bool HandleLifecycleShellRegistration(
            string stage,
            string? version,
            bool register,
            Func<ShellAssociationResult>? actionOverride = null)
        {
            try
            {
                var result = actionOverride != null
                    ? actionOverride()
                    : register
                        ? WindowsShellAssociationService.RegisterCurrentUser()
                        : WindowsShellAssociationService.UnregisterCurrentUser();

                AppUpdateService.WriteSanitizedDiagnosticLog(
                    $"lifecycle:{stage}",
                    result.Succeeded
                        ? $"version={version ?? "unknown"} shell={(register ? "registered" : "unregistered")}"
                        : $"version={version ?? "unknown"} shell={(register ? "register-failed" : "unregister-failed")}");
                return result.Succeeded;
            }
            catch (Exception ex)
            {
                AppUpdateService.WriteSanitizedDiagnosticLog(
                    $"lifecycle:{stage}",
                    $"version={version ?? "unknown"} exception={ex.GetType().Name}");
                return false;
            }
        }
    }
}
