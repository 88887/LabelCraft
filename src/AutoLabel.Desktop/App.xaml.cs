using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace AutoLabel.Desktop
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            base.OnStartup(e);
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
            if (MainWindow is MainWindow main)
            {
                main.McpHostControllerForTest.Dispose();
            }
            base.OnExit(e);
        }
    }
}
