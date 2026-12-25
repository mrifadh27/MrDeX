using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MrDeX.Core.Protocol;
using MrDeX.Core.Security;

namespace MrDeX.Core.Tests;

/// <summary>
/// Test only: stores secrets unchanged so identity code can be exercised on any machine. Production code uses
/// <c>DpapiProtector</c>; this class is never referenced outside the test project.
/// </summary>
internal sealed class PassthroughProtector : ISecretProtector
{
    public byte[] Protect(byte[] plain) => (byte[])plain.Clone();

    public byte[] Unprotect(byte[] protectedData) => (byte[])protectedData.Clone();
}

internal sealed class PhoneError(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// An in-process stand-in for the MrDeX companion app. It is a real TLS server on loopback that speaks the real wire protocol
/// (framing, pairing with the six-digit comparison, pinned and trusted-client checks, resumable transfers with SHA-256), so the
/// Windows client code is exercised end to end. Faults can be injected: dropped connections, wrong hashes, slow streams.
/// It is a test double: it proves the Windows side follows the protocol, not that the Android app does (that is covered by the
/// shared test vectors and by the Android tests).
/// </summary>
internal sealed class FakePhone : IAsyncDisposable
{
    public const string RootId = "primary";
    private const long ModifiedMs = 1_700_000_000_000L;

    private sealed class Transfer(long id, string key, long size)
    {
        public long Id { get; } = id;

        public string Key { get; } = key;

        public long Size { get; } = size;

        public CancellationTokenSource Cancel { get; } = new();
    }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CertificateIdentity _identity;
    private readonly string _workDir;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<TcpClient, byte> _connections = new();
    private readonly ConcurrentDictionary<FrameWriter, byte> _sessions = new();
    private readonly ConcurrentDictionary<string, byte> _trusted = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<Task> _handlers = new();
    private readonly Task _acceptLoop;
    private long _nextTransferId;
    private int _hellos;
    private int _aborts;
    private int _dropDownloadAfterChunks = -1;
    private int _disposed;

    public FakePhone()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "mrdex-fakephone-" + Guid.NewGuid().ToString("N"));
        _identity = CertificateIdentity.LoadOrCreate(Path.Combine(_workDir, "identity.bin"), new PassthroughProtector());
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public string FingerprintHex => _identity.FingerprintHex;

    /// <summary>The phone's files, keyed by path below the single root.</summary>
    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Uploads in progress, keyed by destination path.</summary>
    public ConcurrentDictionary<string, byte[]> Partials { get; } = new(StringComparer.Ordinal);

    public ConcurrentQueue<long> ReadOffsets { get; } = new();

    public ConcurrentQueue<long> UploadStartOffsets { get; } = new();

    /// <summary>Folders created with files.mkdir (and explicit empty folders a test adds).</summary>
    public ConcurrentDictionary<string, byte> Directories { get; } = new(StringComparer.Ordinal);

    /// <summary>What the phone's owner answers on the pairing screen.</summary>
    public bool AcceptPairing { get; set; } = true;

    public string? PairingCode { get; private set; }

    public string? PairedComputerFingerprint { get; private set; }

    public bool CorruptDownloadHash { get; set; }

    public int ChunkSize { get; set; } = 65_536;

    public TimeSpan ChunkDelay { get; set; } = TimeSpan.Zero;

    /// <summary>Closes the connection after this many DATA frames of the next download only; -1 disables it.</summary>
    public int DropDownloadAfterChunks
    {
        get => Volatile.Read(ref _dropDownloadAfterChunks);
        set => Volatile.Write(ref _dropDownloadAfterChunks, value);
    }

    public int HelloCount => Volatile.Read(ref _hellos);

    public int AbortCount => Volatile.Read(ref _aborts);

    /// <summary>Set when the client did something that is not a network failure (a protocol violation): tests assert it is null.</summary>
    public string? UnexpectedError { get; private set; }

    public void Trust(string computerFingerprintHex) => _trusted[computerFingerprintHex] = 0;

    public bool IsTrusted(string computerFingerprintHex) => _trusted.ContainsKey(computerFingerprintHex);

    public void DropAllConnections()
    {
        foreach (var tcp in _connections.Keys)
        {
            tcp.Dispose();
        }
    }

    public async Task SendEventAsync(object payload)
    {
        var bytes = Wire.Encode(payload);
        foreach (var writer in _sessions.Keys)
        {
            await writer.WriteAsync(FrameType.Event, bytes, _stop.Token).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ connections

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var tcp = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _connections[tcp] = 0;
                _handlers.Add(Task.Run(() => HandleAsync(tcp)));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // shutting down
        }
    }

    private async Task HandleAsync(TcpClient tcp)
    {
        try
        {
            tcp.NoDelay = true;
            var ct = _stop.Token;
            string? computerFingerprint = null;
            await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = _identity.Certificate,
                    ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    {
                        if (certificate is null)
                        {
                            return false;
                        }

                        computerFingerprint = Convert.ToHexStringLower(SHA256.HashData(certificate.GetRawCertData()));
                        return true; // like the real phone: trust is decided after HELLO, by mode
                    },
                },
                ct).ConfigureAwait(false);

            var reader = new FrameReader(ssl);
            var writer = new FrameWriter(ssl);
            var first = await reader.ReadAsync(ct).ConfigureAwait(false);
            if (first is not { Type: FrameType.Hello })
            {
                return;
            }

            var hello = Wire.Decode<HelloMessage>(first.Payload);
            Interlocked.Increment(ref _hellos);
            var pairing = hello.Mode == "pair";
            var fingerprint = computerFingerprint ?? throw new InvalidOperationException("No client certificate");
            if (!pairing && !IsTrusted(fingerprint))
            {
                await writer.WriteAsync(FrameType.Error, Wire.Encode(new RpcErrorInfo { Code = "untrusted", Message = "This computer is not paired." }), ct).ConfigureAwait(false);
                return;
            }

            if (!pairing)
            {
                _sessions[writer] = 0; // registered before HELLO_OK so a test can push an event as soon as the client connects
            }

            try
            {
                await writer.WriteAsync(
                    FrameType.HelloOk,
                    Wire.Encode(new HelloOk
                    {
                        Protocol = ProtocolConstants.Version,
                        Name = "Fake Phone",
                        AndroidVersion = "16",
                        Sdk = 36,
                        AppVersion = "1.0.0-test",
                        ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        Capabilities = ["files", "apps", "status"],
                    }),
                    ct).ConfigureAwait(false);

                if (pairing)
                {
                    await PairAsync(reader, writer, fingerprint, ct).ConfigureAwait(false);
                }
                else
                {
                    await SessionAsync(tcp, reader, writer, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _sessions.TryRemove(writer, out _);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or AuthenticationException or SocketException)
        {
            // the client went away, rejected the certificate, or the test ended
        }
        catch (Exception e)
        {
            UnexpectedError ??= e.ToString();
        }
        finally
        {
            _connections.TryRemove(tcp, out _);
            tcp.Dispose();
        }
    }

    // ------------------------------------------------------------------ pairing

    private async Task PairAsync(FrameReader reader, FrameWriter writer, string computerFingerprintHex, CancellationToken ct)
    {
        var commit = await ReadPairAsync(reader, "commit", ct).ConfigureAwait(false);
        var nonceB = PairingCrypto.NewNonce();
        await SendPairAsync(writer, new PairMessage { Step = "nonce", Nonce = PairingCrypto.ToHex(nonceB) }, ct).ConfigureAwait(false);

        var reveal = await ReadPairAsync(reader, "reveal", ct).ConfigureAwait(false);
        var nonceA = PairingCrypto.ParseHex32(reveal.Nonce);
        if (!PairingCrypto.ConstantTimeEquals(PairingCrypto.Commit(nonceA), PairingCrypto.ParseHex32(commit.Commit)))
        {
            await writer.WriteAsync(FrameType.Error, Wire.Encode(new RpcErrorInfo { Code = "bad_request", Message = "Commitment mismatch" }), ct).ConfigureAwait(false);
            return;
        }

        PairingCode = PairingCrypto.Sas(Convert.FromHexString(computerFingerprintHex), _identity.Fingerprint, nonceA, nonceB);
        await SendPairAsync(writer, new PairMessage { Step = "decision", Accepted = AcceptPairing }, ct).ConfigureAwait(false);

        var computer = await ReadPairAsync(reader, "decision", ct).ConfigureAwait(false);
        if (!AcceptPairing || computer.Accepted != true)
        {
            return;
        }

        Trust(computerFingerprintHex);
        PairedComputerFingerprint = computerFingerprintHex;
        await SendPairAsync(writer, new PairMessage { Step = "done" }, ct).ConfigureAwait(false);
    }

    private static Task SendPairAsync(FrameWriter writer, PairMessage message, CancellationToken ct) =>
        writer.WriteAsync(FrameType.Pair, Wire.Encode(message), ct);

    private static async Task<PairMessage> ReadPairAsync(FrameReader reader, string step, CancellationToken ct)
    {
        var frame = await reader.ReadAsync(ct).ConfigureAwait(false) ?? throw new IOException("The computer closed the connection.");
        if (frame.Type != FrameType.Pair)
        {
            throw new InvalidOperationException($"A PAIR frame was expected, got {frame.Type}.");
        }

        var message = Wire.Decode<PairMessage>(frame.Payload);
        if (message.Step != step)
        {
            throw new InvalidOperationException($"Pairing step '{step}' was expected, got '{message.Step}'.");
        }

        return message;
    }

    // ------------------------------------------------------------------ session

    private async Task SessionAsync(TcpClient tcp, FrameReader reader, FrameWriter writer, CancellationToken ct)
    {
        var transfers = new ConcurrentDictionary<long, Transfer>();
        try
        {
            while (true)
            {
                var frame = await reader.ReadAsync(ct).ConfigureAwait(false);
                if (frame is null)
                {
                    return;
                }

                switch (frame.Type)
                {
                    case FrameType.Ping:
                        await writer.WriteAsync(FrameType.Pong, frame.Payload, ct).ConfigureAwait(false);
                        break;
                    case FrameType.Bye:
                        return;
                    case FrameType.Request:
                        if (await HandleRequestAsync(tcp, frame, writer, transfers, ct).ConfigureAwait(false))
                        {
                            return;
                        }

                        break;
                    case FrameType.Data:
                        if (ApplyUploadData(frame, transfers) is { } problem)
                        {
                            await writer.WriteAsync(
                                FrameType.Event,
                                Wire.Encode(new { @event = "transfer.error", transferId = problem.TransferId, code = "bad_request", message = problem.Message }),
                                ct).ConfigureAwait(false);
                        }

                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected frame {frame.Type} from the computer.");
                }
            }
        }
        finally
        {
            foreach (var transfer in transfers.Values)
            {
                transfer.Cancel.Cancel();
            }
        }
    }

    private (long TransferId, string Message)? ApplyUploadData(Frame frame, ConcurrentDictionary<long, Transfer> transfers)
    {
        var parsed = DataChunk.Parse(frame.Payload);
        if (!transfers.TryGetValue(parsed.TransferId, out var transfer) || !Partials.TryGetValue(transfer.Key, out var current))
        {
            return null;
        }

        if ((long)parsed.Offset != current.Length)
        {
            return (transfer.Id, "Unexpected offset");
        }

        var count = frame.Payload.Length - parsed.DataStart;
        var next = new byte[current.Length + count];
        Buffer.BlockCopy(current, 0, next, 0, current.Length);
        Buffer.BlockCopy(frame.Payload, parsed.DataStart, next, current.Length, count);
        Partials[transfer.Key] = next;
        return null;
    }

    /// <returns>True when the session should end.</returns>
    private async Task<bool> HandleRequestAsync(TcpClient tcp, Frame frame, FrameWriter writer, ConcurrentDictionary<long, Transfer> transfers, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(frame.Payload);
        var root = document.RootElement;
        var id = root.GetProperty("id").GetInt64();
        var op = root.GetProperty("op").GetString() ?? "";
        var args = root.GetProperty("args");
        try
        {
            switch (op)
            {
                case "device.status":
                    await ReplyAsync(
                        writer,
                        id,
                        new
                        {
                            battery = new { percent = 87, charging = true, plugged = "usb", temperatureC = 30.5 },
                            thermal = "none",
                            storage = new { totalBytes = 256_000_000_000L, freeBytes = 100_000_000_000L },
                            network = new { transport = "usb" },
                        },
                        ct).ConfigureAwait(false);
                    break;

                case "files.roots":
                    await ReplyAsync(writer, id, new { roots = new[] { new { id = RootId, label = "Internal storage", kind = "saf", writable = true } } }, ct).ConfigureAwait(false);
                    break;

                case "files.list":
                    await ReplyAsync(writer, id, new { entries = ListEntries(args.TryGetProperty("path", out var dir) ? dir.GetString() ?? "" : ""), hasMore = false }, ct).ConfigureAwait(false);
                    break;

                case "files.mkdir":
                    {
                        var made = args.GetProperty("path").GetString() ?? "";
                        if (made.Length == 0)
                        {
                            throw new PhoneError("bad_request", "A folder name is required");
                        }

                        if (!Directories.TryAdd(made, 0) || Files.Keys.Any(k => k.StartsWith(made + "/", StringComparison.Ordinal)))
                        {
                            throw new PhoneError("exists", "Already exists");
                        }

                        await ReplyAsync(writer, id, new { }, ct).ConfigureAwait(false);
                        break;
                    }

                case "files.read":
                    await StartDownloadAsync(tcp, writer, id, args, transfers, ct).ConfigureAwait(false);
                    break;

                case "files.write":
                    await StartUploadAsync(writer, id, args, transfers, ct).ConfigureAwait(false);
                    break;

                case "files.finish":
                    await FinishUploadAsync(writer, id, args, transfers, ct).ConfigureAwait(false);
                    break;

                case "files.abort":
                    if (transfers.TryGetValue(args.GetProperty("transferId").GetInt64(), out var aborted))
                    {
                        Interlocked.Increment(ref _aborts);
                        aborted.Cancel.Cancel();
                    }

                    await ReplyAsync(writer, id, new { }, ct).ConfigureAwait(false);
                    break;

                case "session.end":
                    await ReplyAsync(writer, id, new { }, ct).ConfigureAwait(false);
                    return true;

                default:
                    throw new PhoneError("unsupported_op", "Unknown operation");
            }
        }
        catch (PhoneError e)
        {
            await writer.WriteAsync(
                FrameType.Response,
                Wire.Encode(new { id, ok = false, error = new { code = e.Code, message = e.Message } }),
                ct).ConfigureAwait(false);
        }

        return false;
    }

    private static Task ReplyAsync(FrameWriter writer, long id, object result, CancellationToken ct) =>
        writer.WriteAsync(FrameType.Response, Wire.Encode(new { id, ok = true, result }), ct);

    private List<object> ListEntries(string directory)
    {
        var prefix = directory.Length == 0 ? "" : directory + "/";
        var entries = new List<object>();
        var seenDirectories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = key[prefix.Length..];
            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                entries.Add(new { name = rest, path = key, isDir = false, size = value.LongLength, modifiedMs = ModifiedMs, mime = "application/octet-stream" });
            }
            else if (seenDirectories.Add(rest[..slash]))
            {
                entries.Add(new { name = rest[..slash], path = prefix + rest[..slash], isDir = true, size = 0L, modifiedMs = 0L, mime = "" });
            }
        }

        foreach (var made in Directories.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!made.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = made[prefix.Length..];
            var slash = rest.IndexOf('/');
            var name = slash < 0 ? rest : rest[..slash];
            if (name.Length > 0 && seenDirectories.Add(name))
            {
                entries.Add(new { name, path = prefix + name, isDir = true, size = 0L, modifiedMs = 0L, mime = "" });
            }
        }

        // Unfinished uploads exist on the phone as "<name>.mrdexpart"; the client must hide them from the user.
        foreach (var (key, value) in Partials.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal) && key.IndexOf('/', prefix.Length) < 0)
            {
                entries.Add(new { name = key[prefix.Length..] + ".mrdexpart", path = key + ".mrdexpart", isDir = false, size = value.LongLength, modifiedMs = ModifiedMs, mime = "application/octet-stream" });
            }
        }

        return entries;
    }

    // ------------------------------------------------------------------ downloads

    private async Task StartDownloadAsync(TcpClient tcp, FrameWriter writer, long id, JsonElement args, ConcurrentDictionary<long, Transfer> transfers, CancellationToken ct)
    {
        var path = args.GetProperty("path").GetString() ?? "";
        var offset = args.TryGetProperty("offset", out var o) ? o.GetInt64() : 0;
        if (!Files.TryGetValue(path, out var content))
        {
            throw new PhoneError("not_found", "No such file");
        }

        if (offset < 0 || offset > content.Length)
        {
            throw new PhoneError("bad_request", "Offset beyond the end of the file");
        }

        ReadOffsets.Enqueue(offset);
        var transfer = new Transfer(Interlocked.Increment(ref _nextTransferId), path, content.Length);
        transfers[transfer.Id] = transfer;

        // The response first, then the data: the same order the real phone uses.
        await ReplyAsync(writer, id, new { transferId = transfer.Id, size = content.LongLength, modifiedMs = ModifiedMs }, ct).ConfigureAwait(false);
        _handlers.Add(Task.Run(() => StreamAsync(tcp, writer, transfer, content, offset)));
    }

    private async Task StreamAsync(TcpClient tcp, FrameWriter writer, Transfer transfer, byte[] content, long offset)
    {
        var dropAfter = Interlocked.Exchange(ref _dropDownloadAfterChunks, -1);
        var chunks = 0;
        try
        {
            for (var position = offset; position < content.Length; position += ChunkSize)
            {
                transfer.Cancel.Token.ThrowIfCancellationRequested();
                if (ChunkDelay > TimeSpan.Zero)
                {
                    await Task.Delay(ChunkDelay, transfer.Cancel.Token).ConfigureAwait(false);
                }

                var count = (int)Math.Min(ChunkSize, content.Length - position);
                var data = DataChunk.Encode((uint)transfer.Id, (ulong)position, content.AsSpan((int)position, count));
                await writer.WriteAsync(FrameType.Data, data, _stop.Token).ConfigureAwait(false);
                chunks++;
                if (dropAfter > 0 && chunks >= dropAfter)
                {
                    tcp.Dispose(); // simulates the network going away in the middle of a transfer
                    return;
                }
            }

            var hash = CorruptDownloadHash ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(content));
            await writer.WriteAsync(
                FrameType.Event,
                Wire.Encode(new { @event = "transfer.end", transferId = transfer.Id, sha256 = hash }),
                _stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // aborted by the computer, or the connection is gone
        }
    }

    // ------------------------------------------------------------------ uploads

    private async Task StartUploadAsync(FrameWriter writer, long id, JsonElement args, ConcurrentDictionary<long, Transfer> transfers, CancellationToken ct)
    {
        var path = args.GetProperty("path").GetString() ?? "";
        var size = args.GetProperty("size").GetInt64();
        var policy = args.TryGetProperty("policy", out var p) ? p.GetString() ?? "fail" : "fail";
        var resume = args.TryGetProperty("resume", out var r) && r.ValueKind == JsonValueKind.True;

        var target = path;
        if (Files.ContainsKey(path))
        {
            switch (policy)
            {
                case "fail":
                    throw new PhoneError("exists", "A file with this name already exists");
                case "rename":
                    target = UniqueName(path);
                    break;
            }
        }

        long offset = 0;
        if (resume && Partials.TryGetValue(target, out var partial) && partial.Length <= size)
        {
            offset = partial.Length;
        }
        else
        {
            Partials[target] = [];
        }

        UploadStartOffsets.Enqueue(offset);
        var transfer = new Transfer(Interlocked.Increment(ref _nextTransferId), target, size);
        transfers[transfer.Id] = transfer;
        await ReplyAsync(writer, id, new { transferId = transfer.Id, offset, name = Path.GetFileName(target) }, ct).ConfigureAwait(false);
    }

    private async Task FinishUploadAsync(FrameWriter writer, long id, JsonElement args, ConcurrentDictionary<long, Transfer> transfers, CancellationToken ct)
    {
        var transferId = args.GetProperty("transferId").GetInt64();
        var expected = args.GetProperty("sha256").GetString() ?? "";
        if (!transfers.TryGetValue(transferId, out var transfer))
        {
            throw new PhoneError("not_found", "Unknown transfer");
        }

        var data = Partials.TryGetValue(transfer.Key, out var partial) ? partial : [];
        if (data.Length != transfer.Size)
        {
            throw new PhoneError("bad_request", "The upload is incomplete");
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(data));
        Partials.TryRemove(transfer.Key, out _);
        transfers.TryRemove(transferId, out _);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new PhoneError("hash_mismatch", "The checksum does not match, so the file was discarded");
        }

        Files[transfer.Key] = data;
        await ReplyAsync(writer, id, new { name = Path.GetFileName(transfer.Key), size = data.LongLength, sha256 = actual }, ct).ConfigureAwait(false);
    }

    private string UniqueName(string path)
    {
        var dot = path.LastIndexOf('.');
        var hasExtension = dot > path.LastIndexOf('/');
        var stem = hasExtension ? path[..dot] : path;
        var extension = hasExtension ? path[dot..] : "";
        for (var i = 1; ; i++)
        {
            var candidate = $"{stem} ({i}){extension}";
            if (!Files.ContainsKey(candidate))
            {
                return candidate;
            }
        }
    }

    // ------------------------------------------------------------------ shutdown

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        DropAllConnections();
        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await Task.WhenAll(_handlers.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // handlers end on their own once their sockets are closed
        }

        _identity.Dispose();
        _stop.Dispose();
        try
        {
            if (Directory.Exists(_workDir))
            {
                Directory.Delete(_workDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // temp folder: best effort
        }
    }
}
