using System.Globalization;
using System.Security.Cryptography;

namespace MrDeX.Core.Adb;

/// <summary>
/// Pairing with Wireless debugging through a QR code: the computer shows <see cref="QrPayload"/>; on the phone, Developer options →
/// Wireless debugging → "Pair device with QR code" scans it, and the phone then advertises an <c>_adb-tls-pairing._tcp</c> service whose name
/// is <see cref="Name"/>. The computer finds that service and runs <c>adb pair host:port password</c>.
/// </summary>
public sealed record WirelessPairingToken(string Name, string Password)
{
    public const string NamePrefix = "mrdex-";

    /// <summary>The text encoded in the QR code. Letters and digits only, so nothing needs escaping.</summary>
    public string QrPayload => $"WIFI:T:ADB;S:{Name};P:{Password};;";

    public static WirelessPairingToken New()
    {
        var name = NamePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        // adb pair only accepts six digits; one token is valid for one pairing attempt and is never reused.
        var password = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        return new WirelessPairingToken(name, password);
    }

    /// <summary>The pairing service the phone advertised for this token, or null while it has not appeared yet.</summary>
    public MdnsService? FindPairingService(IEnumerable<MdnsService> services) =>
        services.FirstOrDefault(s => s.IsPairing && string.Equals(s.Name, Name, StringComparison.Ordinal));
}
