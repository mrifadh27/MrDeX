using System.Windows.Media;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Common;
using MrDeX.Core.Companion;
using MrDeX.Core.Library;

namespace MrDeX.App.ViewModels;

/// <summary>One installed app as the Applications page and the desktop launcher show it. The icon is fetched when it is first displayed.</summary>
public sealed class AppRow : ObservableObject
{
    private readonly AppServices _s;
    private ImageSource? _icon;
    private bool _iconRequested;

    public AppRow(AppEntry entry, AppServices services)
    {
        Entry = entry;
        _s = services;
    }

    public AppEntry Entry { get; }

    public string Package => Entry.Package;

    public string Label => string.IsNullOrWhiteSpace(Entry.Label) ? Entry.Package : Entry.Label;

    public string VersionText => string.IsNullOrEmpty(Entry.VersionName) ? "" : $"Version {Entry.VersionName}";

    public string CategoryText => AppCatalogFilter.CategoryName(Entry.Category);

    public string KindText => Entry.SystemApp ? "System app" : "Installed app";

    public bool IsSystem => Entry.SystemApp;

    public bool IsFavorite => _s.Library.IsFavorite(Package);

    public bool IsPinned => _s.Library.IsPinned(Package);

    public string FavoriteLabel => IsFavorite ? "Remove from favorites" : "Add to favorites";

    public string PinLabel => IsPinned ? "Unpin from taskbar" : "Pin to taskbar";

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

    public void RefreshFlags()
    {
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(FavoriteLabel));
        OnPropertyChanged(nameof(PinLabel));
    }

    /// <summary>Asks for the icon again, for example after the phone connected for the first time.</summary>
    public void RetryIcon()
    {
        if (_icon is null)
        {
            _iconRequested = false;
            OnPropertyChanged(nameof(Icon));
        }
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
