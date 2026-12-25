using System.Text.Json;
using MrDeX.Core.Protocol;

namespace MrDeX.Core.Library;

/// <summary>
/// The person's own app organization: favorites, apps pinned to the desktop taskbar, recently opened apps and the desktop wallpaper.
/// It stores package names and a file path only, never anything from inside an app.
/// </summary>
public sealed class AppLibrary
{
    public const int MaxRecent = 12;
    public const int MaxPinned = 24;

    private sealed class Data
    {
        public List<string> Favorites { get; set; } = [];

        public List<string> Pinned { get; set; } = [];

        public List<string> Recent { get; set; } = [];

        public string? WallpaperPath { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _gate = new();
    private Data _data = new();

    public AppLibrary(string path)
    {
        _path = path;
        Load();
    }

    public bool LoadedFromCorruptFile { get; private set; }

    /// <summary>Raised after any change has been saved.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Favorites => Snapshot(d => d.Favorites);

    public IReadOnlyList<string> Pinned => Snapshot(d => d.Pinned);

    /// <summary>Most recent first.</summary>
    public IReadOnlyList<string> Recent => Snapshot(d => d.Recent);

    public string? WallpaperPath
    {
        get
        {
            lock (_gate)
            {
                return _data.WallpaperPath;
            }
        }
    }

    public bool IsFavorite(string package) => Snapshot(d => d.Favorites).Contains(package, StringComparer.Ordinal);

    public bool IsPinned(string package) => Snapshot(d => d.Pinned).Contains(package, StringComparer.Ordinal);

    public void SetFavorite(string package, bool value) => Mutate(d => Toggle(d.Favorites, package, value, int.MaxValue));

    /// <returns>False when the taskbar is full and the app was not added.</returns>
    public bool SetPinned(string package, bool value)
    {
        var done = true;
        Mutate(d => done = Toggle(d.Pinned, package, value, MaxPinned));
        return done;
    }

    public void AddRecent(string package) => Mutate(d =>
    {
        if (!PathRules.IsValidPackageName(package))
        {
            return;
        }

        d.Recent.RemoveAll(p => p == package);
        d.Recent.Insert(0, package);
        if (d.Recent.Count > MaxRecent)
        {
            d.Recent.RemoveRange(MaxRecent, d.Recent.Count - MaxRecent);
        }
    });

    /// <summary>Drops an app everywhere, for example after it was uninstalled.</summary>
    public void Forget(string package) => Mutate(d =>
    {
        d.Favorites.RemoveAll(p => p == package);
        d.Pinned.RemoveAll(p => p == package);
        d.Recent.RemoveAll(p => p == package);
    });

    public void SetWallpaper(string? path) => Mutate(d => d.WallpaperPath = string.IsNullOrWhiteSpace(path) ? null : path);

    private static bool Toggle(List<string> list, string package, bool value, int max)
    {
        if (!PathRules.IsValidPackageName(package))
        {
            return false;
        }

        if (!value)
        {
            list.RemoveAll(p => p == package);
            return true;
        }

        if (list.Contains(package))
        {
            return true;
        }

        if (list.Count >= max)
        {
            return false;
        }

        list.Add(package);
        return true;
    }

    private IReadOnlyList<string> Snapshot(Func<Data, List<string>> pick)
    {
        lock (_gate)
        {
            return [.. pick(_data)];
        }
    }

    private void Mutate(Action<Data> change)
    {
        lock (_gate)
        {
            change(_data);
            Save();
        }

        Changed?.Invoke();
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<Data>(File.ReadAllText(_path), Json) ?? throw new JsonException("empty");
            _data = new Data
            {
                Favorites = Clean(loaded.Favorites, int.MaxValue),
                Pinned = Clean(loaded.Pinned, MaxPinned),
                Recent = Clean(loaded.Recent, MaxRecent),
                WallpaperPath = string.IsNullOrWhiteSpace(loaded.WallpaperPath) ? null : loaded.WallpaperPath,
            };
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            LoadedFromCorruptFile = true;
            try
            {
                File.Move(_path, $"{_path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true);
            }
            catch (IOException)
            {
                // keep going with an empty library
            }
        }
    }

    // A hand-edited file may hold null entries or invalid names; keep only valid, distinct package names.
    private static List<string> Clean(List<string>? names, int max) =>
        [.. (names ?? []).Where(n => n is not null && PathRules.IsValidPackageName(n)).Distinct(StringComparer.Ordinal).Take(max)];

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_data, Json));
        File.Move(temp, _path, overwrite: true);
    }
}
