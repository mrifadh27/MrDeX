using System.Collections.ObjectModel;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Adb;
using MrDeX.Core.Companion;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Library;
using MrDeX.Core.Scrcpy;

namespace MrDeX.App.ViewModels;

public enum AppScope
{
    All,
    Favorites,
    Recent,
}

public sealed class ApplicationsViewModel : PageViewModel
{
    private readonly ObservableCollection<AppRow> _rows = [];
    private readonly ObservableCollection<Choice<string>> _categories = [];
    private readonly Dictionary<string, AppRow> _cache = new(StringComparer.Ordinal);
    private string _search = "";
    private string _category = AppCatalogFilter.AllCategories;
    private bool _includeSystem;
    private AppScope _scope = AppScope.All;
    private AppRow? _selected;
    private string _busyText = "";

    public ApplicationsViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Catalog.PropertyChanged += (_, _) => Ui.Post(() => OnPropertyChanged(string.Empty));
        services.Catalog.Changed += () => Ui.Post(OnCatalogChanged);
        services.Library.Changed += () => Ui.Post(OnLibraryChanged);
        services.Session.PropertyChanged += (_, e) => Ui.Post(() => OnSessionChanged(e.PropertyName));

        RefreshCommand = new AsyncRelayCommand(() => S.Catalog.RefreshAsync());
        OpenDesktopCommand = new AsyncRelayCommand(p => LaunchInDesktopAsync(p as AppRow ?? Selected), p => CanLaunch(p as AppRow ?? Selected));
        OpenOnPhoneCommand = new AsyncRelayCommand(p => OpenOnPhoneAsync(p as AppRow ?? Selected), p => S.Session.HasPhone && (p as AppRow ?? Selected) is not null);
        FavoriteCommand = new RelayCommand(p => ToggleFavorite(p as AppRow ?? Selected));
        PinCommand = new RelayCommand(p => TogglePin(p as AppRow ?? Selected));
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => S.Session.HasPhone && BusyText.Length == 0);
        UninstallCommand = new AsyncRelayCommand(p => UninstallAsync(p as AppRow ?? Selected), p => S.Session.HasPhone && BusyText.Length == 0 && (p as AppRow ?? Selected) is { IsSystem: false });
        PairCommand = new RelayCommand(() => Navigator.Navigate(PageId.Connect));

        OnCatalogChanged();
    }

    public override string Title => "Applications";

    public override bool FillsWindow => true;

    public ObservableCollection<AppRow> Rows => _rows;

    public ObservableCollection<Choice<string>> Categories => _categories;

    public IReadOnlyList<Choice<AppScope>> Scopes { get; } =
    [
        new("All apps", AppScope.All),
        new("Favorites", AppScope.Favorites),
        new("Recently opened", AppScope.Recent),
    ];

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                Rebuild();
            }
        }
    }

    public string Category
    {
        get => _category;
        set
        {
            if (Set(ref _category, value ?? AppCatalogFilter.AllCategories))
            {
                Rebuild();
            }
        }
    }

    public AppScope Scope
    {
        get => _scope;
        set
        {
            if (Set(ref _scope, value))
            {
                Rebuild();
            }
        }
    }

    public bool IncludeSystem
    {
        get => _includeSystem;
        set
        {
            if (Set(ref _includeSystem, value))
            {
                Rebuild();
            }
        }
    }

    public AppRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool HasSelection => Selected is not null;

    public string BusyText
    {
        get => _busyText;
        private set
        {
            if (Set(ref _busyText, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsLoading => S.Catalog.IsLoading;

    public bool IsConnected => S.Session.IsCompanionConnected;

    public bool NeedsPairing => S.Session.HasPhone && !S.Session.IsCompanionConnected;

    public bool HasApps => S.Catalog.Apps.Count > 0;

    public bool HasRows => _rows.Count > 0;

    public string Problem => S.Catalog.Problem ?? "";

    public string CountText => HasApps
        ? $"{_rows.Count} shown of {S.Catalog.Apps.Count(a => IncludeSystem || !a.SystemApp)}"
        : "";

    public string EmptyText => !S.Session.HasPhone
        ? "No phone is connected."
        : !S.Session.IsCompanionConnected
            ? "The MrDeX app on the phone is not connected. Pair and connect it on Connect Device to see the phone's apps."
            : S.Catalog.IsLoading ? "Loading apps…" : HasApps ? "No app matches." : "No apps loaded yet. Press Refresh.";

    public ICommand RefreshCommand { get; }

    public ICommand OpenDesktopCommand { get; }

    public ICommand OpenOnPhoneCommand { get; }

    public ICommand FavoriteCommand { get; }

    public ICommand PinCommand { get; }

    public ICommand InstallCommand { get; }

    public ICommand UninstallCommand { get; }

    public ICommand PairCommand { get; }

    public override void OnShown()
    {
        if (S.Session.IsCompanionConnected && !HasApps && !S.Catalog.IsLoading)
        {
            _ = S.Catalog.RefreshAsync();
        }

        foreach (var row in _rows)
        {
            row.RetryIcon();
        }
    }

    // ---------------------------------------------------------------------------------------------- list

    private void OnCatalogChanged()
    {
        _cache.Clear();
        _categories.Clear();
        _categories.Add(new Choice<string>(AppCatalogFilter.CategoryName(AppCatalogFilter.AllCategories), AppCatalogFilter.AllCategories));
        foreach (var id in AppCatalogFilter.CategoryIds(S.Catalog.Apps))
        {
            _categories.Add(new Choice<string>(AppCatalogFilter.CategoryName(id), id));
        }

        if (_categories.All(c => c.Value != Category))
        {
            Category = AppCatalogFilter.AllCategories;
        }

        Rebuild();
    }

    private void OnLibraryChanged()
    {
        foreach (var row in _cache.Values)
        {
            row.RefreshFlags();
        }

        if (Scope != AppScope.All)
        {
            Rebuild();
        }
    }

    private void OnSessionChanged(string? property)
    {
        OnPropertyChanged(nameof(NeedsPairing));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(EmptyText));
        if (property == nameof(PhoneSession.Connection))
        {
            foreach (var row in _rows)
            {
                row.RetryIcon();
            }

            if (S.Session.IsCompanionConnected && !HasApps && !S.Catalog.IsLoading)
            {
                _ = S.Catalog.RefreshAsync();
            }
        }

        CommandManager.InvalidateRequerySuggested();
    }

    private AppRow RowFor(AppEntry entry)
    {
        if (!_cache.TryGetValue(entry.Package, out var row))
        {
            row = new AppRow(entry, S);
            _cache[entry.Package] = row;
        }

        return row;
    }

    private void Rebuild()
    {
        var selectedPackage = Selected?.Package;
        IEnumerable<AppEntry> source = AppCatalogFilter.Apply(S.Catalog.Apps, Search, Category, IncludeSystem || Scope != AppScope.All);
        switch (Scope)
        {
            case AppScope.Favorites:
                source = source.Where(a => S.Library.IsFavorite(a.Package));
                break;
            case AppScope.Recent:
                var order = S.Library.Recent.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i, StringComparer.Ordinal);
                source = source.Where(a => order.ContainsKey(a.Package)).OrderBy(a => order[a.Package]);
                break;
        }

        _rows.Clear();
        foreach (var entry in source)
        {
            _rows.Add(RowFor(entry));
        }

        Selected = _rows.FirstOrDefault(r => r.Package == selectedPackage);
        OnPropertyChanged(nameof(HasApps));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(Problem));
    }

    // ---------------------------------------------------------------------------------------------- actions

    private bool CanLaunch(AppRow? row) => row is not null && S.Session.HasPhone && DesktopMode.IsSupported(S.Session.Sdk);

    private async Task LaunchInDesktopAsync(AppRow? row)
    {
        if (row is null)
        {
            return;
        }

        S.Library.AddRecent(row.Package);
        await S.Desktop.LaunchAsync(row.Package, row.Label);
        S.Notifier.Show($"{row.Label} was opened in Desktop Mode.");
    }

    private async Task OpenOnPhoneAsync(AppRow? row)
    {
        if (row is null || S.Session.Serial is not { } serial)
        {
            return;
        }

        var component = await S.Adb.ResolveLauncherActivityAsync(serial, row.Package);
        if (component is null)
        {
            S.Notifier.Show($"{row.Label} has no launcher screen to open.", isError: true);
            return;
        }

        await S.Adb.StartActivityOnDisplayAsync(serial, 0, component);
        S.Library.AddRecent(row.Package);
        S.Notifier.Show($"{row.Label} was opened on the phone's own screen. If the phone is locked, unlock it to see the app.");
    }

    private void ToggleFavorite(AppRow? row)
    {
        if (row is not null)
        {
            S.Library.SetFavorite(row.Package, !row.IsFavorite);
        }
    }

    private void TogglePin(AppRow? row)
    {
        if (row is not null && !S.Library.SetPinned(row.Package, !row.IsPinned))
        {
            S.Notifier.Show($"At most {AppLibrary.MaxPinned} apps can be pinned. Unpin one first.", isError: true);
        }
    }

    private async Task InstallAsync()
    {
        if (S.Session.Serial is not { } serial)
        {
            return;
        }

        var file = Dialogs.PickFile("Choose an app (APK) to install", "Android apps (*.apk)|*.apk");
        if (file is null)
        {
            return;
        }

        if (!Dialogs.Confirm(
                "Install app",
                $"Install \"{Path.GetFileName(file)}\" on {S.Session.PhoneName}?" + Environment.NewLine + Environment.NewLine +
                "Only install apps from sources you trust. The phone may ask you to confirm on its own screen."))
        {
            return;
        }

        BusyText = $"Installing {Path.GetFileName(file)}…";
        try
        {
            await S.Adb.InstallApkAsync(serial, file);
            S.Log.Info($"Installed {Path.GetFileName(file)} (confirmed by the user).");
            S.Notifier.Show($"{Path.GetFileName(file)} was installed.");
        }
        catch (AdbException e)
        {
            S.Notifier.Show(Describe(e), isError: true);
            return;
        }
        finally
        {
            BusyText = "";
        }

        await S.Catalog.RefreshAsync();
    }

    private async Task UninstallAsync(AppRow? row)
    {
        if (row is null || row.IsSystem || S.Session.Serial is not { } serial)
        {
            return;
        }

        if (!Dialogs.ConfirmDanger(
                "Remove app",
                $"Remove \"{row.Label}\" ({row.Package}) from {S.Session.PhoneName}?" + Environment.NewLine + Environment.NewLine +
                "The app and its data on the phone are deleted. This cannot be undone."))
        {
            return;
        }

        BusyText = $"Removing {row.Label}…";
        try
        {
            await S.Adb.UninstallAsync(serial, row.Package);
            S.Library.Forget(row.Package);
            S.Log.Info($"Removed {row.Package} (confirmed by the user).");
            S.Notifier.Show($"{row.Label} was removed.");
        }
        catch (AdbException e)
        {
            S.Notifier.Show(Describe(e), isError: true);
            return;
        }
        finally
        {
            BusyText = "";
        }

        await S.Catalog.RefreshAsync();
    }

    private static string Describe(AdbException e)
    {
        var detail = LogSanitizer.Sanitize(e.Output).Trim();
        if (detail.Length > 300)
        {
            detail = detail[..300] + "…";
        }

        return detail.Length == 0 ? e.Message : $"{e.Message} {detail}";
    }
}
