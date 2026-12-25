using System.Net.Sockets;
using System.Security.Authentication;
using MrDeX.Core.Adb;
using MrDeX.Core.Companion;
using MrDeX.Core.Protocol;
using MrDeX.Core.Security;

namespace MrDeX.Core.Session;

/// <summary>The phone that is connected is not one of the phones paired with this computer.</summary>
public sealed class NotPairedException(string? message = null)
    : Exception(message ?? "This phone is not paired with this computer yet. Open Connect and pair it first.");

/// <summary>The MrDeX app on the phone is not answering (not running, service stopped, or the phone is locked down by battery rules).</summary>
public sealed class CompanionUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The phone knows this computer but no longer trusts it, for example after the phone's pairings were reset.</summary>
public sealed class PairingRevokedException(string phoneName)
    : Exception($"{phoneName} no longer trusts this computer. Pair it again from the Connect page.")
{
    public string PhoneName { get; } = phoneName;
}

/// <summary>An open session with a paired phone. Disposing it ends the session and closes the adb port forward.</summary>
public sealed class ConnectedPhone : IAsyncDisposable
{
    private readonly AdbClient _adb;
    private int _disposed;

    internal ConnectedPhone(AdbClient adb, string serial, int localPort, TrustedPhone phone, CompanionClient client)
    {
        _adb = adb;
        Serial = serial;
        LocalPort = localPort;
        Phone = phone;
        Client = client;
    }

    public string Serial { get; }

    public int LocalPort { get; }

    public TrustedPhone Phone { get; }

    public CompanionClient Client { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await Client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await PhoneConnector.RemoveForwardQuietlyAsync(_adb, Serial, LocalPort).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Opens the authenticated companion channel to a phone that adb can see (USB or wireless debugging). The channel is reached through an
/// <c>adb forward</c> to the phone's loopback-only port, so nothing is exposed on the network and no extra firewall rule is needed.
/// </summary>
public sealed class PhoneConnector(AdbClient adb, CertificateIdentity identity, TrustStore trust, string computerName, string appVersion)
{
    public int PhonePort { get; init; } = ProtocolConstants.DefaultPort;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Opens a session with whichever paired phone answers on <paramref name="serial"/>.</summary>
    public async Task<ConnectedPhone> ConnectAsync(string serial, CancellationToken ct = default)
    {
        var candidates = trust.All
            .OrderByDescending(p => string.Equals(p.LastAddress, serial, StringComparison.Ordinal))
            .ThenByDescending(p => p.LastSeen ?? DateTimeOffset.MinValue)
            .ToList();
        if (candidates.Count == 0)
        {
            throw new NotPairedException();
        }

        var port = await adb.ForwardAsync(serial, PhonePort, ct).ConfigureAwait(false);
        var keepForward = false;
        try
        {
            foreach (var phone in candidates)
            {
                CompanionClient client;
                try
                {
                    client = await OpenAsync(port, ConnectionMode.Session, phone.Fingerprint, ct).ConfigureAwait(false);
                }
                catch (CertificateMismatchException)
                {
                    continue; // another paired phone may be the one that is plugged in
                }
                catch (RpcException e) when (e.Code == "untrusted")
                {
                    throw new PairingRevokedException(phone.Name);
                }

                trust.Touch(phone.Fingerprint, serial);
                keepForward = true;
                return new ConnectedPhone(adb, serial, port, phone, client);
            }

            throw new NotPairedException("The connected phone is not one of the phones paired with this computer. Open Connect and pair it first.");
        }
        finally
        {
            if (!keepForward)
            {
                await RemoveForwardQuietlyAsync(adb, serial, port).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Pairs this computer with the phone. <paramref name="confirmCode"/> receives the six-digit code that both screens show and returns
    /// whether the person saw the same code on the phone. A new trusted-phone entry is saved only when both sides accepted.
    /// </summary>
    public async Task<PairResult> PairAsync(string serial, Func<string, CancellationToken, Task<bool>> confirmCode, CancellationToken ct = default)
    {
        var port = await adb.ForwardAsync(serial, PhonePort, ct).ConfigureAwait(false);
        try
        {
            await using var client = await OpenAsync(port, ConnectionMode.Pair, null, ct).ConfigureAwait(false);
            var result = await client.PairAsync(confirmCode, ct).ConfigureAwait(false);
            if (result.Outcome == PairOutcome.Paired)
            {
                var now = DateTimeOffset.UtcNow;
                trust.Add(new TrustedPhone
                {
                    Fingerprint = result.PhoneFingerprintHex,
                    Name = string.IsNullOrWhiteSpace(result.PhoneName) ? "Phone" : result.PhoneName,
                    PairedAt = now,
                    LastSeen = now,
                    LastAddress = serial,
                });
            }

            return result;
        }
        finally
        {
            await RemoveForwardQuietlyAsync(adb, serial, port).ConfigureAwait(false);
        }
    }

    private async Task<CompanionClient> OpenAsync(int port, ConnectionMode mode, string? expectedFingerprint, CancellationToken ct)
    {
        try
        {
            return await CompanionClient.ConnectAsync(
                new CompanionConnectOptions
                {
                    Host = "127.0.0.1",
                    Port = port,
                    Identity = identity,
                    ComputerName = computerName,
                    AppVersion = appVersion,
                    Mode = mode,
                    ExpectedFingerprintHex = expectedFingerprint,
                    ConnectTimeout = ConnectTimeout,
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested
            && e is not CertificateMismatchException
            && e is IOException or SocketException or TimeoutException or AuthenticationException or OperationCanceledException)
        {
            throw new CompanionUnavailableException(
                "The MrDeX app on the phone is not answering. Open MrDeX on the phone and tap Start, then try again.", e);
        }
    }

    internal static async Task RemoveForwardQuietlyAsync(AdbClient adb, string serial, int port)
    {
        try
        {
            await adb.RemoveForwardAsync(serial, port, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is AdbException or IOException or InvalidOperationException)
        {
            // The forward disappears when adb restarts or the phone is unplugged; there is nothing else to clean up.
        }
    }
}
