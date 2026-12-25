using System.Collections.ObjectModel;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.App.Views;
using MrDeX.Core.Scrcpy;
using MrDeX.Core.Settings;

namespace MrDeX.App.ViewModels;

public sealed class DesktopModeViewModel : PageViewModel
{
    private DesktopWindow? _launcher;

    public DesktopModeViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Desktop.PropertyChanged += (_, _) => Refresh();
        services.Desktop.Running.CollectionChanged += (_, _) => Refresh();
        services.Session.PropertyChanged += (_, _) => Refresh();
        services.SettingsChanged += Refresh;

        StartCommand = new AsyncRelayCommand(() => S.Desktop.StartAsync(S.Settings.DesktopLayout), () => CanStart);
        StopCommand = new AsyncRelayCommand(() => S.Desktop.StopAsync(), () => S.Desktop.IsActive);
        OpenLauncherCommand = new RelayCommand(OpenLauncher);
        ToggleCommand = new RelayCommand(p => { if (p is RunningApp app) S.Desktop.Toggle(app); });
        MinimizeCommand = new RelayCommand(p => { if (p is RunningApp app) S.Desktop.Minimize(app); });
        CloseAppCommand = new AsyncRelayCommand(CloseAppAsync);
        AppsCommand = new RelayCommand(() => Navigator.Navigate(PageId.Applications));
    }

    public override string Title => "Desktop Mode";

    public IReadOnlyList<Choice<DesktopSize>> Sizes { get; } =
    [
        new("1280 × 720 (160 dpi): large text, light on the phone", DesktopSize.Hd),
        new("1920 × 1080 (240 dpi): recommended", DesktopSize.FullHd),
        new("2560 × 1440 (280 dpi): sharpest, needs a strong phone", DesktopSize.Qhd),
    ];

    public IReadOnlyList<Choice<DesktopLayout>> Layouts { get; } =
    [
        new("App windows: every app gets its own window (recommended)", DesktopLayout.AppWindows),
        new("Shared desktop: one window; apps open inside it", DesktopLayout.Workspace),
    ];

    public DesktopSize Size
    {
        get => S.Settings.DesktopSize;
        set
        {
            if (S.Settings.DesktopSize != value)
            {
                S.UpdateSettings(x => x with { DesktopSize = value });
            }
        }
    }

    public DesktopLayout Layout
    {
        get => S.Settings.DesktopLayout;
        set
        {
            if (S.Settings.DesktopLayout != value)
            {
                S.UpdateSettings(x => x with { DesktopLayout = value });
            }
        }
    }

    public ObservableCollection<RunningApp> Running => S.Desktop.Running;

    public bool HasRunning => S.Desktop.Running.Count > 0;

    public bool IsActive => S.Desktop.IsActive;

    public bool CanStart => S.Session.HasPhone && !S.Desktop.IsActive && DesktopMode.IsSupported(S.Session.Sdk);

    public string Message => S.Desktop.Message;

    public string SupportText
    {
        get
        {
            if (!S.Session.HasPhone)
            {
                return "No phone is connected. Open Connect Device first.";
            }

            return DesktopMode.IsSupported(S.Session.Sdk)
                ? $"This phone runs Android {S.Session.Info?.AndroidRelease} (API {S.Session.Sdk}); Desktop Mode is supported."
                : DesktopController.UnsupportedReason(S.Session.Sdk);
        }
    }

    public bool NeedsPairing => S.Session.HasPhone && S.Trust.All.Count == 0;

    public ICommand StartCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand OpenLauncherCommand { get; }

    public ICommand ToggleCommand { get; }

    public ICommand MinimizeCommand { get; }

    public ICommand CloseAppCommand { get; }

    public ICommand AppsCommand { get; }

    public override void OnShown() => Refresh();

    private void Refresh() => Ui.Post(() =>
    {
        OnPropertyChanged(string.Empty);
        CommandManager.InvalidateRequerySuggested();
    });

    private void OpenLauncher()
    {
        if (_launcher is { IsLoaded: true })
        {
            _launcher.Activate();
            return;
        }

        _launcher = new DesktopWindow(new DesktopWindowViewModel(S));
        _launcher.Closed += (_, _) => _launcher = null;
        _launcher.Show();
    }

    private async Task CloseAppAsync(object? parameter)
    {
        if (parameter is not RunningApp app)
        {
            return;
        }

        if (S.Desktop.Layout == DesktopLayout.Workspace &&
            !Dialogs.ConfirmDanger("Close app", $"In the shared desktop, closing \"{app.Label}\" stops the app on the phone. Unsaved work in it can be lost. Close it?"))
        {
            return;
        }

        await S.Desktop.CloseAsync(app);
    }
}
