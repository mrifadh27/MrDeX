using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using MrDeX.Core.Protocol;
using MrDeX.Core.Security;

namespace MrDeX.Core.Companion;

public sealed class ConnectionLostException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>The phone that answered is not the one that was paired: its certificate is different from the pinned one.</summary>
public sealed class CertificateMismatchException(string seenFingerprintHex, Exception inner)
    : AuthenticationException("The phone's certificate is not the one that was paired.", inner)
{
    public string SeenFingerprintHex { get; } = seenFingerprintHex;
}

public enum ConnectionMode
{
    Session,
    Pair,
}

public sealed record CompanionConnectOptions
{
    public required string Host { get; init; }

    public int Port { get; init; } = ProtocolConstants.DefaultPort;

    public required CertificateIdentity Identity { get; init; }

    public required string ComputerName { get; init; }

    public required string AppVersion { get; init; }

    public ConnectionMode Mode { get; init; } = ConnectionMode.Session;

    /// <summary>Required for sessions: the pinned phone fingerprint. Ignored for pairing, where it is learned and shown.</summary>
    public string? ExpectedFingerprintHex { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

public enum PairOutcome
{
    Paired,
    DeclinedOnPhone,
    DeclinedOnComputer,
}

public sealed record PairResult(PairOutcome Outcome, string PhoneFingerprintHex, string PhoneName);

public sealed record DownloadStart(long TransferId, long Size, DateTimeOffset? Modified, ChannelReader<TransferItem> Items);

public sealed record UploadStart(long TransferId, long Offset, string Name, ChannelReader<TransferItem> Errors);

/// <summary>
/// One authenticated connection to the MrDeX companion app on a phone. Every request is answered with exactly one response;
/// DATA and EVENT frames are routed to the transfer they belong to. Dispose it to end the session.
/// </summary>
public sealed class CompanionClient : IAsyncDisposable
{
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PongTimeout = TimeSpan.FromSeconds(50);

    private readonly CompanionConnectOptions _options;
    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private readonly FrameReader _reader;
    private readonly FrameWriter _writer;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<long, Pending> _pending = new();
    private readonly ConcurrentDictionary<long, Channel<TransferItem>> _transfers = new();
    private long _nextId;
    private long _lastPongTicks = Environment.TickCount64;
    private int _disposed;
    private int _closed;
    private Task? _receiveLoop;
    private Task? _pingLoop;

    private sealed record Pending(TaskCompletionSource<RpcResponse> Completion, Action<JsonElement>? OnResultInLoop);

    /// <summary>The reader and writer used for the handshake are kept: their sequence numbers continue where they stopped.</summary>
    private CompanionClient(CompanionConnectOptions options, TcpClient tcp, SslStream ssl, string peerFingerprintHex, HelloOk hello, FrameReader reader, FrameWriter writer)
    {
        _options = options;
        _tcp = tcp;
        _ssl = ssl;
        _reader = reader;
        _writer = writer;
        PeerFingerprintHex = peerFingerprintHex;
        Hello = hello;
    }

    public string PeerFingerprintHex { get; }

    public HelloOk Hello { get; }

    public double? LastLatencyMs { get; private set; }

    public bool IsConnected => Volatile.Read(ref _closed) == 0;

    /// <summary>Raised once when the connection ends, with the reason shown to the user.</summary>
    public event Action<string>? Disconnected;

    /// <summary>Raised for events the transfer machinery does not consume (for example session.terminated).</summary>
    public event Action<PhoneEvent>? EventReceived;

    // ------------------------------------------------------------------ connect

    public static async Task<CompanionClient> ConnectAsync(CompanionConnectOptions options, CancellationToken cancellationToken = default)
    {
        if (options.Mode == ConnectionMode.Session && string.IsNullOrEmpty(options.ExpectedFingerprintHex))
        {
            throw new ArgumentException("A session needs the pinned phone fingerprint.", nameof(options));
        }

        var tcp = new TcpClient { NoDelay = true };
        SslStream? ssl = null;
        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connectCts.CancelAfter(options.ConnectTimeout);
                try
                {
                    await tcp.ConnectAsync(options.Host, options.Port, connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"Could not reach {options.Host}:{options.Port} within {options.ConnectTimeout.TotalSeconds:0} seconds.");
                }
            }

            string? seenFingerprint = null;
            string? rejectedFingerprint = null;
            var expected = options.ExpectedFingerprintHex is null ? null : Convert.FromHexString(options.ExpectedFingerprintHex);
            ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            var tls = new SslClientAuthenticationOptions
            {
                TargetHost = "mrdex-phone", // not validated: trust comes from the pinned fingerprint
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ClientCertificates = new X509CertificateCollection { options.Identity.Certificate },
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is null)
                    {
                        return false;
                    }

                    var fingerprint = SHA256.HashData(certificate.GetRawCertData());
                    seenFingerprint = Convert.ToHexStringLower(fingerprint);
                    var accepted = expected is null
                        ? options.Mode == ConnectionMode.Pair // pairing learns the fingerprint and shows a code for the people to compare
                        : CryptographicOperations.FixedTimeEquals(fingerprint, expected);
                    if (!accepted)
                    {
                        rejectedFingerprint = seenFingerprint;
                    }

                    return accepted;
                },
            };
            try
            {
                await ssl.AuthenticateAsClientAsync(tls, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthenticationException e) when (rejectedFingerprint is not null)
            {
                throw new CertificateMismatchException(rejectedFingerprint, e);
            }

            var reader = new FrameReader(ssl);
            var writer = new FrameWriter(ssl);
            var hello = new HelloMessage
            {
                Protocol = ProtocolConstants.Version,
                Role = "windows",
                Name = TrimName(options.ComputerName),
                AppVersion = options.AppVersion,
                Mode = options.Mode == ConnectionMode.Pair ? "pair" : "session",
            };
            await writer.WriteAsync(FrameType.Hello, Wire.Encode(hello), cancellationToken).ConfigureAwait(false);

            var reply = await ReadWithTimeoutAsync(reader, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false)
                ?? throw new ConnectionLostException("The phone closed the connection during the handshake.");
            if (reply.Type == FrameType.Error)
            {
                var error = Wire.Decode<RpcErrorInfo>(reply.Payload);
                throw new RpcException(error.Code, error.Message);
            }

            if (reply.Type != FrameType.HelloOk)
            {
                throw new ProtocolException("bad_request", "Unexpected reply to HELLO");
            }

            var helloOk = Wire.Decode<HelloOk>(reply.Payload);
            if (helloOk.Protocol != ProtocolConstants.Version)
            {
                throw new ProtocolException("bad_version", "The phone speaks a different protocol version");
            }

            var client = new CompanionClient(options, tcp, ssl, seenFingerprint ?? throw new ProtocolException("untrusted"), helloOk, reader, writer);
            if (options.Mode == ConnectionMode.Session)
            {
                client.StartLoops();
            }

            return client;
        }
        catch
        {
            if (ssl is not null)
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
            }

            tcp.Dispose();
            throw;
        }
    }

    private static string TrimName(string name)
    {
        var cleaned = new string([.. name.Where(c => c >= 0x20 && c != 0x7F)]).Trim();
        if (cleaned.Length == 0)
        {
            cleaned = "Windows PC";
        }

        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }

    private static async Task<Frame?> ReadWithTimeoutAsync(FrameReader reader, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            return await reader.ReadAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The phone did not answer in time.");
        }
    }

    // ------------------------------------------------------------------ pairing

    /// <summary>
    /// Runs numeric-comparison pairing on a connection opened with <see cref="ConnectionMode.Pair"/>.
    /// <paramref name="confirmCode"/> shows the six-digit code and returns whether the person at this computer says it matches.
    /// </summary>
    public async Task<PairResult> PairAsync(Func<string, CancellationToken, Task<bool>> confirmCode, CancellationToken cancellationToken = default)
    {
        if (_options.Mode != ConnectionMode.Pair)
        {
            throw new InvalidOperationException("This connection was not opened for pairing.");
        }

        var nonceA = PairingCrypto.NewNonce();
        await SendPairAsync(new PairMessage { Step = "commit", Commit = Convert.ToHexStringLower(PairingCrypto.Commit(nonceA)) }, cancellationToken).ConfigureAwait(false);

        var nonceMessage = await ReadPairAsync("nonce", TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        var nonceB = PairingCrypto.ParseHex32(nonceMessage.Nonce);
        await SendPairAsync(new PairMessage { Step = "reveal", Nonce = Convert.ToHexStringLower(nonceA) }, cancellationToken).ConfigureAwait(false);

        var code = PairingCrypto.Sas(_options.Identity.Fingerprint, Convert.FromHexString(PeerFingerprintHex), nonceA, nonceB);
        var computerAccepts = await confirmCode(code, cancellationToken).ConfigureAwait(false);

        // The phone sends its own decision once its owner chooses, then reads ours; sending ours now cannot deadlock.
        await SendPairAsync(new PairMessage { Step = "decision", Accepted = computerAccepts }, cancellationToken).ConfigureAwait(false);
        if (!computerAccepts)
        {
            return new PairResult(PairOutcome.DeclinedOnComputer, PeerFingerprintHex, Hello.Name);
        }

        var phoneDecision = await ReadPairAsync("decision", TimeSpan.FromSeconds(135), cancellationToken).ConfigureAwait(false);
        if (phoneDecision.Accepted != true)
        {
            return new PairResult(PairOutcome.DeclinedOnPhone, PeerFingerprintHex, Hello.Name);
        }

        await ReadPairAsync("done", TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        return new PairResult(PairOutcome.Paired, PeerFingerprintHex, Hello.Name);
    }

    private Task SendPairAsync(PairMessage message, CancellationToken cancellationToken) =>
        _writer.WriteAsync(FrameType.Pair, Wire.Encode(message), cancellationToken);

    private async Task<PairMessage> ReadPairAsync(string expectedStep, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var frame = await ReadWithTimeoutAsync(_reader, timeout, cancellationToken).ConfigureAwait(false)
            ?? throw new ConnectionLostException("The phone closed the connection while pairing.");
        if (frame.Type == FrameType.Error)
        {
            var error = Wire.Decode<RpcErrorInfo>(frame.Payload);
            throw new RpcException(error.Code, error.Message);
        }

        if (frame.Type != FrameType.Pair)
        {
            throw new ProtocolException("bad_request", "Pairing message expected");
        }

        var message = Wire.Decode<PairMessage>(frame.Payload);
        if (message.Step != expectedStep)
        {
            throw new ProtocolException("bad_request", "Unexpected pairing step");
        }

        return message;
    }

    // ------------------------------------------------------------------ requests

    private void StartLoops()
    {
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _pingLoop = Task.Run(() => PingLoopAsync(_cts.Token));
    }

    public async Task<JsonElement> RequestAsync(
        string op,
        object? args = null,
        TimeSpan? timeout = null,
        Action<JsonElement>? onResultInLoop = null,
        CancellationToken cancellationToken = default)
    {
        if (_options.Mode != ConnectionMode.Session)
        {
            // No receive loop runs while pairing: a request would only wait for its timeout, and the phone expects PAIR frames.
            throw new InvalidOperationException("This connection was opened for pairing only.");
        }

        if (!IsConnected)
        {
            throw new ConnectionLostException("Not connected to the phone.");
        }

        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<RpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = new Pending(completion, onResultInLoop);
        try
        {
            var payload = Wire.Encode(new { id, op, args = args ?? new { } });
            await _writer.WriteAsync(FrameType.Request, payload, cancellationToken).ConfigureAwait(false);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
            RpcResponse response;
            try
            {
                response = await completion.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"The phone did not answer '{op}' in time.");
            }

            if (!response.Ok)
            {
                var error = response.Error ?? new RpcErrorInfo { Code = "internal", Message = "Unknown error" };
                throw new RpcException(error.Code, error.Message);
            }

            return response.Result ?? default;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<DeviceStatus> GetStatusAsync(CancellationToken ct = default) =>
        DeviceStatus.From(await RequestAsync("device.status", cancellationToken: ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<AppEntry>> ListAppsAsync(CancellationToken ct = default)
    {
        var result = await RequestAsync("apps.list", timeout: TimeSpan.FromSeconds(60), cancellationToken: ct).ConfigureAwait(false);
        return [.. result.GetProperty("apps").EnumerateArray().Select(AppEntry.From).Where(a => PathRules.IsValidPackageName(a.Package))];
    }

    public async Task<byte[]> GetAppIconAsync(string package, CancellationToken ct = default)
    {
        if (!PathRules.IsValidPackageName(package))
        {
            throw new ArgumentException("Invalid package name", nameof(package));
        }

        var result = await RequestAsync("apps.icon", new { package }, cancellationToken: ct).ConfigureAwait(false);
        return Convert.FromBase64String(result.GetProperty("pngBase64").GetString() ?? "");
    }

    public async Task<IReadOnlyList<RootInfo>> GetRootsAsync(CancellationToken ct = default)
    {
        var result = await RequestAsync("files.roots", cancellationToken: ct).ConfigureAwait(false);
        return [.. result.GetProperty("roots").EnumerateArray().Select(RootInfo.From)];
    }

    public async Task<FileListing> ListFilesAsync(string rootId, string path, int offset = 0, int limit = 500, CancellationToken ct = default)
    {
        var result = await RequestAsync("files.list", new { rootId, path, offset, limit }, cancellationToken: ct).ConfigureAwait(false);
        var entries = result.GetProperty("entries").EnumerateArray()
            .Select(e => FileEntry.From(e, path))
            .Where(e => e.IsDir || !e.Name.EndsWith(".mrdexpart", StringComparison.Ordinal))
            .ToList();
        return new FileListing(entries, result.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True);
    }

    public async Task<IReadOnlyList<FileEntry>> SearchFilesAsync(string rootId, string path, string query, CancellationToken ct = default)
    {
        var result = await RequestAsync("files.search", new { rootId, path, query, limit = 200 }, timeout: TimeSpan.FromSeconds(120), cancellationToken: ct).ConfigureAwait(false);
        return [.. result.GetProperty("entries").EnumerateArray().Select(e => FileEntry.From(e, path))];
    }

    public async Task<byte[]?> GetThumbnailAsync(string rootId, string path, int sizePx = 160, CancellationToken ct = default)
    {
        try
        {
            var result = await RequestAsync("files.thumbnail", new { rootId, path, sizePx }, cancellationToken: ct).ConfigureAwait(false);
            return Convert.FromBase64String(result.GetProperty("jpegBase64").GetString() ?? "");
        }
        catch (RpcException)
        {
            return null; // no thumbnail is not an error worth showing
        }
    }

    public Task MakeDirectoryAsync(string rootId, string path, CancellationToken ct = default) =>
        RequestAsync("files.mkdir", new { rootId, path }, cancellationToken: ct);

    public Task RenameAsync(string rootId, string path, string newName, CancellationToken ct = default) =>
        RequestAsync("files.rename", new { rootId, path, newName }, cancellationToken: ct);

    public Task DeleteAsync(string rootId, string path, CancellationToken ct = default) =>
        RequestAsync("files.delete", new { rootId, path }, cancellationToken: ct);

    public Task CopyAsync(string rootId, string path, string destRootId, string destPath, CancellationToken ct = default) =>
        RequestAsync("files.copy", new { rootId, path, destRootId, destPath }, timeout: TimeSpan.FromMinutes(10), cancellationToken: ct);

    public Task MoveAsync(string rootId, string path, string destRootId, string destPath, CancellationToken ct = default) =>
        RequestAsync("files.move", new { rootId, path, destRootId, destPath }, timeout: TimeSpan.FromMinutes(10), cancellationToken: ct);

    public Task EndSessionAsync(CancellationToken ct = default) => RequestAsync("session.end", cancellationToken: ct);

    // ------------------------------------------------------------------ transfers

    /// <summary>
    /// The phone sends the response and then immediately starts streaming. The transfer is therefore registered inside the
    /// receive loop, before the request task completes, so no early chunk can be dropped.
    /// </summary>
    public async Task<DownloadStart> StartDownloadAsync(string rootId, string path, long offset, CancellationToken ct = default)
    {
        Channel<TransferItem>? channel = null;
        long registeredId = 0;
        var result = await RequestAsync(
            "files.read",
            new { rootId, path, offset },
            onResultInLoop: r =>
            {
                registeredId = r.GetProperty("transferId").GetInt64();
                channel = Channel.CreateBounded<TransferItem>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true });
                _transfers[registeredId] = channel;
            },
            cancellationToken: ct).ConfigureAwait(false);

        var size = result.GetProperty("size").GetInt64();
        var modifiedMs = result.TryGetProperty("modifiedMs", out var m) && m.TryGetInt64(out var ms) ? ms : 0;
        return new DownloadStart(registeredId, size, modifiedMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(modifiedMs) : null, channel!.Reader);
    }

    public async Task<UploadStart> StartUploadAsync(string rootId, string path, long size, string policy, bool resume, CancellationToken ct = default)
    {
        Channel<TransferItem>? channel = null;
        long registeredId = 0;
        var result = await RequestAsync(
            "files.write",
            new { rootId, path, size, policy, resume },
            onResultInLoop: r =>
            {
                registeredId = r.GetProperty("transferId").GetInt64();
                channel = Channel.CreateBounded<TransferItem>(new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest });
                _transfers[registeredId] = channel;
            },
            cancellationToken: ct).ConfigureAwait(false);

        return new UploadStart(registeredId, result.GetProperty("offset").GetInt64(), result.GetProperty("name").GetString() ?? "", channel!.Reader);
    }

    public Task SendDataAsync(long transferId, ulong offset, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        _writer.WriteAsync(FrameType.Data, DataChunk.Encode((uint)transferId, offset, data.Span), ct);

    public async Task<(string Name, long Size, string Sha256)> FinishUploadAsync(long transferId, string sha256, CancellationToken ct = default)
    {
        var result = await RequestAsync("files.finish", new { transferId, sha256 }, timeout: TimeSpan.FromMinutes(5), cancellationToken: ct).ConfigureAwait(false);
        return (result.GetProperty("name").GetString() ?? "", result.GetProperty("size").GetInt64(), result.GetProperty("sha256").GetString() ?? "");
    }

    public async Task AbortTransferAsync(long transferId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await RequestAsync("files.abort", new { transferId }, cancellationToken: cts.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is RpcException or IOException or TimeoutException or OperationCanceledException)
        {
            // best effort: the transfer is being given up either way
        }
    }

    public void ReleaseTransfer(long transferId)
    {
        if (_transfers.TryRemove(transferId, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    // ------------------------------------------------------------------ receive / keep-alive

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        string reason;
        Exception failure;
        try
        {
            while (true)
            {
                var frame = await _reader.ReadAsync(ct).ConfigureAwait(false);
                if (frame is null)
                {
                    reason = "The phone closed the connection.";
                    failure = new ConnectionLostException(reason);
                    break;
                }

                switch (frame.Type)
                {
                    case FrameType.Response:
                        HandleResponse(frame.Payload);
                        break;
                    case FrameType.Data:
                        await HandleDataAsync(frame.Payload, ct).ConfigureAwait(false);
                        break;
                    case FrameType.Event:
                        await HandleEventAsync(frame.Payload, ct).ConfigureAwait(false);
                        break;
                    case FrameType.Pong:
                        _lastPongTicks = Environment.TickCount64;
                        if (frame.Payload.Length == 8)
                        {
                            var sent = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(frame.Payload);
                            LastLatencyMs = Math.Max(0, Environment.TickCount64 - sent);
                        }

                        break;
                    case FrameType.Error:
                        var error = Wire.Decode<RpcErrorInfo>(frame.Payload);
                        throw new RpcException(error.Code, error.Message);
                    default:
                        throw new ProtocolException("bad_request", "Unexpected frame type from the phone");
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "Disconnected.";
            failure = new ConnectionLostException(reason);
        }
        catch (RpcException e)
        {
            reason = e.Message;
            failure = e;
        }
        catch (Exception e)
        {
            reason = e is ProtocolException p ? $"Protocol error ({p.Code})." : "The connection to the phone was lost.";
            failure = new ConnectionLostException(reason, e);
        }

        Close(reason, failure);
    }

    private void HandleResponse(byte[] payload)
    {
        var response = Wire.Decode<RpcResponse>(payload);
        if (!_pending.TryGetValue(response.Id, out var pending))
        {
            return; // answer to a request that timed out or was cancelled
        }

        if (response is { Ok: true, Result: { } result } && pending.OnResultInLoop is not null)
        {
            pending.OnResultInLoop(result);
        }

        pending.Completion.TrySetResult(response);
    }

    private async Task HandleDataAsync(byte[] payload, CancellationToken ct)
    {
        var parsed = DataChunk.Parse(payload);
        if (_transfers.TryGetValue(parsed.TransferId, out var channel))
        {
            await channel.Writer.WriteAsync(new TransferChunk(parsed.Offset, payload, parsed.DataStart), ct).ConfigureAwait(false);
        }
    }

    private async Task HandleEventAsync(byte[] payload, CancellationToken ct)
    {
        var e = Wire.Decode<PhoneEvent>(payload);
        switch (e.Event)
        {
            case "transfer.end" when e is { TransferId: { } endId, Sha256: { } hash }:
                await RouteAsync(endId, new TransferEnd(hash), ct).ConfigureAwait(false);
                break;
            case "transfer.error" when e is { TransferId: { } errorId }:
                await RouteAsync(errorId, new TransferFailure(e.Code ?? "io_error", e.Message ?? "Transfer failed"), ct).ConfigureAwait(false);
                break;
            default:
                EventReceived?.Invoke(e);
                break;
        }
    }

    private async Task RouteAsync(long transferId, TransferItem item, CancellationToken ct)
    {
        if (_transfers.TryGetValue(transferId, out var channel))
        {
            await channel.Writer.WriteAsync(item, ct).ConfigureAwait(false);
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PingInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (Environment.TickCount64 - _lastPongTicks > PongTimeout.TotalMilliseconds)
                {
                    Close("The phone stopped answering.", new ConnectionLostException("The phone stopped answering."));
                    return;
                }

                var stamp = new byte[8];
                System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(stamp, Environment.TickCount64);
                await _writer.WriteAsync(FrameType.Ping, stamp, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // disposing
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // the receive loop reports the failure
        }
    }

    private void Close(string reason, Exception failure)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        foreach (var pending in _pending.Values)
        {
            pending.Completion.TrySetException(failure);
        }

        foreach (var channel in _transfers.Values)
        {
            channel.Writer.TryComplete(failure);
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // already disposed
        }

        Disconnected?.Invoke(reason);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (IsConnected && _receiveLoop is not null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _writer.WriteAsync(FrameType.Bye, ReadOnlyMemory<byte>.Empty, cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // the phone will notice the closed socket
            }
        }

        Close("Disconnected.", new ConnectionLostException("Disconnected."));
        await _ssl.DisposeAsync().ConfigureAwait(false);
        _tcp.Dispose();
        foreach (var loop in new[] { _receiveLoop, _pingLoop })
        {
            if (loop is not null)
            {
                try
                {
                    await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (Exception e) when (e is TimeoutException or OperationCanceledException)
                {
                    // loops end on their own once the socket is closed
                }
            }
        }

        _cts.Dispose();
    }
}
