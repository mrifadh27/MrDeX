using MrDeX.Core.Protocol;

namespace MrDeX.Core.Companion;

public sealed record RemoteTreeFile(string Path, string RelativePath, long Size);

/// <param name="Directories">Relative paths of every folder below the start folder, so empty folders are recreated too.</param>
/// <param name="Truncated">True when the folder was bigger than the limits and only part of it was listed.</param>
public sealed record RemoteTreeResult(IReadOnlyList<RemoteTreeFile> Files, IReadOnlyList<string> Directories, bool Truncated);

/// <summary>Walks a folder on the phone so it can be downloaded as individual verified file transfers.</summary>
public static class RemoteTree
{
    public const int MaxFiles = 20_000;
    public const int MaxDepth = 24;
    private const int PageSize = 500;

    public static async Task<RemoteTreeResult> EnumerateFilesAsync(
        CompanionClient client, string rootId, string folderPath, CancellationToken ct, int maxFiles = MaxFiles)
    {
        var files = new List<RemoteTreeFile>();
        var directories = new List<string>();
        var truncated = false;
        var pending = new Queue<(string Path, string Relative, int Depth)>();
        pending.Enqueue((folderPath, "", 0));

        while (pending.Count > 0 && !truncated)
        {
            var (path, relative, depth) = pending.Dequeue();
            var offset = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var listing = await client.ListFilesAsync(rootId, path, offset, PageSize, ct).ConfigureAwait(false);
                foreach (var entry in listing.Entries)
                {
                    if (!PathRules.IsValidSegment(entry.Name))
                    {
                        continue; // the phone never sends these; skip rather than trust them
                    }

                    var childRelative = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                    if (entry.IsDir)
                    {
                        if (depth + 1 > MaxDepth)
                        {
                            truncated = true;
                            continue;
                        }

                        directories.Add(childRelative);
                        pending.Enqueue((entry.Path, childRelative, depth + 1));
                    }
                    else if (files.Count >= maxFiles)
                    {
                        truncated = true;
                    }
                    else
                    {
                        files.Add(new RemoteTreeFile(entry.Path, childRelative, entry.Size));
                    }
                }

                if (!listing.HasMore || listing.Entries.Count == 0)
                {
                    break;
                }

                offset += listing.Entries.Count;
            }
        }

        return new RemoteTreeResult(files, directories, truncated);
    }

    /// <summary>Maps a "/"-separated phone path to a Windows path below <paramref name="localRoot"/>, making every segment a legal file name.</summary>
    public static string ToLocalPath(string localRoot, string relativePath)
    {
        var path = localRoot;
        foreach (var segment in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, WindowsFileNames.Sanitize(segment));
        }

        return path;
    }
}

public sealed record LocalTreeFile(string FullPath, string RelativePath, long Size);

public sealed record LocalTreeResult(IReadOnlyList<LocalTreeFile> Files, IReadOnlyList<string> Directories, bool Truncated);

/// <summary>Walks a folder on this computer so it can be uploaded file by file.</summary>
public static class LocalTree
{
    public static LocalTreeResult Enumerate(string folder, int maxFiles = RemoteTree.MaxFiles)
    {
        var files = new List<LocalTreeFile>();
        var directories = new List<string>();
        var truncated = false;
        var pending = new Queue<(string Full, string Relative, int Depth)>();
        pending.Enqueue((folder, "", 0));

        while (pending.Count > 0 && !truncated)
        {
            var (full, relative, depth) = pending.Dequeue();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(full).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue; // an unreadable folder is skipped, not fatal
            }

            foreach (var entry in entries)
            {
                // Shortcuts to other places (junctions, symlinks) and hidden system files are never followed or sent.
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.Attributes.HasFlag(FileAttributes.System))
                {
                    continue;
                }

                if (!PathRules.IsValidSegment(entry.Name))
                {
                    continue; // the phone would reject the name
                }

                var childRelative = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry is DirectoryInfo)
                {
                    if (depth + 1 > RemoteTree.MaxDepth)
                    {
                        truncated = true;
                        continue;
                    }

                    directories.Add(childRelative);
                    pending.Enqueue((entry.FullName, childRelative, depth + 1));
                }
                else if (entry is FileInfo file)
                {
                    if (files.Count >= maxFiles)
                    {
                        truncated = true;
                        break;
                    }

                    files.Add(new LocalTreeFile(file.FullName, childRelative, file.Length));
                }
            }
        }

        return new LocalTreeResult(files, directories, truncated);
    }
}

/// <param name="FilesQueued">Files added to the transfer list.</param>
/// <param name="FoldersCreated">Folders created at the destination (including empty ones).</param>
/// <param name="Truncated">True when the folder was bigger than the limits; the rest was not queued.</param>
public sealed record FolderQueueSummary(int FilesQueued, int FoldersCreated, bool Truncated);

/// <summary>Folder transfers are a set of ordinary file transfers, so every file is verified, resumable and cancellable on its own.</summary>
public static class FolderTransfers
{
    /// <summary>Recreates a phone folder below <paramref name="localParent"/> and queues a download for every file in it.</summary>
    public static async Task<FolderQueueSummary> QueueDownloadAsync(
        TransferQueue queue, CompanionClient client, string rootId, string folderPath, string folderName,
        string localParent, ConflictPolicy conflict, CancellationToken ct)
    {
        var tree = await RemoteTree.EnumerateFilesAsync(client, rootId, folderPath, ct).ConfigureAwait(false);
        var localRoot = Path.Combine(localParent, WindowsFileNames.Sanitize(folderName));
        Directory.CreateDirectory(localRoot);
        foreach (var directory in tree.Directories)
        {
            Directory.CreateDirectory(RemoteTree.ToLocalPath(localRoot, directory));
        }

        foreach (var file in tree.Files)
        {
            var local = RemoteTree.ToLocalPath(localRoot, file.RelativePath);
            var remoteName = file.RelativePath[(file.RelativePath.LastIndexOf('/') + 1)..];
            queue.EnqueueDownload(
                new DownloadRequest(rootId, file.Path, remoteName, Path.GetDirectoryName(local)!, conflict),
                file.Size);
        }

        return new FolderQueueSummary(tree.Files.Count, tree.Directories.Count + 1, tree.Truncated);
    }

    /// <summary>Creates the folder (and its sub-folders) on the phone, then queues an upload for every file in it.</summary>
    public static async Task<FolderQueueSummary> QueueUploadAsync(
        TransferQueue queue, CompanionClient client, string localFolder, string rootId, string remoteParentPath,
        ConflictPolicy conflict, CancellationToken ct)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(localFolder)));
        if (name.Length == 0 || !PathRules.IsValidSegment(name))
        {
            throw new ArgumentException("Choose a folder with a normal name, not a whole drive.", nameof(localFolder));
        }

        var tree = LocalTree.Enumerate(localFolder);
        var remoteRoot = JoinRemote(remoteParentPath, name);
        var created = 0;
        foreach (var directory in new[] { "" }.Concat(tree.Directories))
        {
            var remote = directory.Length == 0 ? remoteRoot : JoinRemote(remoteRoot, directory);
            try
            {
                await client.MakeDirectoryAsync(rootId, remote, ct).ConfigureAwait(false);
                created++;
            }
            catch (RpcException e) when (e.Code == "exists")
            {
                // Uploading into a folder that is already there is fine; a file with that name would fail the upload with a clear message.
            }
        }

        foreach (var file in tree.Files)
        {
            queue.EnqueueUpload(new UploadRequest(file.FullPath, rootId, JoinRemote(remoteRoot, file.RelativePath), conflict));
        }

        return new FolderQueueSummary(tree.Files.Count, created, tree.Truncated);
    }

    public static string JoinRemote(string parent, string child) => parent.Length == 0 ? child : parent + "/" + child;
}
