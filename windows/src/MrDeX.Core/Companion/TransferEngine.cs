using System.Net.Sockets;
using System.Security.Cryptography;
using MrDeX.Core.Protocol;

namespace MrDeX.Core.Companion;

public sealed record DownloadRequest(string RootId, string RemotePath, string RemoteName, string LocalDirectory, ConflictPolicy Conflict);

public sealed record UploadRequest(string LocalPath, string RootId, string RemotePath, ConflictPolicy Conflict);

public sealed record RetryOptions(int MaxRetries = 3, TimeSpan? BaseDelay = null)
{
    public TimeSpan DelayFor(int attempt) => TimeSpan.FromMilliseconds((BaseDelay ?? TimeSpan.FromSeconds(1)).TotalMilliseconds * Math.Pow(2, attempt));
}

/// <summary>
/// File transfers over the companion channel. Every transfer is checked end to end with SHA-256; downloads are written to
/// <c>name.mrdexpart</c> and renamed only after the hash matches; interrupted transfers resume from where they stopped.
/// </summary>
public static class TransferEngine
{
    private const string PartialSuffix = ".mrdexpart";

    // ------------------------------------------------------------------ download

    public static async Task<TransferResult> DownloadAsync(
        CompanionClient client, DownloadRequest request, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(request.LocalDirectory);
        var finalPath = Path.Combine(request.LocalDirectory, WindowsFileNames.Sanitize(request.RemoteName));
        if (File.Exists(finalPath))
        {
            switch (request.Conflict)
            {
                case ConflictPolicy.Skip:
                    return new TransferResult(TransferOutcome.Skipped, Path.GetFileName(finalPath), new FileInfo(finalPath).Length);
                case ConflictPolicy.Rename:
                    finalPath = UniquePath(finalPath);
                    break;
                case ConflictPolicy.Replace:
                    break;
            }
        }

        var partialPath = finalPath + PartialSuffix;
        var offset = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        var restartedOnce = false;

        while (true)
        {
            DownloadStart start;
            try
            {
                start = await client.StartDownloadAsync(request.RootId, request.RemotePath, offset, ct).ConfigureAwait(false);
            }
            catch (RpcException e) when (offset > 0 && e.Code == "bad_request" && !restartedOnce)
            {
                // The partial file is longer than the phone's copy (the file changed): start over.
                File.Delete(partialPath);
                offset = 0;
                restartedOnce = true;
                continue;
            }

            string endHash;
            try
            {
                endHash = await WriteIncomingAsync(start, partialPath, offset, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await client.AbortTransferAsync(start.TransferId).ConfigureAwait(false);
                throw; // the partial file stays so the transfer can resume later
            }
            finally
            {
                client.ReleaseTransfer(start.TransferId);
            }

            progress?.Report(new TransferProgress(start.Size, start.Size, "Verifying"));
            var localHash = await HashFileAsync(partialPath, ct).ConfigureAwait(false);
            if (!string.Equals(localHash, endHash, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partialPath);
                if (offset > 0 && !restartedOnce)
                {
                    // A resumed download can only mismatch if the file changed on the phone: try once from the beginning.
                    offset = 0;
                    restartedOnce = true;
                    continue;
                }

                throw new RpcException("hash_mismatch", "The downloaded file did not match the phone's checksum, so it was discarded.");
            }

            File.Move(partialPath, finalPath, overwrite: true);
            if (start.Modified is { } modified)
            {
                File.SetLastWriteTimeUtc(finalPath, modified.UtcDateTime);
            }

            return new TransferResult(TransferOutcome.Completed, Path.GetFileName(finalPath), start.Size);
        }
    }

    private static async Task<string> WriteIncomingAsync(
        DownloadStart start, string partialPath, long offset, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        await using var file = new FileStream(partialPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 81920, useAsync: true);
        file.SetLength(offset);
        file.Seek(offset, SeekOrigin.Begin);
        var position = offset;
        string? hash = null;

        await foreach (var item in start.Items.ReadAllAsync(ct).ConfigureAwait(false))
        {
            switch (item)
            {
                case TransferChunk chunk:
                    if (chunk.Offset != (ulong)position)
                    {
                        throw new ProtocolException("bad_request", "The phone sent data at an unexpected position.");
                    }

                    await file.WriteAsync(chunk.Payload.AsMemory(chunk.Start), ct).ConfigureAwait(false);
                    position += chunk.Length;
                    progress?.Report(new TransferProgress(position, start.Size, "Downloading"));
                    break;
                case TransferEnd end:
                    hash = end.Sha256;
                    break;
                case TransferFailure failure:
                    throw new RpcException(failure.Code, failure.Message);
            }

            if (hash is not null)
            {
                break;
            }
        }

        if (hash is null)
        {
            throw new ConnectionLostException("The connection ended before the download finished.");
        }

        if (position != start.Size)
        {
            throw new IOException($"The download ended after {position} of {start.Size} bytes.");
        }

        await file.FlushAsync(ct).ConfigureAwait(false);
        return hash;
    }

    // ------------------------------------------------------------------ upload

    public static async Task<TransferResult> UploadAsync(
        CompanionClient client, UploadRequest request, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var info = new FileInfo(request.LocalPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The file to upload no longer exists.", request.LocalPath);
        }

        var size = info.Length;
        var policy = request.Conflict switch
        {
            ConflictPolicy.Replace => "replace",
            ConflictPolicy.Rename => "rename",
            _ => "fail",
        };

        UploadStart start;
        try
        {
            start = await client.StartUploadAsync(request.RootId, request.RemotePath, size, policy, resume: true, ct).ConfigureAwait(false);
        }
        catch (RpcException e) when (e.Code == "exists" && request.Conflict == ConflictPolicy.Skip)
        {
            return new TransferResult(TransferOutcome.Skipped, info.Name, size);
        }

        try
        {
            await using var file = new FileStream(request.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ProtocolConstants.DataChunkSize];
            long position = 0;

            // Bytes the phone already has still belong to the whole-file hash.
            while (position < start.Offset)
            {
                var n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, start.Offset - position)), ct).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("The file is shorter than the part the phone already has.");
                }

                sha.AppendData(buffer.AsSpan(0, n));
                position += n;
            }

            while (position < size)
            {
                ct.ThrowIfCancellationRequested();
                ThrowIfFailed(start);
                var n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - position)), ct).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("The file changed while it was being uploaded.");
                }

                sha.AppendData(buffer.AsSpan(0, n));
                await client.SendDataAsync(start.TransferId, (ulong)position, buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                position += n;
                progress?.Report(new TransferProgress(position, size, "Uploading"));
            }

            ThrowIfFailed(start);
            progress?.Report(new TransferProgress(size, size, "Verifying"));
            var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            var finished = await client.FinishUploadAsync(start.TransferId, hash, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.Completed, finished.Name, finished.Size);
        }
        catch (OperationCanceledException)
        {
            await client.AbortTransferAsync(start.TransferId).ConfigureAwait(false);
            throw;
        }
        finally
        {
            client.ReleaseTransfer(start.TransferId);
        }
    }

    private static void ThrowIfFailed(UploadStart start)
    {
        if (start.Errors.TryRead(out var item) && item is TransferFailure failure)
        {
            throw new RpcException(failure.Code, failure.Message);
        }
    }

    // ------------------------------------------------------------------ retry

    /// <summary>
    /// Runs <paramref name="attempt"/> again after a lost connection or a similar transient failure, with exponential delay.
    /// The attempt gets a fresh client each time, and resumes from the partial file or the phone's partial upload.
    /// Errors that retrying cannot fix (not_found, permission_denied, hash_mismatch, no_space ...) are rethrown immediately.
    /// </summary>
    public static async Task<T> WithRetryAsync<T>(
        Func<CancellationToken, Task<T>> attempt, RetryOptions options, Action<int, Exception>? onRetry, CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                return await attempt(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (IsTransient(e) && i < options.MaxRetries && !ct.IsCancellationRequested)
            {
                onRetry?.Invoke(i + 1, e);
                await Task.Delay(options.DelayFor(i), ct).ConfigureAwait(false);
            }
        }
    }

    public static bool IsTransient(Exception e) => e switch
    {
        ConnectionLostException => true,
        TimeoutException => true,
        SocketException => true,
        RpcException r => r.Code is "rate_limited",
        FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException => false,
        IOException => true,
        _ => false,
    };

    // ------------------------------------------------------------------ helpers

    public static string UniquePath(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !File.Exists(candidate + PartialSuffix))
            {
                return candidate;
            }
        }

        throw new IOException("Could not find a free file name.");
    }

    public static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
    }
}
