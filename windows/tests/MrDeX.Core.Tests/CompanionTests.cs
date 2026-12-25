using System.Security.Authentication;
using System.Security.Cryptography;
using MrDeX.Core.Companion;
using MrDeX.Core.Protocol;
using MrDeX.Core.Security;
using Xunit;

namespace MrDeX.Core.Tests;

/// <summary>Progress that runs inline, so a test can react at an exact point of a transfer.</summary>
internal sealed class InlineProgress(Action<TransferProgress> onReport) : IProgress<TransferProgress>
{
    public void Report(TransferProgress value) => onReport(value);
}

/// <summary>
/// The real <see cref="CompanionClient"/> and <see cref="TransferEngine"/> against <see cref="FakePhone"/>, a TLS server that speaks
/// the real protocol. These show that the Windows side pairs, pins, verifies and resumes correctly; they cannot show that a real
/// phone behaves the same, which needs the physical-device checks in docs/TEST_REPORT.md.
/// </summary>
public sealed class CompanionTests : IAsyncLifetime
{
    private readonly FakePhone _phone = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-companion-" + Guid.NewGuid().ToString("N"));
    private CertificateIdentity _pc = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _pc = CertificateIdentity.LoadOrCreate(Path.Combine(_dir, "pc-identity.bin"), new PassthroughProtector());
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

        Assert.True(_phone.UnexpectedError is null, _phone.UnexpectedError); // the client must never break the protocol
    }

    // ------------------------------------------------------------------ helpers

    private CompanionConnectOptions Options(string? expectedFingerprint, ConnectionMode mode = ConnectionMode.Session) => new()
    {
        Host = "127.0.0.1",
        Port = _phone.Port,
        Identity = _pc,
        ComputerName = "Test PC",
        AppVersion = "1.0.0-test",
        Mode = mode,
        ExpectedFingerprintHex = expectedFingerprint,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    };

    private Task<CompanionClient> ConnectSessionAsync(bool trusted = true)
    {
        if (trusted)
        {
            _phone.Trust(_pc.FingerprintHex);
        }

        return CompanionClient.ConnectAsync(Options(_phone.FingerprintHex));
    }

    private Task<CompanionClient> ConnectPairAsync() => CompanionClient.ConnectAsync(Options(null, ConnectionMode.Pair));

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

    private string LocalFolder(string name = "downloads") => Path.Combine(_dir, name);

    private static DownloadRequest Download(string remote, string folder, ConflictPolicy policy = ConflictPolicy.Rename, string? name = null) =>
        new(FakePhone.RootId, remote, name ?? Path.GetFileName(remote), folder, policy);

    // ------------------------------------------------------------------ pairing

    [Fact(Timeout = 60_000)]
    public async Task PairingShowsTheSameCodeOnBothSidesAndEstablishesTrust()
    {
        string? shown = null;
        await using (var client = await ConnectPairAsync())
        {
            var result = await client.PairAsync((code, _) =>
            {
                shown = code;
                return Task.FromResult(true);
            });

            Assert.Equal(PairOutcome.Paired, result.Outcome);
            Assert.Equal(_phone.FingerprintHex, result.PhoneFingerprintHex);
            Assert.Equal("Fake Phone", result.PhoneName);
        }

        Assert.NotNull(shown);
        Assert.Matches(@"^\d{6}$", shown);
        Assert.Equal(shown, _phone.PairingCode);
        Assert.Equal(_pc.FingerprintHex, _phone.PairedComputerFingerprint);
        Assert.True(_phone.IsTrusted(_pc.FingerprintHex));

        // The pairing result is what a session pins afterwards.
        await using var session = await ConnectSessionAsync(trusted: false);
        Assert.True(session.IsConnected);
        Assert.Equal(_phone.FingerprintHex, session.PeerFingerprintHex);
    }

    [Fact(Timeout = 60_000)]
    public async Task DecliningOnTheComputerDoesNotPair()
    {
        await using (var client = await ConnectPairAsync())
        {
            var result = await client.PairAsync((_, _) => Task.FromResult(false));
            Assert.Equal(PairOutcome.DeclinedOnComputer, result.Outcome);
        }

        await Task.Delay(200); // let the phone finish reading the decision
        Assert.False(_phone.IsTrusted(_pc.FingerprintHex));
        Assert.Null(_phone.PairedComputerFingerprint);
    }

    [Fact(Timeout = 60_000)]
    public async Task DecliningOnThePhoneDoesNotPair()
    {
        _phone.AcceptPairing = false;
        await using var client = await ConnectPairAsync();
        var result = await client.PairAsync((_, _) => Task.FromResult(true));

        Assert.Equal(PairOutcome.DeclinedOnPhone, result.Outcome);
        Assert.False(_phone.IsTrusted(_pc.FingerprintHex));
    }

    [Fact(Timeout = 60_000)]
    public async Task APairingConnectionCannotRunSessionRequests()
    {
        await using var client = await ConnectPairAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetStatusAsync()); // fails at once instead of waiting for a timeout
    }

    // ------------------------------------------------------------------ session security

    [Fact(Timeout = 60_000)]
    public async Task ASessionFromAnUnpairedComputerIsRefusedByThePhone()
    {
        var error = await Assert.ThrowsAsync<RpcException>(() => ConnectSessionAsync(trusted: false));
        Assert.Equal("untrusted", error.Code);
    }

    [Fact(Timeout = 60_000)]
    public async Task APhoneWithAnUnexpectedCertificateIsRejectedBeforeAnythingIsSent()
    {
        _phone.Trust(_pc.FingerprintHex);
        var someoneElse = new string('a', 64);

        await Assert.ThrowsAnyAsync<AuthenticationException>(() => CompanionClient.ConnectAsync(Options(someoneElse)));
        Assert.Equal(0, _phone.HelloCount);
    }

    [Fact(Timeout = 60_000)]
    public async Task ASessionWithoutAPinnedFingerprintIsNotAllowed()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CompanionClient.ConnectAsync(Options(null)));
    }

    [Fact(Timeout = 60_000)]
    public async Task NothingListensOnThatPortIsReportedAsAnError()
    {
        var closed = _phone.Port;
        await _phone.DisposeAsync();
        var options = Options(_phone.FingerprintHex) with { Port = closed, ConnectTimeout = TimeSpan.FromSeconds(3) };
        await Assert.ThrowsAnyAsync<Exception>(() => CompanionClient.ConnectAsync(options)); // SocketException (refused) or TimeoutException
    }

    // ------------------------------------------------------------------ requests

    [Fact(Timeout = 60_000)]
    public async Task StatusRootsAndListingsAreReadFromThePhone()
    {
        _phone.Files["Docs/a.txt"] = Data(10, 1);
        _phone.Files["b.bin"] = Data(20, 2);
        _phone.Partials["c.bin"] = Data(5, 3);
        await using var client = await ConnectSessionAsync();

        var status = await client.GetStatusAsync();
        Assert.Equal(87, status.Battery.Percent);
        Assert.True(status.Battery.Charging);
        Assert.Equal("usb", status.Battery.Plugged);
        Assert.Equal(30.5, status.Battery.TemperatureC);
        Assert.Equal("none", status.Thermal);
        Assert.Equal(100_000_000_000L, status.FreeBytes);

        var roots = await client.GetRootsAsync();
        var root = Assert.Single(roots);
        Assert.Equal(FakePhone.RootId, root.Id);
        Assert.True(root.Writable);

        var top = await client.ListFilesAsync(FakePhone.RootId, "");
        Expect.Sequence(["Docs", "b.bin"], top.Entries.Select(e => e.Name)); // the unfinished upload is hidden
        Assert.True(top.Entries[0].IsDir);
        Assert.Equal(20, top.Entries[1].Size);

        var docs = await client.ListFilesAsync(FakePhone.RootId, "Docs");
        var file = Assert.Single(docs.Entries);
        Assert.Equal("Docs/a.txt", file.Path);
    }

    [Fact(Timeout = 60_000)]
    public async Task OperationsThePhoneDoesNotKnowAreRefusedAndTheSessionStaysUsable()
    {
        await using var client = await ConnectSessionAsync();

        var error = await Assert.ThrowsAsync<RpcException>(() => client.RequestAsync("shell.exec", new { command = "id" }));
        Assert.Equal("unsupported_op", error.Code);

        Assert.Equal(87, (await client.GetStatusAsync()).Battery.Percent);
    }

    [Fact(Timeout = 60_000)]
    public async Task EventsThePhonePushesAreDeliveredToTheApp()
    {
        await using var client = await ConnectSessionAsync();
        var received = new TaskCompletionSource<PhoneEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += e => received.TrySetResult(e);

        await _phone.SendEventAsync(new { @event = "session.terminated", reason = "revoked" });

        var phoneEvent = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("session.terminated", phoneEvent.Event);
        Assert.Equal("revoked", phoneEvent.Reason);
    }

    [Fact(Timeout = 60_000)]
    public async Task LosingTheConnectionIsReportedAndLaterRequestsFail()
    {
        await using var client = await ConnectSessionAsync();
        var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += reason => disconnected.TrySetResult(reason);

        _phone.DropAllConnections();

        var reason = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<ConnectionLostException>(() => client.GetStatusAsync());
    }

    // ------------------------------------------------------------------ downloads

    [Fact(Timeout = 60_000)]
    public async Task ADownloadIsVerifiedByHashAndLeavesNoPartialFile()
    {
        var content = Data(300_000, 7); // several 64 KiB chunks
        _phone.Files["data.bin"] = content;
        await using var client = await ConnectSessionAsync();
        var folder = LocalFolder();
        var steps = new List<string>();

        var result = await TransferEngine.DownloadAsync(client, Download("data.bin", folder), new InlineProgress(p => steps.Add(p.Phase)), CancellationToken.None);

        Assert.Equal(TransferOutcome.Completed, result.Outcome);
        Assert.Equal(300_000L, result.Size);
        AssertSameBytes(content, await File.ReadAllBytesAsync(Path.Combine(folder, "data.bin")));
        Assert.False(File.Exists(Path.Combine(folder, "data.bin.mrdexpart")));
        Assert.Contains("Downloading", steps);
        Assert.Contains("Verifying", steps);
    }

    [Fact(Timeout = 60_000)]
    public async Task AnEmptyFileCanBeDownloaded()
    {
        _phone.Files["empty.txt"] = [];
        await using var client = await ConnectSessionAsync();

        var result = await TransferEngine.DownloadAsync(client, Download("empty.txt", LocalFolder()), null, CancellationToken.None);

        Assert.Equal(TransferOutcome.Completed, result.Outcome);
        Assert.Empty(await File.ReadAllBytesAsync(Path.Combine(LocalFolder(), "empty.txt")));
    }

    [Fact(Timeout = 60_000)]
    public async Task ADownloadResumesFromAnExistingPartialFile()
    {
        var content = Data(300_000, 8);
        _phone.Files["data.bin"] = content;
        var folder = LocalFolder();
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "data.bin.mrdexpart"), content[..100_000]);
        await using var client = await ConnectSessionAsync();

        var result = await TransferEngine.DownloadAsync(client, Download("data.bin", folder), null, CancellationToken.None);

        Assert.Equal(TransferOutcome.Completed, result.Outcome);
        Assert.Equal(100_000L, Assert.Single(_phone.ReadOffsets));
        AssertSameBytes(content, await File.ReadAllBytesAsync(Path.Combine(folder, "data.bin")));
    }

    [Fact(Timeout = 60_000)]
    public async Task AWrongChecksumDiscardsTheDownload()
    {
        _phone.Files["data.bin"] = Data(150_000, 9);
        _phone.CorruptDownloadHash = true;
        await using var client = await ConnectSessionAsync();
        var folder = LocalFolder();

        var error = await Assert.ThrowsAsync<RpcException>(() => TransferEngine.DownloadAsync(client, Download("data.bin", folder), null, CancellationToken.None));

        Assert.Equal("hash_mismatch", error.Code);
        Assert.False(File.Exists(Path.Combine(folder, "data.bin")));
        Assert.False(File.Exists(Path.Combine(folder, "data.bin.mrdexpart")));
    }

    [Fact(Timeout = 60_000)]
    public async Task AMissingFileIsReportedByThePhone()
    {
        await using var client = await ConnectSessionAsync();
        var error = await Assert.ThrowsAsync<RpcException>(() => TransferEngine.DownloadAsync(client, Download("nope.bin", LocalFolder()), null, CancellationToken.None));
        Assert.Equal("not_found", error.Code);
    }

    [Fact(Timeout = 60_000)]
    public async Task ExistingFilesAreSkippedRenamedOrReplacedAsChosen()
    {
        var content = Data(5_000, 10);
        _phone.Files["data.bin"] = content;
        var folder = LocalFolder();
        Directory.CreateDirectory(folder);
        var existing = Path.Combine(folder, "data.bin");
        byte[] original = [1, 2, 3];
        await File.WriteAllBytesAsync(existing, original);
        await using var client = await ConnectSessionAsync();

        var skipped = await TransferEngine.DownloadAsync(client, Download("data.bin", folder, ConflictPolicy.Skip), null, CancellationToken.None);
        Assert.Equal(TransferOutcome.Skipped, skipped.Outcome);
        AssertSameBytes(original, await File.ReadAllBytesAsync(existing));
        Assert.Empty(_phone.ReadOffsets); // nothing was requested from the phone

        var renamed = await TransferEngine.DownloadAsync(client, Download("data.bin", folder, ConflictPolicy.Rename), null, CancellationToken.None);
        Assert.Equal("data (1).bin", renamed.Name);
        AssertSameBytes(original, await File.ReadAllBytesAsync(existing));
        AssertSameBytes(content, await File.ReadAllBytesAsync(Path.Combine(folder, "data (1).bin")));

        var replaced = await TransferEngine.DownloadAsync(client, Download("data.bin", folder, ConflictPolicy.Replace), null, CancellationToken.None);
        Assert.Equal(TransferOutcome.Completed, replaced.Outcome);
        AssertSameBytes(content, await File.ReadAllBytesAsync(existing));
    }

    [Fact(Timeout = 60_000)]
    public async Task NamesFromThePhoneCannotEscapeTheDownloadFolder()
    {
        _phone.Files["data.bin"] = Data(1_000, 11);
        var folder = LocalFolder();
        await using var client = await ConnectSessionAsync();

        await TransferEngine.DownloadAsync(client, Download("data.bin", folder, name: @"..\..\evil:name?.txt"), null, CancellationToken.None);

        var written = Assert.Single(Directory.GetFiles(folder));
        Assert.Equal(Path.GetFullPath(folder), Path.GetDirectoryName(Path.GetFullPath(written)));
        Assert.DoesNotContain(':', Path.GetFileName(written));
        Assert.DoesNotContain('?', Path.GetFileName(written));
    }

    [Fact(Timeout = 60_000)]
    public async Task CancellingADownloadKeepsThePartialFileAndTellsThePhone()
    {
        _phone.Files["big.bin"] = Data(600_000, 12);
        _phone.ChunkDelay = TimeSpan.FromMilliseconds(40);
        await using var client = await ConnectSessionAsync();
        var folder = LocalFolder();
        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress(p =>
        {
            if (p.BytesDone > 0)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TransferEngine.DownloadAsync(client, Download("big.bin", folder), progress, cts.Token));

        Assert.True(File.Exists(Path.Combine(folder, "big.bin.mrdexpart")));
        Assert.False(File.Exists(Path.Combine(folder, "big.bin")));
        Assert.Equal(1, _phone.AbortCount);
    }

    [Fact(Timeout = 60_000)]
    public async Task ADroppedConnectionIsRetriedAndTheDownloadResumesWhereItStopped()
    {
        var content = Data(300_000, 13);
        _phone.Files["data.bin"] = content;
        _phone.DropDownloadAfterChunks = 2;
        var folder = LocalFolder();
        var retries = new List<int>();

        var result = await TransferEngine.WithRetryAsync(
            async ct =>
            {
                await using var client = await ConnectSessionAsync();
                return await TransferEngine.DownloadAsync(client, Download("data.bin", folder), null, ct);
            },
            new RetryOptions(3, TimeSpan.FromMilliseconds(10)),
            (attempt, _) => retries.Add(attempt),
            CancellationToken.None);

        Assert.Equal(TransferOutcome.Completed, result.Outcome);
        Assert.Equal(1, retries.Count);
        var offsets = _phone.ReadOffsets.ToArray();
        Assert.Equal(2, offsets.Length);
        Assert.Equal(0L, offsets[0]);
        Assert.InRange(offsets[1], 1L, 299_999L); // the second attempt continued instead of starting over
        Assert.Equal(0L, offsets[1] % 65_536);
        AssertSameBytes(content, await File.ReadAllBytesAsync(Path.Combine(folder, "data.bin")));
    }

    [Fact(Timeout = 60_000)]
    public async Task ErrorsThatRetryingCannotFixAreNotRetried()
    {
        var attempts = 0;
        await using var client = await ConnectSessionAsync();

        var error = await Assert.ThrowsAsync<RpcException>(() => TransferEngine.WithRetryAsync(
            ct =>
            {
                attempts++;
                return TransferEngine.DownloadAsync(client, Download("missing.bin", LocalFolder()), null, ct);
            },
            new RetryOptions(3, TimeSpan.FromMilliseconds(10)),
            null,
            CancellationToken.None));

        Assert.Equal("not_found", error.Code);
        Assert.Equal(1, attempts);
    }

    // ------------------------------------------------------------------ uploads

    private string LocalFile(string name, byte[] content)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact(Timeout = 60_000)]
    public async Task AnUploadIsVerifiedByTheWholeFileHash()
    {
        var content = Data(200_000, 14);
        var local = LocalFile("up.bin", content);
        await using var client = await ConnectSessionAsync();

        var result = await TransferEngine.UploadAsync(client, new UploadRequest(local, FakePhone.RootId, "up.bin", ConflictPolicy.Rename), null, CancellationToken.None);

        Assert.Equal(TransferOutcome.Completed, result.Outcome);
        Assert.Equal(200_000L, result.Size);
        AssertSameBytes(content, _phone.Files["up.bin"]);
        Assert.Empty(_phone.Partials);
        Assert.Equal(0L, Assert.Single(_phone.UploadStartOffsets));
    }

    [Fact(Timeout = 60_000)]
    public async Task AnInterruptedUploadResumesAndStillMatchesTheWholeFileHash()
    {
        var content = Data(300_000, 15);
        var local = LocalFile("up.bin", content);
        _phone.Partials["up.bin"] = content[..100_000]; // what the phone already received
        await using var client = await ConnectSessionAsync();

        var result = await TransferEngine.UploadAsync(client, new UploadRequest(local, FakePhone.RootId, "up.bin", ConflictPolicy.Rename), null, CancellationToken.None);

        Assert.Equal(TransferOutcome.Completed, result.Outcome);
        Assert.Equal(100_000L, Assert.Single(_phone.UploadStartOffsets));
        AssertSameBytes(content, _phone.Files["up.bin"]);
    }

    [Fact(Timeout = 60_000)]
    public async Task AResumedUploadWhoseEarlierPartIsDifferentIsRejectedNotAccepted()
    {
        var content = Data(300_000, 16);
        var local = LocalFile("up.bin", content);
        _phone.Partials["up.bin"] = Data(100_000, 99); // different bytes than the file on this computer
        await using var client = await ConnectSessionAsync();

        var error = await Assert.ThrowsAsync<RpcException>(() =>
            TransferEngine.UploadAsync(client, new UploadRequest(local, FakePhone.RootId, "up.bin", ConflictPolicy.Rename), null, CancellationToken.None));

        Assert.Equal("hash_mismatch", error.Code);
        Assert.False(_phone.Files.ContainsKey("up.bin"));
        Assert.Empty(_phone.Partials);
    }

    [Fact(Timeout = 60_000)]
    public async Task UploadConflictsFollowTheChosenPolicy()
    {
        byte[] original = [9, 9, 9];
        var content = Data(4_000, 17);
        var local = LocalFile("up.bin", content);
        _phone.Files["up.bin"] = original;
        await using var client = await ConnectSessionAsync();

        var skipped = await TransferEngine.UploadAsync(client, new UploadRequest(local, FakePhone.RootId, "up.bin", ConflictPolicy.Skip), null, CancellationToken.None);
        Assert.Equal(TransferOutcome.Skipped, skipped.Outcome);
        AssertSameBytes(original, _phone.Files["up.bin"]);

        var renamed = await TransferEngine.UploadAsync(client, new UploadRequest(local, FakePhone.RootId, "up.bin", ConflictPolicy.Rename), null, CancellationToken.None);
        Assert.Equal("up (1).bin", renamed.Name);
        AssertSameBytes(original, _phone.Files["up.bin"]);
        AssertSameBytes(content, _phone.Files["up (1).bin"]);

        await TransferEngine.UploadAsync(client, new UploadRequest(local, FakePhone.RootId, "up.bin", ConflictPolicy.Replace), null, CancellationToken.None);
        AssertSameBytes(content, _phone.Files["up.bin"]);
    }

    [Fact(Timeout = 60_000)]
    public async Task UploadingAFileThatDisappearedIsReported()
    {
        await using var client = await ConnectSessionAsync();
        var gone = Path.Combine(_dir, "gone.bin");

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            TransferEngine.UploadAsync(client, new UploadRequest(gone, FakePhone.RootId, "gone.bin", ConflictPolicy.Rename), null, CancellationToken.None));
    }

    // ------------------------------------------------------------------ small pure helpers

    [Fact]
    public void UniquePathNumbersTheFileAndSkipsPartials()
    {
        var folder = LocalFolder("unique");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "x");
        File.WriteAllText(Path.Combine(folder, "a (2).txt.mrdexpart"), "x");

        Assert.Equal(Path.Combine(folder, "a (1).txt"), TransferEngine.UniquePath(path));
        File.WriteAllText(Path.Combine(folder, "a (1).txt"), "x");
        Assert.Equal(Path.Combine(folder, "a (3).txt"), TransferEngine.UniquePath(path));
    }

    [Theory]
    [InlineData(typeof(ConnectionLostException), true)]
    [InlineData(typeof(TimeoutException), true)]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(FileNotFoundException), false)]
    [InlineData(typeof(UnauthorizedAccessException), false)]
    [InlineData(typeof(InvalidOperationException), false)]
    public void OnlyTransientFailuresAreRetried(Type exceptionType, bool transient)
    {
        var exception = exceptionType == typeof(ConnectionLostException)
            ? new ConnectionLostException("lost")
            : (Exception)Activator.CreateInstance(exceptionType)!;
        Assert.Equal(transient, TransferEngine.IsTransient(exception));
    }

    [Theory]
    [InlineData("rate_limited", true)]
    [InlineData("not_found", false)]
    [InlineData("permission_denied", false)]
    [InlineData("hash_mismatch", false)]
    [InlineData("no_space", false)]
    public void PhoneErrorsAreRetriedOnlyWhenWaitingHelps(string code, bool transient) =>
        Assert.Equal(transient, TransferEngine.IsTransient(new RpcException(code, "x")));

    [Fact]
    public async Task HashFileMatchesSha256()
    {
        var path = LocalFile("hash.bin", Data(70_000, 18));
        var expected = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path)));
        Assert.Equal(expected, await TransferEngine.HashFileAsync(path, CancellationToken.None));
    }
}
