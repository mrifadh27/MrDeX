using System.Net;
using System.Net.Sockets;
using MrDeX.Core.Adb;
using MrDeX.Core.Companion;
using MrDeX.Core.Protocol;
using MrDeX.Core.Security;
using MrDeX.Core.Session;
using Xunit;

namespace MrDeX.Core.Tests;

/// <summary>The progress bookkeeping of a single transfer-list entry, without any network.</summary>
public class TransferJobTests
{
    private static TransferJob NewJob() => new(
        1, TransferDirection.Download, "a.bin", "detail", 0, null,
        (_, _, _) => Task.FromResult(new TransferResult(TransferOutcome.Completed, "a.bin", 0)));

    [Fact]
    public void ProgressUpdatesAreThrottledButTheFirstFinalAndVerifyingOnesAlwaysShow()
    {
        var job = NewJob();
        var meter = new SpeedMeter(() => 0);

        job.ApplyProgress(new TransferProgress(100, 1000, "Downloading"), meter, 0);
        Assert.Equal(100, job.BytesDone);
        Assert.Equal(1000, job.TotalBytes);

        job.ApplyProgress(new TransferProgress(200, 1000, "Downloading"), meter, 50); // 50 ms later: skipped
        Assert.Equal(100, job.BytesDone);

        job.ApplyProgress(new TransferProgress(500, 1000, "Downloading"), meter, 150);
        Assert.Equal(500, job.BytesDone);
        Assert.Equal(0.5, job.Fraction, 3);

        job.ApplyProgress(new TransferProgress(1000, 1000, "Downloading"), meter, 160); // the last chunk always shows
        Assert.Equal(1000, job.BytesDone);

        job.ApplyProgress(new TransferProgress(1000, 1000, "Verifying"), meter, 161);
        Assert.Equal(TransferState.Verifying, job.State);
        Assert.Equal("Verifying", job.StateText);
        Assert.Equal("", job.SpeedText);
        Assert.Equal("", job.EtaText);
    }

    [Fact]
    public void ShowsSpeedAndTimeLeftWhileRunning()
    {
        long now = 0;
        var job = NewJob();
        var meter = new SpeedMeter(() => now);
        job.MarkRunning();

        job.ApplyProgress(new TransferProgress(0, 100_000, "Downloading"), meter, now);
        now = 1000;
        job.ApplyProgress(new TransferProgress(10_000, 100_000, "Downloading"), meter, now);

        Assert.Equal(10_000, job.SpeedBytesPerSecond, 1);
        Assert.EndsWith("/s", job.SpeedText);
        Assert.EndsWith("left", job.EtaText);
        Assert.Equal(9.0, job.Eta!.Value.TotalSeconds, 3);
        Assert.Equal("Downloading", job.StateText);
    }

    [Fact]
    public void ARetryNoteShowsUntilTheTransferMovesAgain()
    {
        var job = NewJob();
        var meter = new SpeedMeter(() => 0);
        job.MarkRunning();

        job.NoteRetry(1, new IOException("lost"));
        Assert.Contains("Trying again", job.Note);

        job.ApplyProgress(new TransferProgress(10, 100, "Downloading"), meter, 0);
        Assert.Equal("", job.Note);
    }

    [Fact]
    public void FinishedStatesDecideWhatTheButtonsCanDo()
    {
        var job = NewJob();
        Assert.True(job.CanCancel);
        Assert.False(job.CanRetry);
        Assert.False(job.IsFinished);

        job.Fail("It broke.");
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal("It broke.", job.Note);
        Assert.True(job.CanRetry);
        Assert.False(job.CanCancel);
        Assert.True(job.IsFinished);

        job.ResetForRetry();
        Assert.Equal(TransferState.Queued, job.State);
        Assert.Equal("", job.Note);
        Assert.True(job.CanCancel);
    }

    [Fact]
    public void ACompletedDownloadKnowsItsFileAndASkippedOneDoesNot()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mrdex-job");
        var done = new TransferJob(
            2, TransferDirection.Download, "a.bin", "d", 0, folder,
            (_, _, _) => Task.FromResult(new TransferResult(TransferOutcome.Completed, "a (1).bin", 10)));
        done.Complete(new TransferResult(TransferOutcome.Completed, "a (1).bin", 10));
        Assert.Equal(Path.Combine(folder, "a (1).bin"), done.ResultPath);
        Assert.True(done.CanOpen);
        Assert.Equal(1.0, done.Fraction);

        var skipped = new TransferJob(
            3, TransferDirection.Download, "b.bin", "d", 0, folder,
            (_, _, _) => Task.FromResult(new TransferResult(TransferOutcome.Skipped, "b.bin", 5)));
        skipped.Complete(new TransferResult(TransferOutcome.Skipped, "b.bin", 5));
        Assert.Equal(TransferState.Skipped, skipped.State);
        Assert.Null(skipped.ResultPath);
        Assert.False(skipped.CanOpen);
        Assert.Contains("already exists", skipped.Note);
    }

    [Fact]
    public void CancellingADownloadSaysThatTheStartedPartIsKept()
    {
        var job = NewJob();
        job.ApplyProgress(new TransferProgress(100, 1000, "Downloading"), new SpeedMeter(() => 0), 0);
        job.MarkCancelled();
        Assert.Equal(TransferState.Cancelled, job.State);
        Assert.Contains("Retry continues", job.Note);

        var fresh = NewJob();
        fresh.MarkCancelled();
        Assert.Equal("Cancelled.", fresh.Note);
    }
}

/// <summary>
/// The transfer queue, folder transfers and phone connector, using the real client and engine against <see cref="FakePhone"/>.
/// Timing-based waits poll with a generous limit instead of fixed sleeps.
/// </summary>
public sealed class SessionTests : IAsyncLifetime
{
    private readonly FakePhone _phone = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-session-" + Guid.NewGuid().ToString("N"));
    private readonly SemaphoreSlim _clientLock = new(1, 1);
    private CertificateIdentity _pc = null!;
    private CompanionClient? _client;

    /// <summary>While set and unfinished, the client provider waits; lets a test hold jobs in a known state.</summary>
    private TaskCompletionSource? _gate;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _pc = CertificateIdentity.LoadOrCreate(Path.Combine(_dir, "pc-identity.bin"), new PassthroughProtector());
        _phone.Trust(_pc.FingerprintHex);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        await _phone.DisposeAsync();
        _pc.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // temp folder: best effort
        }

        Assert.True(_phone.UnexpectedError is null, _phone.UnexpectedError);
    }

    // ------------------------------------------------------------------ helpers

    private CompanionConnectOptions Options() => new()
    {
        Host = "127.0.0.1",
        Port = _phone.Port,
        Identity = _pc,
        ComputerName = "Test PC",
        AppVersion = "1.0.0-test",
        ExpectedFingerprintHex = _phone.FingerprintHex,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>What the app's session manager does: hand out the connected client, reconnecting when it was lost.</summary>
    private async Task<CompanionClient> ProvideClientAsync(CancellationToken ct)
    {
        if (_gate is { } gate)
        {
            await gate.Task.WaitAsync(ct);
        }

        await _clientLock.WaitAsync(ct);
        try
        {
            if (_client is null || !_client.IsConnected)
            {
                if (_client is not null)
                {
                    await _client.DisposeAsync();
                }

                _client = await CompanionClient.ConnectAsync(Options(), ct);
            }

            return _client;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    private TransferQueue NewQueue(int maxParallel = 2) =>
        new(ProvideClientAsync, maxParallel, null, new RetryOptions(3, TimeSpan.FromMilliseconds(10)));

    private void CloseGate() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 20_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("The expected state was not reached in time.");
            }

            await Task.Delay(10);
        }
    }

    private static async Task WaitIdleAsync(TransferQueue queue)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await queue.WaitIdleAsync(limit.Token);
    }

    private static byte[] Data(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static void AssertSameBytes(byte[] expected, byte[] actual)
    {
        Assert.True(expected.Length == actual.Length, $"length {actual.Length}, expected {expected.Length}");
        Assert.True(expected.AsSpan().SequenceEqual(actual), "the contents differ");
    }

    private string Folder(string name = "downloads") => Path.Combine(_dir, name);

    private DownloadRequest Download(string remote, ConflictPolicy policy = ConflictPolicy.Rename) =>
        new(FakePhone.RootId, remote, Path.GetFileName(remote), Folder(), policy);

    // ------------------------------------------------------------------ queue

    [Fact(Timeout = 120_000)]
    public async Task DownloadsAndUploadsRunToCompletionAndAreVerified()
    {
        var down = Data(300_000, 1);
        var up = Data(200_000, 2);
        _phone.Files["docs/a.bin"] = down;
        var source = Path.Combine(_dir, "up.bin");
        await File.WriteAllBytesAsync(source, up);
        var queue = NewQueue();

        var d = queue.EnqueueDownload(Download("docs/a.bin"), 300_000);
        var u = queue.EnqueueUpload(new UploadRequest(source, FakePhone.RootId, "docs/up.bin", ConflictPolicy.Rename));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Completed, d.State);
        Assert.Equal(TransferState.Completed, u.State);
        AssertSameBytes(down, await File.ReadAllBytesAsync(d.ResultPath!));
        Assert.True(_phone.Files.TryGetValue("docs/up.bin", out var stored));
        AssertSameBytes(up, stored!);
        Assert.Equal(1.0, d.Fraction);
        Assert.Equal(300_000, d.BytesDone);
        Assert.True(d.CanOpen);
        Assert.False(d.CanCancel);
        Assert.False(queue.HasActive);
        Assert.Equal(2, queue.Jobs.Count);
    }

    [Fact(Timeout = 120_000)]
    public async Task AJobWaitsForAFreeSlotThenShowsEveryStage()
    {
        _phone.Files["one.bin"] = Data(50_000, 3);
        _phone.Files["two.bin"] = Data(50_000, 4);
        CloseGate();
        var queue = NewQueue(maxParallel: 1);

        var first = queue.EnqueueDownload(Download("one.bin"));
        var second = queue.EnqueueDownload(Download("two.bin"));
        var states = new List<TransferState>();
        second.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TransferJob.State))
            {
                lock (states)
                {
                    states.Add(second.State);
                }
            }
        };

        await WaitUntilAsync(() => first.State == TransferState.Running);
        Assert.Equal(TransferState.Queued, second.State);
        Assert.True(queue.HasActive);
        Assert.Equal(2, queue.ActiveCount);

        _gate!.SetResult();
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Completed, first.State);
        lock (states)
        {
            Assert.Equal(new[] { TransferState.Running, TransferState.Verifying, TransferState.Completed }, states.ToArray());
        }
    }

    [Fact(Timeout = 120_000)]
    public async Task CancellingAQueuedJobMeansItNeverStarts()
    {
        _phone.Files["one.bin"] = Data(20_000, 5);
        _phone.Files["two.bin"] = Data(20_000, 6);
        CloseGate();
        var queue = NewQueue(maxParallel: 1);
        var first = queue.EnqueueDownload(Download("one.bin"));
        var second = queue.EnqueueDownload(Download("two.bin"));
        await WaitUntilAsync(() => first.State == TransferState.Running);

        queue.Cancel(second);
        await WaitUntilAsync(() => second.State == TransferState.Cancelled);
        Assert.Equal(TransferState.Running, first.State);

        _gate!.SetResult();
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Completed, first.State);
        Assert.Single(_phone.ReadOffsets); // only the first file was ever requested
        Assert.False(File.Exists(Path.Combine(Folder(), "two.bin")));
    }

    [Fact(Timeout = 120_000)]
    public async Task CancelAllStopsEveryUnfinishedJob()
    {
        CloseGate();
        var queue = NewQueue(maxParallel: 1);
        var jobs = Enumerable.Range(0, 3).Select(i => queue.EnqueueDownload(Download($"f{i}.bin"))).ToArray();
        // Jobs start on pool threads, so which one gets the single slot first is not guaranteed; any one of them will do.
        await WaitUntilAsync(() => jobs.Any(j => j.State == TransferState.Running));

        queue.CancelAll();
        await WaitIdleAsync(queue);

        Assert.All(jobs, j => Assert.Equal(TransferState.Cancelled, j.State));
        Assert.Empty(_phone.ReadOffsets);
    }

    [Fact(Timeout = 120_000)]
    public async Task ACancelledDownloadKeepsItsPartialFileAndRetryContinuesFromIt()
    {
        var content = Data(1_500_000, 7);
        _phone.Files["big.bin"] = content;
        _phone.ChunkSize = 16_384;
        _phone.ChunkDelay = TimeSpan.FromMilliseconds(15);
        var queue = NewQueue();
        var job = queue.EnqueueDownload(Download("big.bin"), content.Length);

        await WaitUntilAsync(() => job.BytesDone > 100_000);
        queue.Cancel(job);
        await WaitUntilAsync(() => job.State == TransferState.Cancelled);

        Assert.True(File.Exists(Path.Combine(Folder(), "big.bin.mrdexpart")));
        Assert.False(File.Exists(Path.Combine(Folder(), "big.bin")));
        Assert.Contains("Retry continues", job.Note);
        Assert.True(job.CanRetry);

        _phone.ChunkDelay = TimeSpan.Zero;
        Assert.True(queue.Retry(job));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal("", job.Note);
        AssertSameBytes(content, await File.ReadAllBytesAsync(job.ResultPath!));
        var offsets = _phone.ReadOffsets.ToArray();
        Assert.Equal(2, offsets.Length);
        Assert.True(offsets[1] > 0, "the retry should have continued from the partial file");
    }

    [Fact(Timeout = 120_000)]
    public async Task ALostConnectionIsRetriedWithoutAnyActionFromThePerson()
    {
        var content = Data(300_000, 8);
        _phone.Files["data.bin"] = content;
        _phone.DropDownloadAfterChunks = 2;
        var queue = NewQueue();

        var job = queue.EnqueueDownload(Download("data.bin"));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Completed, job.State);
        AssertSameBytes(content, await File.ReadAllBytesAsync(job.ResultPath!));
        var offsets = _phone.ReadOffsets.ToArray();
        Assert.Equal(2, offsets.Length);
        Assert.InRange(offsets[1], 1L, 299_999L);
    }

    [Fact(Timeout = 120_000)]
    public async Task AFailedJobExplainsWhyAndCanBeRetried()
    {
        var queue = NewQueue();
        var job = queue.EnqueueDownload(Download("missing.bin"));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Contains("no longer on the phone", job.Note);
        Assert.True(job.CanRetry);
        Assert.False(job.CanCancel);

        _phone.Files["missing.bin"] = Data(1000, 9);
        Assert.True(queue.Retry(job));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal("", job.Note);
        Assert.False(queue.Retry(job)); // a finished job cannot be retried
    }

    [Fact(Timeout = 120_000)]
    public async Task UploadingAFileThatIsGoneFailsWithItsName()
    {
        var queue = NewQueue();
        var job = queue.EnqueueUpload(new UploadRequest(Path.Combine(_dir, "nope.bin"), FakePhone.RootId, "nope.bin", ConflictPolicy.Rename));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Contains("nope.bin", job.Note);
    }

    [Fact(Timeout = 120_000)]
    public async Task TheSkipPolicyLeavesAnExistingFileAlone()
    {
        _phone.Files["keep.bin"] = Data(100, 10);
        Directory.CreateDirectory(Folder());
        var existing = Path.Combine(Folder(), "keep.bin");
        await File.WriteAllTextAsync(existing, "mine");
        var queue = NewQueue();

        var job = queue.EnqueueDownload(Download("keep.bin", ConflictPolicy.Skip));
        await WaitIdleAsync(queue);

        Assert.Equal(TransferState.Skipped, job.State);
        Assert.Contains("already exists", job.Note);
        Assert.Equal("mine", await File.ReadAllTextAsync(existing));
        Assert.Empty(_phone.ReadOffsets);
    }

    [Fact(Timeout = 120_000)]
    public async Task OnlyFinishedJobsCanBeRemovedOrCleared()
    {
        _phone.Files["a.bin"] = Data(1000, 11);
        _phone.Files["b.bin"] = Data(1000, 12);
        CloseGate();
        var queue = NewQueue();
        var job = queue.EnqueueDownload(Download("a.bin"));
        await WaitUntilAsync(() => job.State == TransferState.Running);

        Assert.False(queue.Remove(job));
        Assert.Equal(0, queue.ClearFinished());
        Assert.Single(queue.Jobs);

        _gate!.SetResult();
        await WaitIdleAsync(queue);
        Assert.True(queue.Remove(job));
        Assert.Empty(queue.Jobs);

        queue.EnqueueDownload(Download("a.bin"));
        queue.EnqueueDownload(Download("b.bin"));
        await WaitIdleAsync(queue);
        Assert.Equal(2, queue.ClearFinished());
        Assert.Empty(queue.Jobs);
    }

    [Fact(Timeout = 120_000)]
    public async Task ReportsWhenTheQueueBecomesBusyAndIdle()
    {
        _phone.Files["a.bin"] = Data(1000, 13);
        var queue = NewQueue();
        await queue.WaitIdleAsync(); // nothing queued: returns at once
        var changes = 0;
        queue.ActivityChanged += () => Interlocked.Increment(ref changes);

        queue.EnqueueDownload(Download("a.bin"));
        await WaitIdleAsync(queue);

        await WaitUntilAsync(() => Volatile.Read(ref changes) >= 2);
        Assert.False(queue.HasActive);
        Assert.Equal(0, queue.ActiveCount);
    }

    // ------------------------------------------------------------------ folders

    private void SeedPhotos()
    {
        _phone.Files["Photos/a.jpg"] = Data(1000, 20);
        _phone.Files["Photos/trip/b.jpg"] = Data(2000, 21);
        _phone.Files["Photos/trip/day1/c.jpg"] = Data(3000, 22);
        _phone.Files["Other/x.txt"] = Data(10, 23);
        _phone.Directories["Photos/empty"] = 0;
    }

    [Fact(Timeout = 120_000)]
    public async Task WalksAPhoneFolderIncludingSubfoldersAndEmptyOnes()
    {
        SeedPhotos();
        var client = await ProvideClientAsync(CancellationToken.None);

        var tree = await RemoteTree.EnumerateFilesAsync(client, FakePhone.RootId, "Photos", CancellationToken.None);

        Expect.Sequence(["a.jpg", "trip/b.jpg", "trip/day1/c.jpg"], tree.Files.Select(f => f.RelativePath));
        Assert.Equal(new long[] { 1000, 2000, 3000 }, tree.Files.Select(f => f.Size).ToArray());
        Assert.Equal("Photos/trip/b.jpg", tree.Files[1].Path);
        Expect.Sequence(["empty", "trip", "trip/day1"], tree.Directories.OrderBy(d => d, StringComparer.Ordinal));
        Assert.False(tree.Truncated);
    }

    [Fact(Timeout = 120_000)]
    public async Task WalkingStopsAtTheFileLimit()
    {
        SeedPhotos();
        var client = await ProvideClientAsync(CancellationToken.None);

        var tree = await RemoteTree.EnumerateFilesAsync(client, FakePhone.RootId, "Photos", CancellationToken.None, maxFiles: 2);

        Assert.Equal(2, tree.Files.Count);
        Assert.True(tree.Truncated);
    }

    [Fact(Timeout = 120_000)]
    public async Task DownloadingAFolderRecreatesItOnThisComputer()
    {
        SeedPhotos();
        var client = await ProvideClientAsync(CancellationToken.None);
        var queue = NewQueue();

        var summary = await FolderTransfers.QueueDownloadAsync(
            queue, client, FakePhone.RootId, "Photos", "Photos", Folder("dl"), ConflictPolicy.Rename, CancellationToken.None);
        await WaitIdleAsync(queue);

        Assert.Equal(3, summary.FilesQueued);
        Assert.Equal(4, summary.FoldersCreated); // the folder itself, empty, trip, trip/day1
        Assert.False(summary.Truncated);
        Assert.All(queue.Jobs, j => Assert.Equal(TransferState.Completed, j.State));
        var root = Path.Combine(Folder("dl"), "Photos");
        AssertSameBytes(_phone.Files["Photos/a.jpg"], await File.ReadAllBytesAsync(Path.Combine(root, "a.jpg")));
        AssertSameBytes(_phone.Files["Photos/trip/b.jpg"], await File.ReadAllBytesAsync(Path.Combine(root, "trip", "b.jpg")));
        AssertSameBytes(_phone.Files["Photos/trip/day1/c.jpg"], await File.ReadAllBytesAsync(Path.Combine(root, "trip", "day1", "c.jpg")));
        Assert.True(Directory.Exists(Path.Combine(root, "empty")));
        Assert.False(File.Exists(Path.Combine(root, "x.txt"))); // the neighbouring folder was not touched
    }

    [Fact(Timeout = 120_000)]
    public async Task UploadingAFolderCreatesItOnThePhoneThenSendsItsFiles()
    {
        var album = Path.Combine(_dir, "Album");
        Directory.CreateDirectory(Path.Combine(album, "sub"));
        Directory.CreateDirectory(Path.Combine(album, "emptydir"));
        var a = Data(5000, 30);
        var b = Data(7000, 31);
        await File.WriteAllBytesAsync(Path.Combine(album, "a.txt"), a);
        await File.WriteAllBytesAsync(Path.Combine(album, "sub", "b.txt"), b);
        var client = await ProvideClientAsync(CancellationToken.None);
        var queue = NewQueue();

        var summary = await FolderTransfers.QueueUploadAsync(queue, client, album, FakePhone.RootId, "Music", ConflictPolicy.Rename, CancellationToken.None);
        await WaitIdleAsync(queue);

        Assert.Equal(2, summary.FilesQueued);
        Assert.Equal(3, summary.FoldersCreated); // Album, emptydir, sub
        Assert.All(queue.Jobs, j => Assert.Equal(TransferState.Completed, j.State));
        AssertSameBytes(a, _phone.Files["Music/Album/a.txt"]);
        AssertSameBytes(b, _phone.Files["Music/Album/sub/b.txt"]);
        Assert.Equal(
            new[] { "Music/Album", "Music/Album/emptydir", "Music/Album/sub" },
            _phone.Directories.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact(Timeout = 120_000)]
    public async Task UploadingAFolderAgainReusesItsFoldersAndSkipsExistingFiles()
    {
        var album = Path.Combine(_dir, "Album");
        Directory.CreateDirectory(album);
        await File.WriteAllBytesAsync(Path.Combine(album, "a.txt"), Data(100, 32));
        var client = await ProvideClientAsync(CancellationToken.None);
        var queue = NewQueue();
        await FolderTransfers.QueueUploadAsync(queue, client, album, FakePhone.RootId, "Music", ConflictPolicy.Skip, CancellationToken.None);
        await WaitIdleAsync(queue);

        var again = await FolderTransfers.QueueUploadAsync(queue, client, album, FakePhone.RootId, "Music", ConflictPolicy.Skip, CancellationToken.None);
        await WaitIdleAsync(queue);

        Assert.Equal(0, again.FoldersCreated);
        Assert.Equal(TransferState.Completed, queue.Jobs[0].State);
        Assert.Equal(TransferState.Skipped, queue.Jobs[1].State);
    }

    [Fact(Timeout = 120_000)]
    public async Task AWholeDriveCannotBeUploadedAsAFolder()
    {
        var client = await ProvideClientAsync(CancellationToken.None);
        var drive = Path.GetPathRoot(_dir)!;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            FolderTransfers.QueueUploadAsync(NewQueue(), client, drive, FakePhone.RootId, "", ConflictPolicy.Rename, CancellationToken.None));
    }
}

/// <summary>Pairing and connecting through <see cref="PhoneConnector"/>, with a fake adb that forwards to the fake phone.</summary>
public sealed class PhoneConnectorTests : IAsyncLifetime
{
    private const string Serial = "R5CT123ABC";

    private readonly FakePhone _phone = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-connector-" + Guid.NewGuid().ToString("N"));
    private CertificateIdentity _pc = null!;
    private TrustStore _trust = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _pc = CertificateIdentity.LoadOrCreate(Path.Combine(_dir, "pc-identity.bin"), new PassthroughProtector());
        _trust = new TrustStore(Path.Combine(_dir, "trust.json"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _phone.DisposeAsync();
        _pc.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // temp folder: best effort
        }

        Assert.True(_phone.UnexpectedError is null, _phone.UnexpectedError);
    }

    private FakeRunner Runner(int? port = null) => new(args =>
    {
        if (args.Contains("--remove"))
        {
            return FakeRunner.Ok();
        }

        return args.Contains("forward") ? FakeRunner.Ok($"{port ?? _phone.Port}\n") : FakeRunner.Ok();
    });

    private PhoneConnector Connector(FakeRunner runner) =>
        new(new AdbClient(runner, "adb.exe"), _pc, _trust, "Test PC", "1.0.0-test") { ConnectTimeout = TimeSpan.FromSeconds(5) };

    private static int Removals(FakeRunner runner) => runner.Calls.Count(c => c.Args.Contains("--remove"));

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private void TrustPhone(string fingerprint, string name, DateTimeOffset? lastSeen = null) =>
        _trust.Add(new TrustedPhone { Fingerprint = fingerprint, Name = name, PairedAt = DateTimeOffset.UtcNow, LastSeen = lastSeen });

    [Fact(Timeout = 60_000)]
    public async Task PairingSavesThePhoneAndLaterSessionsUseIt()
    {
        var runner = Runner();
        var connector = Connector(runner);
        string? shown = null;

        var result = await connector.PairAsync(Serial, (code, _) =>
        {
            shown = code;
            return Task.FromResult(true);
        });

        Assert.Equal(PairOutcome.Paired, result.Outcome);
        Assert.Matches(@"^\d{6}\z", shown!);
        var saved = Assert.Single(_trust.All);
        Assert.Equal(_phone.FingerprintHex, saved.Fingerprint);
        Assert.Equal("Fake Phone", saved.Name);
        Assert.Equal(Serial, saved.LastAddress);
        Assert.Equal(1, Removals(runner)); // the temporary port forward was closed

        await using (var connected = await connector.ConnectAsync(Serial))
        {
            Assert.True(connected.Client.IsConnected);
            Assert.Equal("Fake Phone", connected.Phone.Name);
            Assert.Equal(_phone.Port, connected.LocalPort);
            var status = await connected.Client.GetStatusAsync();
            Assert.InRange(status.Battery.Percent, 0, 100);
        }

        Assert.Equal(2, Removals(runner)); // and so was the session's
        Assert.NotNull(_trust.Find(_phone.FingerprintHex)!.LastSeen);
    }

    [Fact(Timeout = 60_000)]
    public async Task DecliningOnTheComputerSavesNothing()
    {
        var runner = Runner();

        var result = await Connector(runner).PairAsync(Serial, (_, _) => Task.FromResult(false));

        Assert.Equal(PairOutcome.DeclinedOnComputer, result.Outcome);
        await Task.Delay(200); // let the phone finish reading the decision before it is shut down
        Assert.Empty(_trust.All);
        Assert.Equal(1, Removals(runner));
    }

    [Fact(Timeout = 60_000)]
    public async Task ConnectingWithoutAnyPairedPhoneNeverTouchesAdb()
    {
        var runner = Runner();

        await Assert.ThrowsAsync<NotPairedException>(() => Connector(runner).ConnectAsync(Serial));

        Assert.Empty(runner.Calls);
    }

    [Fact(Timeout = 60_000)]
    public async Task APhoneThatIsNotPairedIsRefusedAndTheForwardIsClosed()
    {
        TrustPhone(new string('a', 64), "Somebody else's phone");
        var runner = Runner();

        var error = await Assert.ThrowsAsync<NotPairedException>(() => Connector(runner).ConnectAsync(Serial));

        Assert.Contains("not one of the phones paired", error.Message);
        Assert.Equal(1, Removals(runner));
        Assert.Equal(0, _phone.HelloCount); // nothing was sent to the unknown phone
    }

    [Fact(Timeout = 60_000)]
    public async Task WithSeveralPairedPhonesTheOneThatAnswersIsUsed()
    {
        TrustPhone(new string('a', 64), "Other phone", DateTimeOffset.UtcNow); // tried first: seen more recently
        TrustPhone(_phone.FingerprintHex, "Fake Phone", DateTimeOffset.UtcNow.AddDays(-3));
        _phone.Trust(_pc.FingerprintHex);

        await using var connected = await Connector(Runner()).ConnectAsync(Serial);

        Assert.Equal(_phone.FingerprintHex, connected.Phone.Fingerprint);
        Assert.Equal("Fake Phone", connected.Phone.Name);
    }

    [Fact(Timeout = 60_000)]
    public async Task APhoneThatForgotThisComputerAsksForANewPairing()
    {
        TrustPhone(_phone.FingerprintHex, "Fake Phone"); // this computer trusts the phone, but the phone no longer trusts this computer
        var runner = Runner();

        var error = await Assert.ThrowsAsync<PairingRevokedException>(() => Connector(runner).ConnectAsync(Serial));

        Assert.Equal("Fake Phone", error.PhoneName);
        Assert.Equal(1, Removals(runner));
    }

    [Fact(Timeout = 60_000)]
    public async Task AppThatIsNotRunningOnThePhoneIsExplained()
    {
        TrustPhone(_phone.FingerprintHex, "Fake Phone");
        var runner = Runner(ClosedPort());

        var error = await Assert.ThrowsAsync<CompanionUnavailableException>(() => Connector(runner).ConnectAsync(Serial));

        Assert.Contains("Open MrDeX on the phone", error.Message);
        Assert.Equal(1, Removals(runner));
    }

    [Fact(Timeout = 60_000)]
    public async Task AdbProblemsArePassedOnWithoutAForwardToClean()
    {
        TrustPhone(_phone.FingerprintHex, "Fake Phone");
        var runner = new FakeRunner(_ => FakeRunner.Fail("error: device unauthorized."));

        await Assert.ThrowsAsync<AdbException>(() => Connector(runner).ConnectAsync(Serial));

        Assert.Equal(0, Removals(runner));
    }
}
