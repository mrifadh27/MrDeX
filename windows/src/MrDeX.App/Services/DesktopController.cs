using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using MrDeX.App.Infrastructure;
using MrDeX.Core.Adb;
using MrDeX.Core.Common;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Scrcpy;

namespace MrDeX.App.Services;

/// <summary>
/// One app that was opened in Desktop Mode. In the "app windows" layout it owns a scrcpy window; in the "shared workspace" layout it is
/// an app running on the shared virtual display. It always runs on the phone: the window is a mirror of it.
/// </summary>
public sealed class RunningApp : ObservableObject
{
    private readonly Func<string, Task<ImageSource?>> _iconLoader;
    private ImageSource? _icon;
    private bool _iconRequested;
    private bool _isMinimized;

    internal RunningApp(string package, string label, ScrcpySession? session, Func<string, Task<ImageSource?>> iconLoader)
    {
        Package = package;
        Label = label;
        Session = session;
        _iconLoader = iconLoader;
    }

    public string Package { get; }

    public string Label { get; }

    /// <summary>The app's own window (app-windows layout); null for apps in the shared workspace.</summary>
    internal ScrcpySession? Session { get; }

    public bool IsMinimized
    {
        get => _isMinimized;
        internal set => Set(ref _isMinimized, value);
    }

    public ImageSource? Icon
    {
        get
        {
            if (!_iconRequested)
            {
                _iconRequested = true;
                _ = LoadIconAsync();
            }

            return _icon;
        }
    }

    private async Task LoadIconAsync()
    {
        var icon = await _iconLoader(Package);
        if (icon is not null)
        {
            Ui.Post(() =>
            {
                _icon = icon;
                OnPropertyChanged(nameof(Icon));
            });
        }
    }
}

/// <summary>
/// Desktop Mode on top of scrcpy's virtual displays. Honest about what it is: the apps run on the phone, the windows are mirrors of a
/// separate (virtual) phone display, and the phone's own screen is not used. No root and no system changes are involved.
/// </summary>
public sealed class DesktopController : ObservableObject
{
    public const int MaxWindows = 8;

    private readonly AppServices _s;
    private readonly DesktopMode _mode;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DispatcherTimer _timer;
    private ScrcpySession? _workspace;
    private string? _workspaceName;
    private bool _isActive;
    private DesktopLayout _layout;
    private string _message = "Desktop Mode is off.";

    public DesktopController(AppServices s)
    {
        _s = s;
        _mode = new DesktopMode(s.Adb);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => RefreshWindowStates();
    }

    public ObservableCollection<RunningApp> Running { get; } = [];

    public bool IsActive
    {
        get => _isActive;
        private set => Set(ref _isActive, value);
    }

    public DesktopLayout Layout
    {
        get => _layout;
        private set => Set(ref _layout, value);
    }

    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    public static string UnsupportedReason(int sdk) =>
        $"Desktop Mode needs Android 11 (API 30) or newer; this phone reports API {sdk}. " +
        "You can still use Screen Mirroring, and open apps on the phone's own screen from the Applications page.";

    public async Task StartAsync(DesktopLayout layout, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (IsActive)
            {
                return;
            }

            var serial = RequirePhone();
            if (!DesktopMode.IsSupported(_s.Session.Sdk))
            {
                throw new DesktopModeException(UnsupportedReason(_s.Session.Sdk));
            }

            if (layout == DesktopLayout.Workspace)
            {
                var plan = await PlanAsync(serial, ct);
                var name = DesktopMode.WorkspaceName(Guid.NewGuid().ToString("N")[..8]);
                var options = DesktopMode.ForWorkspace(SessionOptions.Common(_s, plan, "MrDeX Desktop"), name, _s.Settings.DesktopMode);
                var session = ScrcpySession.Start(_s.Scrcpy, options);
                session.Exited += exit => Ui.Post(() => OnWorkspaceExited(session, exit));
                _workspace = session;
                _workspaceName = name;
            }

            Layout = layout;
            IsActive = true;
            _timer.Start();
            Message = layout == DesktopLayout.Workspace
                ? "The shared desktop is open. Launch apps into it from the taskbar or the Applications page."
                : "Desktop Mode is on. Each app you open gets its own window.";
            _s.Log.Info($"Desktop Mode started ({layout}).");
        }
        finally
        {
            _gate.Release();
        }
    }

    private string RequirePhone() =>
        _s.Session.Serial is { } serial && _s.Session.HasPhone
            ? serial
            : throw new InvalidOperationException("No phone is ready. Connect the phone and unlock it first.");

    private async Task<SessionPlan> PlanAsync(string serial, CancellationToken ct)
    {
        if (!_s.Scrcpy.IsUsable)
        {
            throw new InvalidOperationException(_s.Scrcpy.Problem);
        }

        var encoders = await _s.ScrcpyTools.ListEncodersAsync(serial, ct);
        return StreamPlanner.Plan(_s.Settings.Preset, _s.Settings.Codec, encoders);
    }

    /// <summary>Opens an app in Desktop Mode (starting Desktop Mode first if needed). An app that is already open is brought forward.</summary>
    public async Task LaunchAsync(string package, string label, CancellationToken ct = default)
    {
        if (!IsActive)
        {
            await StartAsync(_s.Settings.DesktopLayout, ct);
        }

        await _gate.WaitAsync(ct);
        try
        {
            var existing = Running.FirstOrDefault(r => r.Package == package);
            if (existing is not null)
            {
                Activate(existing);
                return;
            }

            var serial = RequirePhone();
            if (Running.Count >= MaxWindows)
            {
                throw new DesktopModeException($"At most {MaxWindows} apps can be open at once. Close one first.");
            }

            if (Layout == DesktopLayout.Workspace)
            {
                if (_workspaceName is null || _workspace is not { IsRunning: true })
                {
                    throw new DesktopModeException("The shared desktop is not running. Stop and start Desktop Mode again.");
                }

                await _mode.LaunchInWorkspaceAsync(serial, _workspaceName, package, ct);
                Running.Add(new RunningApp(package, label, null, _s.Icons.GetAsync));
            }
            else
            {
                var plan = await PlanAsync(serial, ct);
                var common = SessionOptions.Common(_s, plan, label);
                // Several windows would all play the phone's one audio output; only the first window carries sound.
                var options = DesktopMode.ForAppWindow(common with { Audio = common.Audio && Running.Count == 0 }, package, label, _s.Settings.DesktopMode);
                var session = ScrcpySession.Start(_s.Scrcpy, options);
                var app = new RunningApp(package, label, session, _s.Icons.GetAsync);
                session.Exited += exit => Ui.Post(() => OnAppExited(app, exit));
                Running.Add(app);
            }

            _s.Library.AddRecent(package);
            _s.Log.Info("An app was opened in Desktop Mode.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Minimizes the app's window if it is in front, otherwise restores it and brings it forward (what a taskbar button does).</summary>
    public void Toggle(RunningApp app)
    {
        var handle = HandleOf(app);
        if (Win32.IsMinimized(handle))
        {
            Win32.RestoreAndFocus(handle);
        }
        else
        {
            Win32.Minimize(handle);
        }

        RefreshWindowStates();
    }

    public void Activate(RunningApp app)
    {
        Win32.RestoreAndFocus(HandleOf(app));
        RefreshWindowStates();
    }

    public void Minimize(RunningApp app)
    {
        Win32.Minimize(HandleOf(app));
        RefreshWindowStates();
    }

    private IntPtr HandleOf(RunningApp app) => app.Session?.WindowHandle ?? _workspace?.WindowHandle ?? IntPtr.Zero;

    /// <summary>
    /// Closes an app. In the app-windows layout that closes its window (the phone then ends that display). In the shared workspace the
    /// app is stopped on the phone, so unsaved data in it can be lost; callers ask first.
    /// </summary>
    public async Task CloseAsync(RunningApp app, CancellationToken ct = default)
    {
        if (app.Session is { } session)
        {
            await session.StopAsync();
            Running.Remove(app);
            return;
        }

        if (_s.Session.Serial is { } serial)
        {
            await _s.Adb.ShellAsync(serial, ["am", "force-stop", app.Package], ct);
        }

        Running.Remove(app);
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _timer.Stop();
            var sessions = Running.Where(r => r.Session is not null).Select(r => r.Session!).ToList();
            if (_workspace is { } workspace)
            {
                sessions.Add(workspace);
            }

            _workspace = null;
            _workspaceName = null;
            Running.Clear();
            foreach (var session in sessions)
            {
                await session.DisposeAsync();
            }

            IsActive = false;
            Message = "Desktop Mode is off.";
            _s.Log.Info("Desktop Mode stopped.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnAppExited(RunningApp app, ScrcpyExit exit)
    {
        Running.Remove(app);
        if (!exit.RequestedByUser && exit.ExitCode != 0)
        {
            var hints = Troubleshooter.Diagnose(exit.Output);
            var reason = hints.Count > 0 ? $"{hints[0].Title}. {hints[0].Advice}" : "The phone closed the window.";
            Message = $"{app.Label} could not stay open on the desktop display. {reason}";
            _s.Notifier.Show(Message, isError: true);
            _s.Log.Warn($"An app window closed with exit code {exit.ExitCode}.");
        }
    }

    private void OnWorkspaceExited(ScrcpySession ended, ScrcpyExit exit)
    {
        if (!ReferenceEquals(ended, _workspace))
        {
            return;
        }

        _workspace = null;
        _workspaceName = null;
        Running.Clear();
        _timer.Stop();
        IsActive = false;
        Message = exit.RequestedByUser || exit.ExitCode == 0
            ? "The shared desktop was closed."
            : "The shared desktop closed unexpectedly. " + (Troubleshooter.Diagnose(exit.Output).FirstOrDefault()?.Advice ?? "Open Diagnostics for details.");
        if (!exit.RequestedByUser && exit.ExitCode != 0)
        {
            _s.Notifier.Show(Message, isError: true);
        }
    }

    private void RefreshWindowStates()
    {
        foreach (var app in Running)
        {
            app.IsMinimized = Win32.IsMinimized(HandleOf(app));
        }
    }
}
