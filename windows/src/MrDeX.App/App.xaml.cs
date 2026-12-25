using System.Windows;
using System.Windows.Threading;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.App.ViewModels;
using MrDeX.Core.Companion;

namespace MrDeX.App;

public partial class App : Application
{
    private AppServices? _services;
    private MainWindow? _window;
    private TrayService? _tray;
    private bool _exiting;

    public bool IsExiting => _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnUiException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _services?.Log.Warn($"Background task failed: {args.Exception.GetBaseException().Message}");
            args.SetObserved();
        };
        SessionEnding += OnSessionEnding;

        _services = AppServices.Create(message => Dialogs.ConfirmDanger(
            "MrDeX identity",
            message + Environment.NewLine + Environment.NewLine +
            "MrDeX can create a new identity for this computer. Phones paired before will then have to be paired again. Create a new identity?"));
        ThemeManager.Apply(_services.Settings.Theme);
        ThemeManager.StartFollowingWindows();
        _services.SettingsChanged += () => ThemeManager.Apply(_services.Settings.Theme);

        AsyncRelayCommand.ErrorHandler = error =>
        {
            var text = ErrorText.Describe(error);
            _services.Log.Error($"{error.GetType().Name}: {error.Message}");
            _services.Notifier.Show(text, isError: true);
        };

        var main = new MainViewModel(_services, () => _ = ExitAsync());
        _window = new MainWindow(main, this, _services);
        _tray = new TrayService(
            _services,
            ShowMainWindow,
            main.EndAllAsync,
            () => _ = ExitAsync(),
            () => _window.IsVisible && _window.WindowState != WindowState.Minimized);

        _services.Start();
        _window.Show();
    }

    public void ShowMainWindow()
    {
        if (_window is null)
        {
            return;
        }

        if (!_window.IsVisible)
        {
            _window.Show();
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
        _window.Topmost = true; // brings the window to the front even when another app is active
        _window.Topmost = false;
        _window.Focus();
    }

    /// <summary>Asks (only if something is running), ends every session, and closes the program.</summary>
    public async Task ExitAsync()
    {
        if (_exiting || _services is null)
        {
            return;
        }

        if (_services.HasAnythingRunning)
        {
            ShowMainWindow();
            if (!Dialogs.Confirm("Exit MrDeX", "Something is still running: " + _services.ActivitySummary + Environment.NewLine + Environment.NewLine + "Exiting ends all of it. Exit now?"))
            {
                return;
            }
        }

        _exiting = true;
        _window?.Hide();
        try
        {
            await _services.ShutdownAsync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException)
        {
            _services.Log.Warn($"Cleanup on exit: {e.Message}");
        }

        _tray?.Dispose();
        Shutdown();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows is signing out or shutting down: give the phone its screen back and close sessions, then let Windows go on.
        if (_services is null || _exiting)
        {
            return;
        }

        _exiting = true;
        try
        {
            Task.Run(() => _services.ShutdownAsync()).Wait(TimeSpan.FromSeconds(6));
        }
        catch (AggregateException)
        {
            // nothing more can be done while Windows is closing
        }

        _tray?.Dispose();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // A mistake in one screen must not take down a running session (for example while the phone's screen is off).
        _services?.Log.Error($"UI error: {e.Exception}");
        _services?.Notifier.Show("Something went wrong in this screen. Details are in Diagnostics.", isError: true);
        e.Handled = true;
    }
}
