using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Companion;
using MrDeX.Core.Settings;

namespace MrDeX.App.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    private readonly string? _scrcpyFolderAtStart;

    public SettingsViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        _scrcpyFolderAtStart = services.Settings.CustomScrcpyFolder;
        services.SettingsChanged += () => OnPropertyChanged(string.Empty);

        ChooseDownloadCommand = new RelayCommand(() =>
        {
            if (Dialogs.PickFolder("Choose the download folder", S.Settings.EffectiveDownloadFolder) is { } folder)
            {
                S.UpdateSettings(x => x with { DownloadFolder = folder });
            }
        });
        ResetDownloadCommand = new RelayCommand(() => S.UpdateSettings(x => x with { DownloadFolder = null }), () => S.Settings.DownloadFolder is not null);
        ChooseScrcpyCommand = new RelayCommand(() =>
        {
            if (Dialogs.PickFolder("Choose a folder that contains scrcpy.exe and adb.exe") is { } folder)
            {
                S.UpdateSettings(x => x with { CustomScrcpyFolder = folder });
            }
        });
        ResetScrcpyCommand = new RelayCommand(() => S.UpdateSettings(x => x with { CustomScrcpyFolder = null }), () => S.Settings.CustomScrcpyFolder is not null);
        ResetAllCommand = new RelayCommand(ResetAll);
        OpenDataCommand = new RelayCommand(() => Dialogs.OpenFolder(S.Paths.DataDirectory));
    }

    public override string Title => "Settings";

    public IReadOnlyList<Choice<ThemeChoice>> Themes { get; } =
    [
        new("Follow Windows", ThemeChoice.System),
        new("Light", ThemeChoice.Light),
        new("Dark", ThemeChoice.Dark),
    ];

    public IReadOnlyList<Choice<ConflictPolicy>> Conflicts { get; } =
    [
        new("Keep both: the new file gets a number", ConflictPolicy.Rename),
        new("Replace the existing file", ConflictPolicy.Replace),
        new("Skip files that already exist", ConflictPolicy.Skip),
    ];

    public IReadOnlyList<Choice<int>> BatteryChoices { get; } = [new("5%", 5), new("8% (default)", 8), new("10%", 10), new("15%", 15), new("20%", 20)];

    public IReadOnlyList<Choice<double>> TemperatureChoices { get; } =
        [new("42 °C", 42.0), new("44 °C", 44.0), new("46 °C (default)", 46.0), new("48 °C", 48.0), new("50 °C", 50.0)];

    public ThemeChoice Theme
    {
        get => S.Settings.Theme;
        set
        {
            if (S.Settings.Theme != value)
            {
                S.UpdateSettings(x => x with { Theme = value });
            }
        }
    }

    public ConflictPolicy Conflict
    {
        get => S.Settings.ConflictPolicy;
        set
        {
            if (S.Settings.ConflictPolicy != value)
            {
                S.UpdateSettings(x => x with { ConflictPolicy = value });
            }
        }
    }

    public bool MinimizeToTray
    {
        get => S.Settings.MinimizeToTray;
        set
        {
            if (S.Settings.MinimizeToTray != value)
            {
                S.UpdateSettings(x => x with { MinimizeToTray = value });
            }
        }
    }

    public int LowBattery
    {
        get => S.Settings.LowBatteryRestorePercent;
        set
        {
            if (S.Settings.LowBatteryRestorePercent != value)
            {
                S.UpdateSettings(x => x with { LowBatteryRestorePercent = value });
            }
        }
    }

    public double Temperature
    {
        get => S.Settings.TemperatureRestoreC;
        set
        {
            if (Math.Abs(S.Settings.TemperatureRestoreC - value) > 0.01)
            {
                S.UpdateSettings(x => x with { TemperatureRestoreC = value });
            }
        }
    }

    public string DownloadFolderText => S.Settings.EffectiveDownloadFolder + (S.Settings.DownloadFolder is null ? " (default)" : "");

    public string ScrcpyFolderText => S.Settings.CustomScrcpyFolder ?? "The scrcpy that comes with MrDeX";

    public bool RestartNeeded => !string.Equals(_scrcpyFolderAtStart, S.Settings.CustomScrcpyFolder, StringComparison.OrdinalIgnoreCase);

    public string DataFolderText => S.Paths.DataDirectory + (S.Paths.IsPortable ? " (portable mode)" : "");

    public ICommand ChooseDownloadCommand { get; }

    public ICommand ResetDownloadCommand { get; }

    public ICommand ChooseScrcpyCommand { get; }

    public ICommand ResetScrcpyCommand { get; }

    public ICommand ResetAllCommand { get; }

    public ICommand OpenDataCommand { get; }

    private void ResetAll()
    {
        if (!Dialogs.Confirm("Reset settings", "Reset every setting to its default? Paired phones and your app favorites are not affected."))
        {
            return;
        }

        S.UpdateSettings(x => new AppSettings { LastPhoneFingerprint = x.LastPhoneFingerprint });
        S.Notifier.Show("Settings were reset.");
    }
}
