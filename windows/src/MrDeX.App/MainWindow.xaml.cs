using System.ComponentModel;
using System.Windows;
using MrDeX.App.Services;
using MrDeX.App.ViewModels;

namespace MrDeX.App;

public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly AppServices _services;
    private bool _trayHintShown;

    public MainWindow(MainViewModel viewModel, App app, AppServices services)
    {
        _app = app;
        _services = services;
        DataContext = viewModel;
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_app.IsExiting && _services.Settings.MinimizeToTray)
        {
            // Closing the window hides it; sessions keep running and the tray icon brings it back.
            e.Cancel = true;
            Hide();
            if (!_trayHintShown && _services.HasAnythingRunning)
            {
                _trayHintShown = true;
                _services.Notifier.Show("MrDeX is still running in the notification area. Use its icon to open it or to end all sessions.");
            }

            return;
        }

        if (!_app.IsExiting)
        {
            e.Cancel = true;
            _ = _app.ExitAsync();
            return;
        }

        base.OnClosing(e);
    }
}
