using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Common;
using MrDeX.Core.Companion;
using MrDeX.Core.Library;
using MrDeX.Core.Scrcpy;

namespace MrDeX.App.ViewModels;

/// <summary>One button on the taskbar: a pinned app, a running app, or both. A line under it shows that the app is open.</summary>
public sealed class TaskbarItem : ObservableObject
{
    private readonly AppServices _s;
    private ImageSource? _icon;
    private bool _iconRequested;

    public TaskbarItem(string package, string label, RunningApp? running, AppServices services)
    {
        Package = package;
        Label = label;
        Running = running;
        _s = services;
        if (running is not null)
        {
            running.PropertyChanged += OnRunningChanged;
        }
    }

    public string Package { get; }

    public string Label { get; }

    public RunningApp? Running { get; }

    public bool IsRunning => Running is not null;

    public bool IsMinimized => Running?.IsMinimized == true;

    public bool IsPinned => _s.Library.IsPinned(Package);

    public string PinLabel => IsPinned ? "Unpin from taskbar" : "Pin to taskbar";

    public string ToolTip => IsRunning ? (IsMinimized ? $"{Label} (minimized): click to restore" : $"{Label}: click to minimize") : $"{Label}: click to open";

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

    public void RetryIcon()
    {
        if (_icon is null)
        {
            _iconRequested = false;
            OnPropertyChanged(nameof(Icon));
        }
    }

    public void Detach()
    {
        if (Running is not null)
        {
            Running.PropertyChanged -= OnRunningChanged;
        }
    }

    private void OnRunningChanged(object? sender, PropertyChangedEventArgs e)
    {
        Ui.Post(() =>
        {
            OnPropertyChanged(nameof(IsMinimized));
            OnPropertyChanged(nameof(ToolTip));
        });
    }

    private async Task LoadIconAsync()
    {
        var icon = await _s.Icons.GetAsync(Package);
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

public sealed class DesktopWindowViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _s;
    private readonly DispatcherTimer _clock;
    private readonly ObservableCollection<AppRow> _shortcuts = [];
    private readonly ObservableCollection<TaskbarItem> _taskbar = [];
    private readonly ObservableCollection<AppRow> _results = [];
    private readonly Dictionary<string, AppRow> _rows = new(StringComparer.Ordinal);
    private string _search = "";
    private bool _menuOpen;
    private string _time = "";
    private ImageSource? _wallpaper;
    private bool _disposed;

    public DesktopWindowViewModel(AppServices services)
    {
        _s = services;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _clock.Tick += (_, _) => UpdateClock();
        _clock.Start();
        UpdateClock();

        _s.Desktop.Running.CollectionChanged += OnRunningChanged;
        _s.Library.Changed += OnLibraryChanged;
        _s.Catalog.Changed += OnCatalogChanged;
        _s.Desktop.PropertyChanged += OnDesktopChanged;
        _s.Session.PropertyChanged += OnSessionChanged;

        LaunchCommand = new AsyncRelayCommand(LaunchAsync);
        TaskbarCommand = new AsyncRelayCommand(TaskbarClickAsync);
        CloseAppCommand = new AsyncRelayCommand(CloseAsync);
        TogglePinCommand = new RelayCommand(p => TogglePin(p));
        ToggleFavoriteCommand = new RelayCommand(p => ToggleFavorite(p));
        WallpaperCommand = new RelayCommand(ChooseWallpaper);
        ClearWallpaperCommand = new RelayCommand(() => _s.Library.SetWallpaper(null));
        StopCommand = new AsyncRelayCommand(() => _s.Desktop.StopAsync(), () => _s.Desktop.IsActive);
        RefreshAppsCommand = new AsyncRelayCommand(() => _s.Catalog.RefreshAsync());
        OpenMenuCommand = new RelayCommand(() => MenuOpen = true);
        CloseMenuCommand = new RelayCommand(() => MenuOpen = false);

        RebuildAll();
        if (_s.Catalog.Apps.Count == 0 && _s.Session.IsCompanionConnected)
        {
            _ = _s.Catalog.RefreshAsync();
        }
    }

    public ObservableCollection<AppRow> Shortcuts => _shortcuts;

    public ObservableCollection<TaskbarItem> Taskbar => _taskbar;

    public ObservableCollection<AppRow> Results => _results;

    public ImageSource? Wallpaper
    {
        get => _wallpaper;
        private set => Set(ref _wallpaper, value);
    }

    public string Time
    {
        get => _time;
        private set => Set(ref _time, value);
    }

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                RebuildResults();
            }
        }
    }

    public bool MenuOpen
    {
        get => _menuOpen;
        set
        {
            if (Set(ref _menuOpen, value) && value)
            {
                Search = "";
                RebuildResults();
                if (_s.Catalog.Apps.Count == 0 && _s.Session.IsCompanionConnected)
                {
                    _ = _s.Catalog.RefreshAsync();
                }
            }
        }
    }

    public bool IsActive => _s.Desktop.IsActive;

    public string StatusText => _s.Desktop.IsActive
        ? (_s.Desktop.Layout == DesktopLayout.Workspace ? "Shared desktop is open" : "Desktop Mode is on")
        : "Desktop Mode is off. Opening an app turns it on.";

    public string CatalogHint => _s.Catalog.Apps.Count > 0
        ? ""
        : _s.Session.IsCompanionConnected
            ? (_s.Catalog.IsLoading ? "Loading the phone's apps…" : _s.Catalog.Problem ?? "No apps loaded yet.")
            : "The app list comes from the MrDeX app on the phone. Pair and connect it on the Connect Device page.";

    public bool HasShortcuts => _shortcuts.Count > 0;

    public ICommand LaunchCommand { get; }

    public ICommand TaskbarCommand { get; }

    public ICommand CloseAppCommand { get; }

    public ICommand TogglePinCommand { get; }

    public ICommand ToggleFavoriteCommand { get; }

    public ICommand WallpaperCommand { get; }

    public ICommand ClearWallpaperCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand RefreshAppsCommand { get; }

    public ICommand OpenMenuCommand { get; }

    public ICommand CloseMenuCommand { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _clock.Stop();
        _s.Desktop.Running.CollectionChanged -= OnRunningChanged;
        _s.Library.Changed -= OnLibraryChanged;
        _s.Catalog.Changed -= OnCatalogChanged;
        _s.Desktop.PropertyChanged -= OnDesktopChanged;
        _s.Session.PropertyChanged -= OnSessionChanged;
        foreach (var item in _taskbar)
        {
            item.Detach();
        }
    }

    // ---------------------------------------------------------------------------------------------- building the lists

    private void OnRunningChanged(object? sender, NotifyCollectionChangedEventArgs e) => Ui.Post(RebuildTaskbar);

    private void OnLibraryChanged() => Ui.Post(RebuildAll);

    private void OnCatalogChanged() => Ui.Post(() =>
    {
        _rows.Clear();
        RebuildAll();
        OnPropertyChanged(nameof(CatalogHint));
    });

    private void OnDesktopChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(() =>
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StatusText));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    });

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(() =>
    {
        if (e.PropertyName is nameof(PhoneSession.Connection))
        {
            foreach (var row in _rows.Values)
            {
                row.RetryIcon();
            }

            foreach (var item in _taskbar)
            {
                item.RetryIcon();
            }

            if (_s.Session.IsCompanionConnected && _s.Catalog.Apps.Count == 0)
            {
                _ = _s.Catalog.RefreshAsync();
            }
        }

        OnPropertyChanged(nameof(CatalogHint));
    });

    private void RebuildAll()
    {
        Wallpaper = _s.Library.WallpaperPath is { } path && File.Exists(path) ? Ui.ImageFromFile(path) : null;

        _shortcuts.Clear();
        foreach (var package in _s.Library.Favorites)
        {
            _shortcuts.Add(RowFor(package));
        }

        OnPropertyChanged(nameof(HasShortcuts));
        RebuildTaskbar();
        RebuildResults();
        OnPropertyChanged(nameof(CatalogHint));
    }

    private AppRow RowFor(string package)
    {
        if (!_rows.TryGetValue(package, out var row))
        {
            var entry = _s.Catalog.Find(package) ?? new AppEntry(package, package, "", 0, "", false);
            row = new AppRow(entry, _s);
            _rows[package] = row;
        }

        row.RefreshFlags();
        return row;
    }

    private void RebuildTaskbar()
    {
        foreach (var item in _taskbar)
        {
            item.Detach();
        }

        _taskbar.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in _s.Library.Pinned)
        {
            if (seen.Add(package))
            {
                _taskbar.Add(new TaskbarItem(package, LabelOf(package), _s.Desktop.Running.FirstOrDefault(r => r.Package == package), _s));
            }
        }

        foreach (var running in _s.Desktop.Running)
        {
            if (seen.Add(running.Package))
            {
                _taskbar.Add(new TaskbarItem(running.Package, running.Label, running, _s));
            }
        }
    }

    private string LabelOf(string package) => _s.Catalog.Find(package)?.Label is { Length: > 0 } label ? label : package;

    private void RebuildResults()
    {
        _results.Clear();
        foreach (var entry in AppCatalogFilter.Apply(_s.Catalog.Apps, _search, AppCatalogFilter.AllCategories, includeSystem: false).Take(200))
        {
            _results.Add(RowFor(entry.Package));
        }
    }

    private void UpdateClock() => Time = DateTime.Now.ToString("t", CultureInfo.CurrentCulture);

    // ---------------------------------------------------------------------------------------------- actions

    private async Task LaunchAsync(object? parameter)
    {
        var (package, label) = parameter switch
        {
            AppRow row => (row.Package, row.Label),
            TaskbarItem item => (item.Package, item.Label),
            _ => (null, null),
        };
        if (package is null || label is null)
        {
            return;
        }

        MenuOpen = false;
        _s.Library.AddRecent(package);
        await _s.Desktop.LaunchAsync(package, label);
    }

    private async Task TaskbarClickAsync(object? parameter)
    {
        if (parameter is not TaskbarItem item)
        {
            return;
        }

        if (item.Running is { } running)
        {
            _s.Desktop.Toggle(running);
        }
        else
        {
            await LaunchAsync(item);
        }
    }

    private async Task CloseAsync(object? parameter)
    {
        if (parameter is not TaskbarItem { Running: { } running })
        {
            return;
        }

        if (_s.Desktop.Layout == DesktopLayout.Workspace &&
            !Dialogs.ConfirmDanger("Close app", $"In the shared desktop, closing \"{running.Label}\" stops the app on the phone. Unsaved work in it can be lost. Close it?"))
        {
            return;
        }

        await _s.Desktop.CloseAsync(running);
    }

    private void TogglePin(object? parameter)
    {
        var package = parameter switch
        {
            AppRow row => row.Package,
            TaskbarItem item => item.Package,
            _ => null,
        };
        if (package is null)
        {
            return;
        }

        if (!_s.Library.SetPinned(package, !_s.Library.IsPinned(package)))
        {
            _s.Notifier.Show($"At most {AppLibrary.MaxPinned} apps can be pinned. Unpin one first.", isError: true);
        }
    }

    private void ToggleFavorite(object? parameter)
    {
        if (parameter is AppRow row)
        {
            _s.Library.SetFavorite(row.Package, !_s.Library.IsFavorite(row.Package));
        }
    }

    private void ChooseWallpaper()
    {
        var file = Dialogs.PickFile("Choose a wallpaper", "Pictures|*.png;*.jpg;*.jpeg;*.bmp|All files|*.*");
        if (file is null)
        {
            return;
        }

        if (Ui.ImageFromFile(file) is null)
        {
            _s.Notifier.Show("That file could not be used as a picture.", isError: true);
            return;
        }

        _s.Library.SetWallpaper(file);
    }
}
