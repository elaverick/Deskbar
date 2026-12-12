using ManagedShell;
using System;
using System.Windows;

namespace Deskbar;

public partial class App : System.Windows.Application
{
    internal static ShellManager? Shell { get; private set; }
    private DeskbarWindow? _deskbar;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            Shell = new ShellManager();
            _deskbar = new DeskbarWindow(Shell);
            _deskbar.Show();
            if (Environment.GetEnvironmentVariable("DESKBAR_CAPTURE_PREFERENCES") == "1")
                _deskbar.Dispatcher.BeginInvoke(new Action(_deskbar.OpenPreferencesMenuForCapture), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            else if (Environment.GetEnvironmentVariable("DESKBAR_CAPTURE_APPLICATIONS") == "1")
                _deskbar.Dispatcher.BeginInvoke(new Action(_deskbar.OpenApplicationsMenuForCapture), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            else if (Environment.GetEnvironmentVariable("DESKBAR_CAPTURE_MENU") == "1")
                _deskbar.Dispatcher.BeginInvoke(new Action(_deskbar.OpenMenuForCapture), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Deskbar could not start.\n\n{ex.Message}", "Deskbar", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (Shell is not null)
        {
            Shell.AppBarManager.SignalGracefulShutdown();
            Shell.Dispose();
            Shell = null;
        }
        base.OnExit(e);
    }
}
