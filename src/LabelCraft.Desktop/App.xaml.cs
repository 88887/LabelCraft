using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Localization;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;

namespace LabelCraft.Desktop
{
    public partial class App : Application
    {
        private SingleInstanceActivationService? _singleInstance;

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            base.OnStartup(e);

            var parsed = ShellCommandLineService.Parse(e.Args);
            if (parsed.Action == ShellCommandAction.RegisterShell)
            {
                var result = WindowsShellAssociationService.RegisterCurrentUser();
                Shutdown(result.Succeeded ? 0 : 1);
                return;
            }

            if (parsed.Action == ShellCommandAction.UnregisterShell)
            {
                var result = WindowsShellAssociationService.UnregisterCurrentUser();
                Shutdown(result.Succeeded ? 0 : 1);
                return;
            }

            var configService = new LocalAppConfigService();
            var persistedLanguage = configService.TryGetUiLanguage();
            if (!string.IsNullOrWhiteSpace(parsed.RequestedLanguage))
            {
                LocalizationService.ApplyLanguage(parsed.RequestedLanguage, persist: true, configService: configService);
            }
            else if (!string.IsNullOrWhiteSpace(persistedLanguage))
            {
                LocalizationService.ApplyLanguage(persistedLanguage, persist: false);
            }
            else
            {
                LocalizationService.ApplyLanguage(CoreLocalization.DefaultLanguage, persist: false);
            }

            var startupPaths = new List<string>(parsed.FilePaths);
            startupPaths.AddRange(parsed.RejectedArguments);

            if (parsed.ExceededArgumentLimit)
            {
                MessageBox.Show(
                    LocalizationService.Format("Str.Startup.MaxArgsExceeded", ShellCommandLineService.MaxArgumentCount),
                    LocalizationService.Get("Str.Startup.CannotOpenTemplate"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }

            var singleInstance = new SingleInstanceActivationService();
            if (!singleInstance.TryAcquirePrimaryInstance())
            {
                var forwarded = singleInstance.TryForwardToPrimaryInstance(startupPaths, out var forwardError);
                singleInstance.Dispose();
                if (!forwarded)
                {
                    MessageBox.Show(
                        forwardError ?? LocalizationService.Get("Str.Startup.ForwardFailed"),
                        LocalizationService.Get("Str.Startup.CannotOpenTemplate"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    Shutdown(1);
                    return;
                }
                Shutdown(0);
                return;
            }

            _singleInstance = singleInstance;

            if (LocalizationService.ShouldShowFirstRunLanguagePicker(
                    Program.IsVelopackFirstRun,
                    parsed.RequestedLanguage,
                    persistedLanguage))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var picker = new LanguageSelectionDialog(persistedLanguage ?? CoreLocalization.DefaultLanguage, isFirstRun: true);
                var chosen = picker.ShowDialog() == true ? picker.SelectedLanguage : CoreLocalization.DefaultLanguage;
                LocalizationService.ApplyLanguage(chosen, persist: true, configService: configService);
                ShutdownMode = ShutdownMode.OnMainWindowClose;
            }

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;

            if (startupPaths.Count > 0)
            {
                RoutedEventHandler? onLoaded = null;
                onLoaded = async (_, _) =>
                {
                    mainWindow.Loaded -= onLoaded;
                    await mainWindow.OpenExternalTemplateFilesAsync(startupPaths);
                };
                mainWindow.Loaded += onLoaded;
            }

            _singleInstance.StartListening(
                onActivationReceived: paths =>
                {
                    return Dispatcher.InvokeAsync(async () =>
                    {
                        if (MainWindow is MainWindow main)
                        {
                            main.ActivateAndBringToFront();
                            if (paths.Count > 0)
                            {
                                await main.OpenExternalTemplateFilesAsync(paths);
                            }
                        }
                    }).Task.Unwrap();
                },
                onInvalidPayload: reason =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (MainWindow is MainWindow main)
                        {
                            main.HandleInvalidSingleInstancePayload(reason);
                        }
                    });
                });

            mainWindow.Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                if (MainWindow is MainWindow main)
                {
                    main.HandleGlobalUiException(e.Exception);
                    e.Handled = true;
                    return;
                }
            }
            catch
            {
                // Ignore secondary failure inside fallback reporter.
            }
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            e.SetObserved();
            try
            {
                var ex = e.Exception?.Flatten().InnerException ?? e.Exception;
                if (ex != null && MainWindow is MainWindow main)
                {
                    Dispatcher.BeginInvoke(() => main.HandleGlobalUiException(ex));
                }
            }
            catch
            {
                // Keep background task errors from crashing the process.
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            DispatcherUnhandledException -= OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            try
            {
                _singleInstance?.Dispose();
                _singleInstance = null;
            }
            catch
            {
                // Ignore shutdown cleanup failures.
            }

            if (MainWindow is MainWindow main)
            {
                main.McpHostControllerForTest.Dispose();
            }
            base.OnExit(e);
        }
    }
}
