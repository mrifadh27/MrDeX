using System.Globalization;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Common;

namespace MrDeX.App.ViewModels;

public sealed record SetupItem(string Text, bool Ok, string Detail);

public sealed class HomeViewModel : PageViewModel
{
    public HomeViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Session.PropertyChanged += (_, _) => Refresh();
        services.ActivityChanged += Refresh;

        ConnectCommand = new RelayCommand(() => Navigator.Navigate(PageId.Connect));
        MirrorCommand = new RelayCommand(() => Navigator.Navigate(PageId.Mirroring));
        DesktopCommand = new RelayCommand(() => Navigator.Navigate(PageId.Desktop));
        AppsCommand = new RelayCommand(() => Navigator.Navigate(PageId.Applications));
        FilesCommand = new RelayCommand(() => Navigator.Navigate(PageId.Files));
        StartMirroringCommand = new AsyncRelayCommand(
            async () =>
            {
                await S.Mirror.StartAsync();
                Navigator.Navigate(PageId.Mirroring);
            },
            () => S.Session.HasPhone && !S.Mirror.IsRunning);
    }

    public override string Title => "Home";

    public ICommand ConnectCommand { get; }

    public ICommand MirrorCommand { get; }

    public ICommand DesktopCommand { get; }

    public ICommand AppsCommand { get; }

    public ICommand FilesCommand { get; }

    public ICommand StartMirroringCommand { get; }

    public bool HasPhone => S.Session.HasPhone;

    public string Headline => HasPhone ? S.Session.PhoneName : "No phone connected";

    public string Subtitle => HasPhone
        ? $"{S.Session.AndroidText} · {S.Session.TransportText}" + (S.Session.IsCompanionConnected ? $" · {S.Session.LatencyMs} ms" : "")
        : "Plug in a phone with USB debugging on, or connect over Wi-Fi from Connect Device.";

    public string Message => S.Session.Message;

    public string? Problem => S.Session.Problem;

    public bool HasStatus => S.Session.Status is not null;

    public string BatteryText
    {
        get
        {
            if (S.Session.Status is not { } status)
            {
                return "";
            }

            var charging = status.Battery.Charging ? ", charging" : "";
            return $"Battery {status.Battery.Percent}%{charging}";
        }
    }

    public string TemperatureText
    {
        get
        {
            if (S.Session.Status is not { } status)
            {
                return "";
            }

            var temperature = status.Battery.TemperatureC is { } t
                ? $"{t.ToString("0.0", CultureInfo.CurrentCulture)} °C"
                : "temperature unknown";
            return $"{temperature} · heat level: {status.Thermal}";
        }
    }

    public string StorageText => S.Session.Status is { } status
        ? $"{Format.Size(status.FreeBytes)} free of {Format.Size(status.TotalBytes)}"
        : "";

    public string NetworkText => S.Session.Status is { } status ? $"Phone network: {status.Transport}" : "";

    public string ActivityText => S.ActivitySummary;

    public IReadOnlyList<SetupItem> Setup
    {
        get
        {
            var items = new List<SetupItem>
            {
                S.Scrcpy.IsUsable
                    ? new SetupItem("adb and scrcpy are ready", true, S.Scrcpy.Version is { } v ? $"scrcpy {v}" + (S.Scrcpy.IntegrityVerified ? " (files verified)" : "") : "")
                    : new SetupItem("adb and scrcpy are missing", false, S.Scrcpy.Problem ?? ""),
                S.Identity is not null
                    ? new SetupItem("This computer has its identity", true, "Used to prove itself to the phone")
                    : new SetupItem("This computer's identity is unavailable", false, S.IdentityProblem ?? "Pairing is switched off."),
                S.Session.HasPhone
                    ? new SetupItem("A phone is connected", true, S.Session.PhoneName)
                    : new SetupItem("No phone is connected", false, "Open Connect Device"),
                S.Trust.All.Count > 0
                    ? new SetupItem("Paired with the MrDeX app", true, $"{S.Trust.All.Count} phone(s) trusted")
                    : new SetupItem("Not paired with the MrDeX app yet", false, "Pairing is needed for Applications and File Manager"),
            };
            return items;
        }
    }

    public override void OnShown() => Refresh();

    private void Refresh() => Ui.Post(() => OnPropertyChanged(string.Empty));
}
