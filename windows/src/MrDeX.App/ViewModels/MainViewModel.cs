using System.Windows.Input;
using System.Windows.Threading;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Common;

namespace MrDeX.App.ViewModels;

public sealed record NavItem(PageId Id, string Title, string Glyph, PageViewModel Page);

public sealed class MainViewModel : ObservableObject, INavigator
{
    private readonly AppServices _services;
    private readonly DispatcherTimer _bannerTimer;
    private NavItem _selected;

    public MainViewModel(AppServices services, Action requestExit)
    {
        _services = services;
        RequestExit = requestExit;

        Home = new HomeViewModel(services, this);
        Items =
        [
            new NavItem(PageId.Home, "Home", "\uE80F", Home),
            new NavItem(PageId.Connect, "Connect Device", "\uE839", new ConnectViewModel(services, this)),
            new NavItem(PageId.Mirroring, "Screen Mirroring", "\uE7F4", new MirroringViewModel(services, this)),
            new NavItem(PageId.Desktop, "Desktop Mode", "\uE770", new DesktopModeViewModel(services, this)),
            new NavItem(PageId.Applications, "Applications", "\uE71D", new ApplicationsViewModel(services, this)),
            new NavItem(PageId.Files, "File Manager", "\uE8B7", new FilesViewModel(services, this)),
            new NavItem(PageId.Transfers, "Transfers", "\uE896", new TransfersViewModel(services, this)),
            new NavItem(PageId.Settings, "Settings", "\uE713", new SettingsViewModel(services, this)),
            new NavItem(PageId.Security, "Security and Privacy", "\uE72E", new SecurityViewModel(services, this)),
            new NavItem(PageId.Diagnostics, "Diagnostics", "\uE9D9", new DiagnosticsViewModel(services, this)),
            new NavItem(PageId.About, "About", "\uE946", new AboutViewModel(services, this)),
        ];
        _selected = Items[0];

        EndAllCommand = new AsyncRelayCommand(EndAllAsync, () => services.HasAnythingRunning);
        DismissCommand = new RelayCommand(() => services.Notifier.Dismiss());

        _bannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _bannerTimer.Tick += (_, _) =>
        {
            _bannerTimer.Stop();
            if (!services.Notifier.IsError)
            {
                services.Notifier.Dismiss();
            }
        };
        services.Notifier.Shown += (_, _) => Ui.Post(() =>
        {
            _bannerTimer.Stop();
            _bannerTimer.Start();
        });

        services.ActivityChanged += () =>
        {
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(CanEndSessions));
            CommandManager.InvalidateRequerySuggested();
        };
        services.Session.PropertyChanged += (_, _) => Ui.Post(() => OnPropertyChanged(nameof(PhoneText)));
    }

    public Action RequestExit { get; }

    public HomeViewModel Home { get; }

    public IReadOnlyList<NavItem> Items { get; }

    public Notifier Notifier => _services.Notifier;

    public ICommand EndAllCommand { get; }

    public ICommand DismissCommand { get; }

    public NavItem Selected
    {
        get => _selected;
        set
        {
            if (value is null || ReferenceEquals(value, _selected))
            {
                return;
            }

            _selected.Page.OnHidden();
            _selected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Current));
            _selected.Page.OnShown();
        }
    }

    public PageViewModel Current => _selected.Page;

    public string StatusText => _services.ActivitySummary;

    public bool CanEndSessions => _services.HasAnythingRunning;

    public string PhoneText
    {
        get
        {
            var session = _services.Session;
            if (!session.HasPhone)
            {
                return session.Serial is null ? "No phone selected" : "Phone not ready";
            }

            var text = $"{session.PhoneName} · {session.TransportText}";
            return session.IsCompanionConnected ? text + " · MrDeX app connected" : text;
        }
    }

    public void Navigate(PageId page)
    {
        var item = Items.FirstOrDefault(i => i.Id == page);
        if (item is not null)
        {
            Selected = item;
        }
    }

    /// <summary>The one-click stop shown in the status bar and the tray menu.</summary>
    public async Task EndAllAsync()
    {
        try
        {
            await _services.EndAllSessionsAsync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException)
        {
            _services.Log.Warn($"End all sessions: {e.Message}");
            _services.Notifier.Show("Some sessions could not be ended cleanly: " + e.Message, isError: true);
        }
    }
}
