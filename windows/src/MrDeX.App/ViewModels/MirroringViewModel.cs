using System.Windows.Input;
using System.Windows.Threading;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Scrcpy;

// System.Windows.Input also defines InputMode (WPF input-method API); we mean the scrcpy one.
using InputMode = MrDeX.Core.Scrcpy.InputMode;

namespace MrDeX.App.ViewModels;

public sealed class MirroringViewModel : PageViewModel
{
    private string _screenStateText = "";
    private string? _lastScreenshot;
    private readonly DispatcherTimer _liveTimer;

    public MirroringViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Mirror.PropertyChanged += (_, _) => Refresh();
        services.Session.PropertyChanged += (_, _) => Refresh();
        services.SettingsChanged += Refresh;

        StartCommand = new AsyncRelayCommand(() => S.Mirror.StartAsync(), () => S.Session.HasPhone && !S.Mirror.IsRunning);
        StopCommand = new AsyncRelayCommand(() => S.Mirror.StopAsync(), () => S.Mirror.IsRunning);
        ScreenshotCommand = new AsyncRelayCommand(TakeScreenshotAsync, () => S.Session.HasPhone);
        ShowScreenshotCommand = new RelayCommand(() => Dialogs.ShowInFolder(_lastScreenshot!), () => _lastScreenshot is not null);
        RecordCommand = new AsyncRelayCommand(ToggleRecordingAsync, () => S.Mirror.IsRunning);
        ScreenOffCommand = new AsyncRelayCommand(() => S.Mirror.TurnScreenOffAsync(), () => S.Session.HasPhone && !S.Mirror.IsScreenOff);
        ScreenOnCommand = new AsyncRelayCommand(() => S.Mirror.TurnScreenOnAsync(), () => S.Mirror.IsScreenOff);
        CheckScreenCommand = new AsyncRelayCommand(CheckScreenAsync, () => S.Session.HasPhone);
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _liveTimer.Tick += (_, _) =>
        {
            if (S.Mirror.IsRunning)
            {
                S.Mirror.RefreshLive(); // what scrcpy reports (window size, encoder) arrives a moment after the start
            }
        };
        OpenRecordingsCommand = new RelayCommand(() => Dialogs.OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MrDeX")));
    }

    public override string Title => "Screen Mirroring";

    public IReadOnlyList<Choice<QualityPreset>> PresetChoices { get; } =
        Enum.GetValues<QualityPreset>().Select(p => new Choice<QualityPreset>(Presets.Label(p), p)).ToList();

    public IReadOnlyList<Choice<CodecPreference>> Codecs { get; } =
    [
        new("Automatic (recommended)", CodecPreference.Auto),
        new("H.264 (works everywhere)", CodecPreference.H264),
        new("H.265 (less bandwidth, needs phone support)", CodecPreference.H265),
    ];

    public IReadOnlyList<Choice<InputMode>> InputModes { get; } =
    [
        new("Standard (works for everything)", InputMode.Sdk),
        new("Hardware keyboard / mouse emulation (UHID)", InputMode.Uhid),
        new("USB keyboard / mouse (AOA, USB cable only)", InputMode.Aoa),
    ];

    public QualityPreset Preset
    {
        get => S.Settings.Preset;
        set => Change(S.Settings.Preset, value, v => S.UpdateSettings(x => x with { Preset = v }));
    }

    public CodecPreference Codec
    {
        get => S.Settings.Codec;
        set => Change(S.Settings.Codec, value, v => S.UpdateSettings(x => x with { Codec = v }));
    }

    public InputMode Keyboard
    {
        get => S.Settings.Keyboard;
        set => Change(S.Settings.Keyboard, value, v => S.UpdateSettings(x => x with { Keyboard = v }));
    }

    public InputMode Mouse
    {
        get => S.Settings.Mouse;
        set => Change(S.Settings.Mouse, value, v => S.UpdateSettings(x => x with { Mouse = v }));
    }

    public bool Audio
    {
        get => S.Settings.Audio;
        set => Change(S.Settings.Audio, value, v => S.UpdateSettings(x => x with { Audio = v }));
    }

    public bool ClipboardSync
    {
        get => S.Settings.ClipboardSync;
        set => Change(S.Settings.ClipboardSync, value, v => S.UpdateSettings(x => x with { ClipboardSync = v }));
    }

    public bool StayAwake
    {
        get => S.Settings.StayAwakeWhileMirroring;
        set => Change(S.Settings.StayAwakeWhileMirroring, value, v => S.UpdateSettings(x => x with { StayAwakeWhileMirroring = v }));
    }

    public bool AlwaysOnTop
    {
        get => S.Settings.AlwaysOnTop;
        set => Change(S.Settings.AlwaysOnTop, value, v => S.UpdateSettings(x => x with { AlwaysOnTop = v }));
    }

    public bool HasPhone => S.Session.HasPhone;

    public bool IsRunning => S.Mirror.IsRunning;

    public bool IsScreenOff => S.Mirror.IsScreenOff;

    public bool IsRecording => S.Mirror.IsRecording;

    public string RecordLabel => S.Mirror.IsRecording ? "Stop recording" : "Start recording";

    public string StateText => !S.Session.HasPhone
        ? "No phone is connected. Open Connect Device first."
        : S.Mirror.IsRunning
            ? S.Mirror.IsScreenOff ? "Mirroring · the phone's screen is off" : "Mirroring"
            : "Ready";

    public string Message => S.Mirror.Message;

    public string EffectiveText => S.Mirror.EffectiveText;

    public string NotesText => S.Mirror.NotesText;

    public string RequestedText => Presets.For(S.Settings.Preset).Describe();

    public string ScreenStateText
    {
        get => _screenStateText;
        private set => Set(ref _screenStateText, value);
    }

    public string LastScreenshotText => _lastScreenshot is null ? "" : "Saved to " + _lastScreenshot;

    public string RecordingText => S.Mirror.RecordingPath is { } path ? "Recording to " + path : "";

    public ICommand StartCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand ScreenshotCommand { get; }

    public ICommand ShowScreenshotCommand { get; }

    public ICommand RecordCommand { get; }

    public ICommand ScreenOffCommand { get; }

    public ICommand ScreenOnCommand { get; }

    public ICommand CheckScreenCommand { get; }

    public ICommand OpenRecordingsCommand { get; }

    public override void OnShown()
    {
        _liveTimer.Start();
        Refresh();
    }

    public override void OnHidden() => _liveTimer.Stop();

    private static void Change<T>(T current, T value, Action<T> apply)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            apply(value);
        }
    }

    private void Refresh() => Ui.Post(() =>
    {
        OnPropertyChanged(string.Empty);
        CommandManager.InvalidateRequerySuggested();
    });

    private async Task TakeScreenshotAsync()
    {
        _lastScreenshot = await S.Mirror.ScreenshotAsync();
        S.Notifier.Show("Screenshot saved to " + _lastScreenshot);
        Refresh();
    }

    private async Task ToggleRecordingAsync()
    {
        if (S.Mirror.IsRecording)
        {
            var path = await S.Mirror.StopRecordingAsync();
            if (path is not null)
            {
                S.Notifier.Show("Recording saved to " + path);
            }
        }
        else
        {
            await S.Mirror.StartRecordingAsync();
        }

        Refresh();
    }

    private async Task CheckScreenAsync() => ScreenStateText = await S.Mirror.ReadScreenStateAsync();
}
