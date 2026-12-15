using System.Windows;

namespace AutoLabel.Desktop
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (MainWindow is MainWindow main)
            {
                main.McpHostControllerForTest.Dispose();
            }
            base.OnExit(e);
        }
    }
}
