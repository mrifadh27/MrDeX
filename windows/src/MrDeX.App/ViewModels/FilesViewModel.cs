using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Common;
using MrDeX.Core.Companion;
using MrDeX.Core.Protocol;

namespace MrDeX.App.ViewModels;

public enum FileSort
{
    Name,
    Size,
    Modified,
}

public sealed record Crumb(string Name, string Path);

/// <summary>One file or folder on the phone, as the file list shows it. Thumbnails are requested when the row is first displayed.</summary>
public sealed class FileItem : ObservableObject
{
    private readonly Func<FileItem, Task<ImageSource?>>? _thumbnailLoader;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;

    public FileItem(FileEntry entry, string rootId, string where, Func<FileItem, Task<ImageSource?>>? thumbnailLoader)
    {
        Entry = entry;
        RootId = rootId;
        Where = where;
        _thumbnailLoader = thumbnailLoader;
    }

    public FileEntry Entry { get; }

    public string RootId { get; }

    public string Name => Entry.Name;

    public string Path => Entry.Path;

    public bool IsDir => Entry.IsDir;

    public long Size => Entry.Size;

    /// <summary>For search results: the folder the item is in. Empty in a normal listing.</summary>
    public string Where { get; }

    public string SizeText => IsDir ? "" : Format.Size(Size);

    public string ModifiedText => Entry.Modified is { } m ? m.LocalDateTime.ToString("g", CultureInfo.CurrentCulture) : "";

    public string KindText => IsDir ? "Folder" : string.IsNullOrEmpty(Entry.Mime) ? "File" : Entry.Mime;

    public bool HasThumbnailSupport => !IsDir && (Entry.Mime.StartsWith("image/", StringComparison.Ordinal) || Entry.Mime.StartsWith("video/", StringComparison.Ordinal));

    public string Glyph => IsDir ? "\uE8B7"
        : Entry.Mime.StartsWith("image/", StringComparison.Ordinal) ? "\uEB9F"
        : Entry.Mime.StartsWith("video/", StringComparison.Ordinal) ? "\uE714"
        : Entry.Mime.StartsWith("audio/", StringComparison.Ordinal) ? "\uE8D6"
        : "\uE8A5";

    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested && HasThumbnailSupport && _thumbnailLoader is not null)
            {
                _thumbnailRequested = true;
                _ = LoadAsync();
            }

            return _thumbnail;
        }
    }

    private async Task LoadAsync()
    {
        var image = await _thumbnailLoader!(this);
        if (image is not null)
        {
            _thumbnail = image;
            OnPropertyChanged(nameof(Thumbnail));
        }
    }
}

public sealed class FilesViewModel : PageViewModel
{
    private const int MaxListed = 20_000;

    private readonly ObservableCollection<RootInfo> _roots = [];
    private readonly ObservableCollection<FileItem> _items = [];
    private readonly ObservableCollection<Crumb> _crumbs = [];
    private readonly SemaphoreSlim _thumbLimit = new(3);
    private List<FileItem> _selected = [];
    private (string RootId, List<FileItem> Items, bool Cut)? _clipboard;
    private CancellationTokenSource? _loadCts;
    private RootInfo? _currentRoot;
    private string _currentPath = "";
    private string _search = "";
    private bool _isSearchResult;
    private bool _isLoading;
    private bool _truncated;
    private string _error = "";
    private FileSort _sort = FileSort.Name;
    private bool _descending;
    private bool _suppressRoot;

    public FilesViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Session.PropertyChanged += (_, e) => Ui.Post(() => OnSessionChanged(e.PropertyName));

        UpCommand = new AsyncRelayCommand(UpAsync, () => CurrentPath.Length > 0 || IsSearchResult);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => CanBrowse);
        CrumbCommand = new AsyncRelayCommand(p => p is Crumb c ? OpenFolderAsync(c.Path) : Task.CompletedTask);
        OpenCommand = new AsyncRelayCommand(p => OpenItemAsync(p as FileItem));
        SearchCommand = new AsyncRelayCommand(SearchAsync, () => CanBrowse);
        ClearSearchCommand = new AsyncRelayCommand(async () =>
        {
            Search = "";
            await RefreshAsync();
        });
        NewFolderCommand = new AsyncRelayCommand(NewFolderAsync, () => CanWrite);
        RenameCommand = new AsyncRelayCommand(RenameAsync, () => CanWrite && _selected.Count == 1);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => CanWrite && _selected.Count > 0);
        CopyCommand = new RelayCommand(() => SetClipboard(cut: false), () => CanBrowse && _selected.Count > 0);
        CutCommand = new RelayCommand(() => SetClipboard(cut: true), () => CanWrite && _selected.Count > 0);
        PasteCommand = new AsyncRelayCommand(PasteAsync, () => CanWrite && _clipboard is not null && !IsSearchResult);
        DownloadCommand = new AsyncRelayCommand(() => DownloadAsync(null), () => CanBrowse && _selected.Count > 0);
        DownloadToCommand = new AsyncRelayCommand(DownloadToAsync, () => CanBrowse && _selected.Count > 0);
        UploadCommand = new AsyncRelayCommand(UploadFilesAsync, () => CanWrite && !IsSearchResult);
        UploadFolderCommand = new AsyncRelayCommand(UploadFolderAsync, () => CanWrite && !IsSearchResult);
        OpenDownloadsCommand = new RelayCommand(() => Dialogs.OpenFolder(S.Settings.EffectiveDownloadFolder));
        ConnectCommand = new RelayCommand(() => Navigator.Navigate(PageId.Connect));
    }

    public override string Title => "File Manager";

    public override bool FillsWindow => true;

    public ObservableCollection<RootInfo> Roots => _roots;

    public ObservableCollection<FileItem> Items => _items;

    public ObservableCollection<Crumb> Crumbs => _crumbs;

    public IReadOnlyList<Choice<FileSort>> SortChoices { get; } =
    [
        new("Name", FileSort.Name),
        new("Size", FileSort.Size),
        new("Date modified", FileSort.Modified),
    ];

    public RootInfo? CurrentRoot
    {
        get => _currentRoot;
        set
        {
            if (_suppressRoot || value is null || Equals(value, _currentRoot))
            {
                return;
            }

            _currentRoot = value;
            OnPropertyChanged();
            _ = OpenRootAsync();
        }
    }

    public string CurrentPath
    {
        get => _currentPath;
        private set
        {
            if (Set(ref _currentPath, value))
            {
                RebuildCrumbs();
            }
        }
    }

    public string Search
    {
        get => _search;
        set => Set(ref _search, value);
    }

    public bool IsSearchResult
    {
        get => _isSearchResult;
        private set
        {
            if (Set(ref _isSearchResult, value))
            {
                OnPropertyChanged(nameof(ModeText));
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    public string ErrorMessage
    {
        get => _error;
        private set => Set(ref _error, value);
    }

    public FileSort SortKey
    {
        get => _sort;
        set
        {
            if (Set(ref _sort, value))
            {
                Resort();
            }
        }
    }

    public bool Descending
    {
        get => _descending;
        set
        {
            if (Set(ref _descending, value))
            {
                Resort();
            }
        }
    }

    public bool CanBrowse => S.Session.IsCompanionConnected && CurrentRoot is not null;

    public bool CanWrite => CanBrowse && CurrentRoot is { Writable: true };

    public bool IsConnected => S.Session.IsCompanionConnected;

    public bool NeedsConnection => !S.Session.IsCompanionConnected;

    public string ConnectionText => !S.Session.HasPhone
        ? "No phone is connected. Open Connect Device first."
        : "The MrDeX app on the phone is not connected. Pair and connect it on Connect Device to browse files.";

    public string ModeText => IsSearchResult ? $"Search results for \"{Search}\"" : "";

    public string StatusText
    {
        get
        {
            if (IsLoading)
            {
                return "Loading…";
            }

            var count = _items.Count;
            var text = $"{count} item{(count == 1 ? "" : "s")}";
            if (_truncated)
            {
                text += $" (only the first {MaxListed:N0} are listed)";
            }

            if (_selected.Count > 0)
            {
                var size = _selected.Where(i => !i.IsDir).Sum(i => i.Size);
                text += $" · {_selected.Count} selected" + (size > 0 ? $" ({Format.Size(size)})" : "");
            }

            if (_clipboard is { } clip)
            {
                text += $" · {clip.Items.Count} {(clip.Cut ? "cut" : "copied")}";
            }

            return text;
        }
    }

    public string DownloadFolderText => "Downloads go to " + S.Settings.EffectiveDownloadFolder;

    public string ReadOnlyText => CanBrowse && !CanWrite ? "This location is read-only: files can be downloaded but not changed." : "";

    public ICommand UpCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand CrumbCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand SearchCommand { get; }

    public ICommand ClearSearchCommand { get; }

    public ICommand NewFolderCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand DeleteCommand { get; }

    public ICommand CopyCommand { get; }

    public ICommand CutCommand { get; }

    public ICommand PasteCommand { get; }

    public ICommand DownloadCommand { get; }

    public ICommand DownloadToCommand { get; }

    public ICommand UploadCommand { get; }

    public ICommand UploadFolderCommand { get; }

    public ICommand OpenDownloadsCommand { get; }

    public ICommand ConnectCommand { get; }

    /// <summary>Called by the view when the selection of the list changes.</summary>
    public void SetSelection(IEnumerable<FileItem> selected)
    {
        _selected = selected.ToList();
        OnPropertyChanged(nameof(StatusText));
        CommandManager.InvalidateRequerySuggested();
    }

    public override void OnShown()
    {
        OnPropertyChanged(nameof(DownloadFolderText));
        if (S.Session.IsCompanionConnected && _roots.Count == 0 && !IsLoading)
        {
            _ = LoadRootsAsync();
        }
    }

    // ---------------------------------------------------------------------------------------------- loading

    private void OnSessionChanged(string? property)
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(NeedsConnection));
        OnPropertyChanged(nameof(ConnectionText));
        if (property is nameof(PhoneSession.Connection) or nameof(PhoneSession.Serial))
        {
            if (!S.Session.IsCompanionConnected)
            {
                _loadCts?.Cancel();
                _items.Clear();
                _roots.Clear();
                _currentRoot = null;
                OnPropertyChanged(nameof(CurrentRoot));
                CurrentPath = "";
                IsSearchResult = false;
                SetSelection([]);
            }
            else if (_roots.Count == 0)
            {
                _ = LoadRootsAsync();
            }
        }

        CommandManager.InvalidateRequerySuggested();
    }

    private async Task LoadRootsAsync()
    {
        IsLoading = true;
        ErrorMessage = "";
        try
        {
            var client = await S.Session.GetClientAsync();
            var roots = await client.GetRootsAsync();
            _roots.Clear();
            foreach (var root in roots)
            {
                _roots.Add(root);
            }

            if (_roots.Count == 0)
            {
                ErrorMessage = "The phone offers no folders yet. Open MrDeX on the phone and choose which folders may be shared.";
                return;
            }

            _suppressRoot = true;
            _currentRoot = _roots[0];
            OnPropertyChanged(nameof(CurrentRoot));
            _suppressRoot = false;
            CurrentPath = "";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ErrorMessage = ErrorText.Describe(e);
            return;
        }
        finally
        {
            _suppressRoot = false;
            IsLoading = false;
            OnPropertyChanged(nameof(StatusText));
        }

        await LoadAsync();
    }

    private async Task OpenRootAsync()
    {
        CurrentPath = "";
        IsSearchResult = false;
        Search = "";
        await LoadAsync();
    }

    private Task RefreshAsync()
    {
        if (_roots.Count == 0)
        {
            return LoadRootsAsync();
        }

        IsSearchResult = false;
        return LoadAsync();
    }

    private async Task OpenFolderAsync(string path)
    {
        CurrentPath = path;
        IsSearchResult = false;
        Search = "";
        await LoadAsync();
    }

    private async Task UpAsync()
    {
        if (IsSearchResult)
        {
            await RefreshAsync();
            return;
        }

        var cut = CurrentPath.LastIndexOf('/');
        await OpenFolderAsync(cut < 0 ? "" : CurrentPath[..cut]);
    }

    private async Task OpenItemAsync(FileItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsDir)
        {
            await OpenFolderAsync(item.Path);
            return;
        }

        SetSelection([item]);
        await DownloadAsync(null);
    }

    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;
        if (CurrentRoot is not { } root)
        {
            return;
        }

        var path = CurrentPath;
        IsLoading = true;
        ErrorMessage = "";
        OnPropertyChanged(nameof(StatusText));
        try
        {
            var client = await S.Session.GetClientAsync(ct);
            var entries = new List<FileEntry>();
            var truncated = false;
            while (true)
            {
                var page = await client.ListFilesAsync(root.Id, path, entries.Count, 500, ct);
                entries.AddRange(page.Entries);
                if (!page.HasMore || page.Entries.Count == 0)
                {
                    break;
                }

                if (entries.Count >= MaxListed)
                {
                    truncated = true;
                    break;
                }
            }

            ct.ThrowIfCancellationRequested();
            _truncated = truncated;
            Show(root.Id, entries, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // a newer request replaced this one
        }
        catch (Exception e)
        {
            _items.Clear();
            ErrorMessage = ErrorText.Describe(e);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                IsLoading = false;
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ReadOnlyText));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private async Task SearchAsync()
    {
        var query = Search.Trim();
        if (query.Length == 0)
        {
            await RefreshAsync();
            return;
        }

        if (CurrentRoot is not { } root)
        {
            return;
        }

        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;
        IsLoading = true;
        ErrorMessage = "";
        try
        {
            var client = await S.Session.GetClientAsync(ct);
            var found = await client.SearchFilesAsync(root.Id, CurrentPath, query, ct);
            ct.ThrowIfCancellationRequested();
            _truncated = false;
            IsSearchResult = true;
            Show(root.Id, found, "search");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            ErrorMessage = ErrorText.Describe(e);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                IsLoading = false;
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    private void Show(string rootId, IReadOnlyList<FileEntry> entries, string mode)
    {
        _items.Clear();
        foreach (var entry in Sorted(entries))
        {
            var where = mode == "search" && entry.Path.LastIndexOf('/') is var cut and > 0 ? entry.Path[..cut] : "";
            _items.Add(new FileItem(entry, rootId, where, LoadThumbnailAsync));
        }

        SetSelection([]);
    }

    private void Resort()
    {
        if (_items.Count == 0)
        {
            return;
        }

        var current = _items.ToList();
        var order = Sorted(current.Select(i => i.Entry).ToList()).Select(e => e.Path).ToList();
        var byPath = current.ToDictionary(i => i.Path, StringComparer.Ordinal);
        _items.Clear();
        foreach (var path in order)
        {
            _items.Add(byPath[path]);
        }

        SetSelection([]);
    }

    private IEnumerable<FileEntry> Sorted(IEnumerable<FileEntry> entries)
    {
        // folders always come first; the chosen order applies inside each group
        var folders = entries.Where(e => e.IsDir);
        var files = entries.Where(e => !e.IsDir);
        return Order(folders).Concat(Order(files));
    }

    private IEnumerable<FileEntry> Order(IEnumerable<FileEntry> group)
    {
        var ordered = SortKey switch
        {
            FileSort.Size => Descending ? group.OrderByDescending(e => e.Size) : group.OrderBy(e => e.Size),
            FileSort.Modified => Descending ? group.OrderByDescending(e => e.Modified) : group.OrderBy(e => e.Modified),
            _ => Descending ? group.OrderByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase) : group.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
        };
        return ordered.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
    }

    private void RebuildCrumbs()
    {
        _crumbs.Clear();
        _crumbs.Add(new Crumb(CurrentRoot?.Label ?? "Phone", ""));
        var built = "";
        foreach (var segment in CurrentPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            built = built.Length == 0 ? segment : built + "/" + segment;
            _crumbs.Add(new Crumb(segment, built));
        }
    }

    private async Task<ImageSource?> LoadThumbnailAsync(FileItem item)
    {
        await _thumbLimit.WaitAsync();
        try
        {
            if (S.Session.CurrentClient is not { } client)
            {
                return null;
            }

            var bytes = await client.GetThumbnailAsync(item.RootId, item.Path, 160);
            return bytes is null ? null : Ui.ImageFromBytes(bytes);
        }
        catch (Exception e) when (e is IOException or RpcException or TimeoutException or ObjectDisposedException or OperationCanceledException)
        {
            return null; // a missing preview is not an error
        }
        finally
        {
            _thumbLimit.Release();
        }
    }

    // ---------------------------------------------------------------------------------------------- changes on the phone

    private async Task NewFolderAsync()
    {
        if (CurrentRoot is not { } root)
        {
            return;
        }

        var name = Dialogs.Prompt("New folder", "Name of the new folder:", "New folder");
        if (name is null)
        {
            return;
        }

        if (!PathRules.IsValidSegment(name))
        {
            S.Notifier.Show("That name cannot be used for a folder on the phone.", isError: true);
            return;
        }

        var client = await S.Session.GetClientAsync();
        await client.MakeDirectoryAsync(root.Id, FolderTransfers.JoinRemote(CurrentPath, name));
        await LoadAsync();
    }

    private async Task RenameAsync()
    {
        if (_selected.Count != 1 || CurrentRoot is not { } root)
        {
            return;
        }

        var item = _selected[0];
        var name = Dialogs.Prompt("Rename", $"New name for \"{item.Name}\":", item.Name);
        if (name is null || name == item.Name)
        {
            return;
        }

        if (!PathRules.IsValidSegment(name))
        {
            S.Notifier.Show("That name cannot be used on the phone.", isError: true);
            return;
        }

        var client = await S.Session.GetClientAsync();
        await client.RenameAsync(root.Id, item.Path, name);
        await LoadAsync();
    }

    private async Task DeleteAsync()
    {
        if (_selected.Count == 0 || CurrentRoot is not { } root)
        {
            return;
        }

        var items = _selected.ToList();
        var names = string.Join(Environment.NewLine, items.Take(8).Select(i => "• " + i.Name)) + (items.Count > 8 ? $"{Environment.NewLine}… and {items.Count - 8} more" : "");
        if (!Dialogs.ConfirmDanger(
                "Delete from the phone",
                $"Delete {(items.Count == 1 ? "this item" : $"these {items.Count} items")} from {S.Session.PhoneName}?" + Environment.NewLine + Environment.NewLine + names +
                Environment.NewLine + Environment.NewLine + "Folders are deleted with everything in them. This cannot be undone."))
        {
            return;
        }

        var client = await S.Session.GetClientAsync();
        var deleted = 0;
        try
        {
            foreach (var item in items)
            {
                await client.DeleteAsync(root.Id, item.Path);
                deleted++;
            }
        }
        finally
        {
            if (deleted > 0)
            {
                S.Log.Info($"Deleted {deleted} item(s) on the phone (confirmed by the user).");
                S.Notifier.Show($"{deleted} item{(deleted == 1 ? " was" : "s were")} deleted.");
            }

            await LoadAsync();
        }
    }

    private void SetClipboard(bool cut)
    {
        if (CurrentRoot is not { } root || _selected.Count == 0)
        {
            return;
        }

        _clipboard = (root.Id, _selected.ToList(), cut);
        OnPropertyChanged(nameof(StatusText));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task PasteAsync()
    {
        if (_clipboard is not { } clip || CurrentRoot is not { } root)
        {
            return;
        }

        var clashing = clip.Items.Where(i => _items.Any(x => string.Equals(x.Name, i.Name, StringComparison.OrdinalIgnoreCase))).Select(i => i.Name).ToList();
        if (clashing.Count > 0)
        {
            S.Notifier.Show($"\"{clashing[0]}\" already exists in this folder. Rename or remove it first.", isError: true);
            return;
        }

        var client = await S.Session.GetClientAsync();
        var done = 0;
        try
        {
            foreach (var item in clip.Items)
            {
                var target = FolderTransfers.JoinRemote(CurrentPath, item.Name);
                if (clip.Cut)
                {
                    await client.MoveAsync(clip.RootId, item.Path, root.Id, target);
                }
                else
                {
                    await client.CopyAsync(clip.RootId, item.Path, root.Id, target);
                }

                done++;
            }
        }
        finally
        {
            if (clip.Cut && done == clip.Items.Count)
            {
                _clipboard = null;
            }

            if (done > 0)
            {
                S.Notifier.Show($"{done} item{(done == 1 ? " was" : "s were")} {(clip.Cut ? "moved" : "copied")}.");
            }

            await LoadAsync();
        }
    }

    // ---------------------------------------------------------------------------------------------- transfers

    private ConflictPolicy? AskConflict(IReadOnlyCollection<string> clashing, string where)
    {
        if (clashing.Count == 0)
        {
            return S.Settings.ConflictPolicy;
        }

        var names = string.Join(", ", clashing.Take(4).Select(n => $"\"{n}\"")) + (clashing.Count > 4 ? $" and {clashing.Count - 4} more" : "");
        var answer = Dialogs.YesNoCancel(
            "Name conflict",
            $"{names} already {(clashing.Count == 1 ? "exists" : "exist")} {where}." + Environment.NewLine + Environment.NewLine +
            "Yes: replace the existing item(s)" + Environment.NewLine +
            "No: keep both (the new copy gets a number)" + Environment.NewLine +
            "Cancel: do nothing");
        return answer switch
        {
            System.Windows.MessageBoxResult.Yes => ConflictPolicy.Replace,
            System.Windows.MessageBoxResult.No => ConflictPolicy.Rename,
            _ => null,
        };
    }

    private async Task DownloadToAsync()
    {
        var folder = Dialogs.PickFolder("Choose where to save the download", S.Settings.EffectiveDownloadFolder);
        if (folder is not null)
        {
            await DownloadAsync(folder);
        }
    }

    private async Task DownloadAsync(string? destination)
    {
        if (CurrentRoot is not { } root || _selected.Count == 0)
        {
            return;
        }

        var items = _selected.ToList();
        destination ??= S.Settings.EffectiveDownloadFolder;
        Directory.CreateDirectory(destination);
        var clashes = items
            .Where(i =>
            {
                var local = Path.Combine(destination, WindowsFileNames.Sanitize(i.Name));
                return i.IsDir ? Directory.Exists(local) : File.Exists(local);
            })
            .Select(i => i.Name)
            .ToList();
        if (AskConflict(clashes, "in the destination folder") is not { } policy)
        {
            return;
        }

        var client = await S.Session.GetClientAsync();
        var files = 0;
        var truncated = false;
        foreach (var item in items)
        {
            if (item.IsDir)
            {
                var summary = await FolderTransfers.QueueDownloadAsync(S.Transfers, client, root.Id, item.Path, item.Name, destination, policy, CancellationToken.None);
                files += summary.FilesQueued;
                truncated |= summary.Truncated;
            }
            else
            {
                S.Transfers.EnqueueDownload(new DownloadRequest(root.Id, item.Path, item.Name, destination, policy), item.Size);
                files++;
            }
        }

        S.Notifier.Show(
            $"{files} file{(files == 1 ? "" : "s")} queued for download." + (truncated ? " The folder was too large; only the first files were queued." : "") + " Progress is on the Transfers page.");
    }

    private async Task UploadFilesAsync()
    {
        var files = Dialogs.PickFiles("Choose files to upload to the phone");
        if (files is not null)
        {
            await UploadPathsAsync(files);
        }
    }

    private async Task UploadFolderAsync()
    {
        var folder = Dialogs.PickFolder("Choose a folder to upload to the phone");
        if (folder is not null)
        {
            await UploadPathsAsync([folder]);
        }
    }

    /// <summary>Uploads files and folders into the folder that is open. Also used by drag-and-drop from Explorer.</summary>
    public async Task UploadPathsAsync(IReadOnlyList<string> paths)
    {
        if (CurrentRoot is not { Writable: true } root || IsSearchResult)
        {
            S.Notifier.Show("Open a writable folder on the phone to upload into.", isError: true);
            return;
        }

        var entries = paths
            .Select(p => (Path: p, Name: System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(p)), IsDir: Directory.Exists(p)))
            .Where(x => x.IsDir || File.Exists(x.Path))
            .ToList();
        var skipped = entries.Where(x => !PathRules.IsValidSegment(x.Name)).Select(x => x.Name).ToList();
        entries = entries.Where(x => PathRules.IsValidSegment(x.Name)).ToList();
        if (entries.Count == 0)
        {
            S.Notifier.Show(skipped.Count > 0 ? "Those names cannot be used on the phone." : "Nothing to upload.", isError: true);
            return;
        }

        var clashes = entries
            .Where(x => _items.Any(i => string.Equals(i.Name, x.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(x => x.Name)
            .ToList();
        if (AskConflict(clashes, "in this folder on the phone") is not { } policy)
        {
            return;
        }

        var client = await S.Session.GetClientAsync();
        var queued = 0;
        var truncated = false;
        foreach (var entry in entries)
        {
            if (entry.IsDir)
            {
                var summary = await FolderTransfers.QueueUploadAsync(S.Transfers, client, entry.Path, root.Id, CurrentPath, policy, CancellationToken.None);
                queued += summary.FilesQueued;
                truncated |= summary.Truncated;
            }
            else
            {
                S.Transfers.EnqueueUpload(new UploadRequest(entry.Path, root.Id, FolderTransfers.JoinRemote(CurrentPath, entry.Name), policy));
                queued++;
            }
        }

        S.Notifier.Show(
            $"{queued} file{(queued == 1 ? "" : "s")} queued for upload." + (truncated ? " The folder was too large; only the first files were queued." : "") +
            (skipped.Count > 0 ? $" {skipped.Count} item(s) skipped because their names cannot be used on the phone." : ""));
        _ = RefreshWhenIdleAsync(root.Id, CurrentPath);
    }

    private async Task RefreshWhenIdleAsync(string rootId, string path)
    {
        try
        {
            await S.Transfers.WaitIdleAsync();
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Ui.Post(() =>
        {
            if (CurrentRoot?.Id == rootId && CurrentPath == path && !IsSearchResult)
            {
                _ = LoadAsync();
            }
        });
    }
}
