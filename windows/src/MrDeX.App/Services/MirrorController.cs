using System.ComponentModel;
using System.Globalization;
using MrDeX.App.Infrastructure;
using MrDeX.Core.Adb;
using MrDeX.Core.Common;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Scrcpy;

namespace MrDeX.App.Services;

/// <summary>Options shared by every scrcpy window MrDeX starts, taken from the settings and the connected phone.</summary>
public static class SessionOptions
{
    public static ScrcpyOptions Common(AppServices s, SessionPlan plan, string windowTitle)
    {
        var settings = s.Settings;
        return new ScrcpyOptions
        {
            Serial = s.Session.Serial ?? throw new InvalidOperationException("Connect a phone first."),
            Profile = plan.Effective,
            VideoEncoder = plan.VideoEncoder,
            Audio = settings.Audio && s.Session.Sdk >= 30, // scrcpy audio needs Android 11
            Control = true,
            StayAwake = settings.StayAwakeWhileMirroring,
            Keyboard = settings.Keyboard,
            Mouse = settings.Mouse,
            ClipboardSync = settings.ClipboardSync,
            AlwaysOnTop = settings.AlwaysOnTop,
            WindowTitle = windowTitle,
            IsWireless = s.Session.IsWireless,
        };
    }

    public static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
}

/// <summary>
/// Screen mirroring: starts and stops the scrcpy window, picks settings the phone can really deliver (and steps down when its encoder
/// refuses), turns the phone's own display off and on, and keeps watching battery and temperature while the display is dark.
/// </summary>
public sealed class MirrorController(AppServices s) : ObservableObject
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ScrcpySession? _session;
    private SessionPlan? _plan;
    private bool _screenOff;
    private ScreenOffMethod _screenOffMethod;
    private string? _recordingPath;
    private int _fallbacks;
    private string _message = "";
    private IReadOnlyList<string> _launchNotes = [];
    private CancellationTokenSource? _guard;

    public bool IsRunning => _session is { IsRunning: true };

    public bool IsScreenOff => _screenOff;

    public bool IsRecording => _recordingPath is not null;

    public string? RecordingPath => _recordingPath;

    public SessionPlan? Plan => _plan;

    public ScrcpyLogInfo LiveInfo => _session?.Info ?? ScrcpyLogInfo.Empty;

    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>What is really in effect: the plan after any fallback, plus what scrcpy itself reported.</summary>
    public string EffectiveText
    {
        get
        {
            if (_plan is null || !IsRunning)
            {
                return "Not running.";
            }

            var parts = new List<string> { _plan.Effective.Describe() };
            var live = LiveInfo;
            if (live.TextureWidth is { } w && live.TextureHeight is { } h)
            {
                parts.Add($"window shows {w} x {h}");
            }

            if (!string.IsNullOrEmpty(live.VideoEncoder))
            {
                parts.Add($"encoder {live.VideoEncoder}");
            }

            return string.Join("  ·  ", parts);
        }
    }

    public string NotesText => string.Join(Environment.NewLine, (_plan?.Notes ?? []).Concat(_launchNotes));

    public void RefreshLive()
    {
        OnPropertyChanged(nameof(LiveInfo));
        OnPropertyChanged(nameof(EffectiveText));
    }

    // ------------------------------------------------------------------ start and stop

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (IsRunning)
            {
                return;
            }

            _fallbacks = 0;
            await LaunchAsync(null, turnScreenOffOption: false, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private string RequirePhone()
    {
        if (s.Session.Serial is not { } serial || !s.Session.HasPhone)
        {
            throw new InvalidOperationException("No phone is ready. Connect the phone, unlock it, and allow USB debugging if it asks.");
        }

        return serial;
    }

    private async Task LaunchAsync(SessionPlan? plan, bool turnScreenOffOption, CancellationToken ct)
    {
        var serial = RequirePhone();
        if (!s.Scrcpy.IsUsable)
        {
            throw new InvalidOperationException(s.Scrcpy.Problem);
        }

        var encoders = await s.ScrcpyTools.ListEncodersAsync(serial, ct);
        plan ??= StreamPlanner.Plan(s.Settings.Preset, s.Settings.Codec, encoders);
        var options = SessionOptions.Common(s, plan, $"MrDeX - {s.Session.PhoneName}") with
        {
            TurnScreenOff = turnScreenOffOption,
            RecordPath = _recordingPath,
        };
        var command = ScrcpyArgsBuilder.Build(options);
        var session = ScrcpySession.Start(s.Scrcpy, options);
        session.Exited += exit => Ui.Post(() => OnExited(session, exit));
        _session = session;
        _plan = plan;
        _launchNotes = command.Notes;
        var notes = plan.Notes.Concat(command.Notes).ToList();
        Message = notes.Count > 0 ? "Mirroring started. " + string.Join(" ", notes) : "Mirroring started.";
        s.Log.Info($"Mirroring started: {plan.Effective.Describe()}");
        NotifyState();
    }

    private async Task StopCoreAsync()
    {
        StopGuard();
        var session = _session;
        _session = null;
        if (_screenOff && _screenOffMethod == ScreenOffMethod.DisplayPowerCommand)
        {
            await TryRestoreScreenAsync(); // never leave the phone dark behind a closed window
        }

        _screenOff = false;
        if (session is not null)
        {
            await session.DisposeAsync();
            s.Log.Info("Mirroring stopped.");
        }

        Message = "Mirroring stopped.";
        NotifyState();
    }

    private async Task RestartAsync(bool turnScreenOffOption)
    {
        var plan = _plan;
        var session = _session;
        _session = null;
        if (session is not null)
        {
            await session.DisposeAsync();
        }

        await LaunchAsync(plan, turnScreenOffOption, CancellationToken.None);
    }

    private bool ScreenOffByRestart => _screenOff && _screenOffMethod == ScreenOffMethod.RestartWithScrcpyOption;

    private void OnExited(ScrcpySession ended, ScrcpyExit exit)
    {
        if (!ReferenceEquals(ended, _session))
        {
            return;
        }

        _session = null;
        s.Log.Info($"The mirroring window closed (exit code {exit.ExitCode} after {exit.RanFor.TotalSeconds:0} s).");
        if (!exit.RequestedByUser && exit.EndedEarlyOnItsOwn && exit.Failure == StartFailure.Encoder && _plan is { } plan && _fallbacks < 3)
        {
            _ = FallBackAsync(plan);
            return;
        }

        if (!exit.RequestedByUser && exit.ExitCode != 0)
        {
            Message = Explain(exit);
            s.Notifier.Show(Message, isError: true);
        }
        else
        {
            Message = "Mirroring stopped.";
        }

        if (_screenOff && _screenOffMethod == ScreenOffMethod.DisplayPowerCommand)
        {
            _ = RestoreAfterWindowClosedAsync();
        }
        else
        {
            _screenOff = false;
            StopGuard();
        }

        NotifyState();
    }

    private string Explain(ScrcpyExit exit)
    {
        s.Log.Warn("scrcpy output: " + string.Join(" | ", exit.Output.Split('\n').TakeLast(6)));
        var hints = Troubleshooter.Diagnose(exit.Output);
        return hints.Count > 0
            ? $"{hints[0].Title}. {hints[0].Advice}"
            : $"Mirroring stopped unexpectedly (exit code {exit.ExitCode}). Open Diagnostics for details.";
    }

    private async Task FallBackAsync(SessionPlan failed)
    {
        await _gate.WaitAsync();
        try
        {
            var serial = s.Session.Serial;
            if (serial is null || IsRunning)
            {
                return;
            }

            var encoders = await s.ScrcpyTools.ListEncodersAsync(serial, CancellationToken.None);
            var next = StreamPlanner.NextFallback(failed, encoders);
            if (next is null)
            {
                Message = "The phone could not start its video encoder, even at the lowest quality. Open Diagnostics for details.";
                s.Notifier.Show(Message, isError: true);
                NotifyState();
                return;
            }

            _fallbacks++;
            s.Log.Warn($"The encoder failed; trying again with {next.Effective.Describe()}.");
            await LaunchAsync(next, ScreenOffByRestart, CancellationToken.None);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or Win32Exception or AdbException)
        {
            Message = e.Message;
            s.Notifier.Show(e.Message, isError: true);
            NotifyState();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ------------------------------------------------------------------ the phone's own screen

    /// <summary>
    /// Turns the phone's display off while mirroring continues. Android 15 and newer do this with a system command; older versions
    /// need the mirror to be restarted with scrcpy's own option. The phone's lock is never touched.
    /// </summary>
    public async Task TurnScreenOffAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var serial = RequirePhone();
            if (_screenOff)
            {
                return;
            }

            var sdk = s.Session.Sdk;
            var method = ScreenOffController.MethodFor(sdk);
            if (!IsRunning)
            {
                _fallbacks = 0;
                await LaunchAsync(null, method == ScreenOffMethod.RestartWithScrcpyOption, ct);
            }
            else if (method == ScreenOffMethod.RestartWithScrcpyOption)
            {
                await RestartAsync(true);
            }

            if (method == ScreenOffMethod.DisplayPowerCommand)
            {
                await s.ScreenOff.TurnOffAsync(serial, sdk, ct);
            }

            _screenOff = true;
            _screenOffMethod = method;
            StartGuard();
            Message = "The phone's screen is off. Mirroring and control continue; the phone's lock is unchanged.";
            s.Log.Info($"Screen off ({method}).");
            NotifyState();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task TurnScreenOnAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await RestoreCoreAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RestoreCoreAsync(CancellationToken ct)
    {
        var serial = RequirePhone();
        StopGuard();
        if (ScreenOffByRestart && IsRunning)
        {
            _screenOff = false;
            await RestartAsync(false);
        }

        await s.ScreenOff.RestoreAsync(serial, s.Session.Sdk, ct);
        _screenOff = false;
        Message = "The phone's screen is on. If the phone was locked it still is.";
        s.Log.Info("Screen on.");
        NotifyState();
    }

    private async Task TryRestoreScreenAsync()
    {
        try
        {
            if (s.Session.Serial is { } serial)
            {
                await s.ScreenOff.RestoreAsync(serial, s.Session.Sdk, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is AdbException or IOException or TimeoutException)
        {
            s.Log.Warn($"The screen could not be turned back on right now: {e.Message}");
        }
    }

    private async Task RestoreAfterWindowClosedAsync()
    {
        await _gate.WaitAsync();
        try
        {
            StopGuard();
            await TryRestoreScreenAsync();
            _screenOff = false;
            Message = "Mirroring stopped and the phone's screen was turned back on.";
            NotifyState();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads what Android says about the display, the lock and the sleep state; each is reported separately.</summary>
    public async Task<string> ReadScreenStateAsync(CancellationToken ct = default)
    {
        var serial = RequirePhone();
        var state = await s.Adb.GetScreenStateAsync(serial, ct);
        var display = state.DisplayOn switch { true => "on", false => "off", _ => "unknown" };
        var lockState = state.KeyguardShowing switch { true => "locked", false => "unlocked", _ => "lock state unknown" };
        var wake = state.Wakefulness switch
        {
            Wakefulness.Awake => "awake",
            Wakefulness.Asleep => "asleep",
            Wakefulness.Dozing => "dozing",
            Wakefulness.Dreaming => "screen saver",
            _ => "sleep state unknown",
        };
        return $"Display {display}  ·  {lockState}  ·  {wake}";
    }

    /// <summary>Called when the phone is ready again: a screen that was left off by a crash or a pulled cable is turned back on.</summary>
    public async Task RecoverPendingAsync(string serial)
    {
        var pending = s.ScreenOff.ReadPending();
        if (pending is null || pending.Serial != serial)
        {
            return;
        }

        try
        {
            // The pending file is only written for the display-power method (Android 15+), so the power-on command is always right.
            await s.ScreenOff.RestoreAsync(serial, Math.Max(s.Session.Sdk, ScreenOffController.DisplayPowerMinSdk), CancellationToken.None);
            s.Log.Info("The phone's screen was left off earlier and has been turned back on.");
            s.Notifier.Show("The phone's screen had been left off. It was turned back on.");
        }
        catch (Exception e) when (e is AdbException or IOException or TimeoutException)
        {
            s.Log.Warn($"Could not restore the screen left off earlier: {e.Message}");
        }
    }

    public void OnPhoneGone()
    {
        if (_screenOff)
        {
            _screenOff = false;
            StopGuard();
            Message = "The phone was disconnected while its screen was off. MrDeX turns the screen back on when the phone is connected again.";
            NotifyState();
        }
    }

    // ------------------------------------------------------------------ battery and temperature guard

    private void StartGuard()
    {
        StopGuard();
        var cts = new CancellationTokenSource();
        _guard = cts;
        _ = Task.Run(() => GuardLoopAsync(cts.Token));
    }

    private void StopGuard()
    {
        _guard?.Cancel();
        _guard = null;
    }

    private async Task GuardLoopAsync(CancellationToken ct)
    {
        var warned = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
                if (s.Session.Serial is not { } serial)
                {
                    continue;
                }

                var battery = await s.Adb.GetBatteryAsync(serial, ct);
                var status = s.Session.Status; // from the companion app when connected; includes the thermal state
                var decision = ScreenOffGuard.Evaluate(
                    status?.Battery.Percent ?? battery.Percent,
                    status?.Battery.Charging ?? battery.Charging,
                    status?.Battery.TemperatureC ?? battery.TemperatureC,
                    status?.Thermal,
                    new ScreenOffGuardSettings(
                        LowBatteryRestorePercent: s.Settings.LowBatteryRestorePercent,
                        TemperatureRestoreC: s.Settings.TemperatureRestoreC));
                if (decision.Action == GuardAction.RestoreScreen)
                {
                    var message = decision.Message ?? "The screen was turned back on to protect the phone.";
                    Ui.Post(() => _ = RestoreByGuardAsync(message));
                    return;
                }

                if (decision.Action == GuardAction.Warn && !warned)
                {
                    warned = true;
                    var message = decision.Message ?? "";
                    Ui.Post(() => s.Notifier.Show(message));
                }
                else if (decision.Action == GuardAction.None)
                {
                    warned = false;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is AdbException or IOException or TimeoutException)
            {
                s.Log.Warn($"The battery check failed: {e.Message}");
            }
        }
    }

    private async Task RestoreByGuardAsync(string message)
    {
        await _gate.WaitAsync();
        try
        {
            await RestoreCoreAsync(CancellationToken.None);
            Message = message;
            s.Log.Warn(message);
            s.Notifier.Show(message, isError: true);
        }
        catch (Exception e) when (e is InvalidOperationException or AdbException)
        {
            s.Log.Error($"The safety restore failed: {e.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ------------------------------------------------------------------ screenshots and recordings

    public async Task<string> ScreenshotAsync(CancellationToken ct = default)
    {
        var serial = RequirePhone();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MrDeX", "Screenshots");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"mrdex-{SessionOptions.Stamp()}.png");
        await s.Adb.ScreenshotAsync(serial, path, null, ct);
        s.Log.Info("A screenshot was saved.");
        return path;
    }

    public async Task StartRecordingAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequirePhone();
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MrDeX");
            Directory.CreateDirectory(directory);
            _recordingPath = Path.Combine(directory, $"mrdex-{SessionOptions.Stamp()}.mkv");
            if (IsRunning)
            {
                await RestartAsync(ScreenOffByRestart);
            }
            else
            {
                _fallbacks = 0;
                await LaunchAsync(null, false, ct);
            }

            Message = "Recording. The mirror restarted once to begin the recording.";
            s.Log.Info("Recording started.");
            NotifyState();
        }
        catch
        {
            _recordingPath = null;
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <returns>The path of the finished recording.</returns>
    public async Task<string?> StopRecordingAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var path = _recordingPath;
            _recordingPath = null;
            if (IsRunning)
            {
                await RestartAsync(ScreenOffByRestart); // closing scrcpy is what finishes the file
            }

            Message = path is null ? "Not recording." : "Recording saved.";
            s.Log.Info("Recording stopped.");
            NotifyState();
            return path;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsScreenOff));
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordingPath));
        OnPropertyChanged(nameof(Plan));
        OnPropertyChanged(nameof(EffectiveText));
        OnPropertyChanged(nameof(NotesText));
        OnPropertyChanged(nameof(LiveInfo));
        OnPropertyChanged(nameof(Message));
    }
}
