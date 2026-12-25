using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MrDeX.Core.Protocol;

/// <summary>
/// Numeric-comparison pairing primitives, see PROTOCOL.md section 5. This side (the computer, "Pc") commits to its
/// nonce before it sees the phone's ("Ph"), so a man in the middle cannot search for certificates whose codes agree.
/// </summary>
public static class PairingCrypto
{
    private static readonly byte[] CommitDomain = "MrDeX-commit-v1"u8.ToArray();
    private static readonly byte[] SasDomain = "MrDeX-sas-v1"u8.ToArray();

    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(32);

    public static byte[] Sha256(ReadOnlySpan<byte> data) => SHA256.HashData(data);

    public static string ToHex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(data);

    public static byte[] Commit(byte[] nonce)
    {
        byte[] input = [.. CommitDomain, .. nonce];
        return SHA256.HashData(input);
    }

    public static string Sas(byte[] fpPc, byte[] fpPh, byte[] noncePc, byte[] noncePh)
    {
        byte[] input = [.. SasDomain, .. fpPc, .. fpPh, .. noncePc, .. noncePh];
        var digest = SHA256.HashData(input);
        var n = BinaryPrimitives.ReadUInt32BigEndian(digest);
        return (n % 1_000_000u).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static bool ConstantTimeEquals(byte[] a, byte[] b) => CryptographicOperations.FixedTimeEquals(a, b);

    /// <summary>Strict 64-character lowercase-or-uppercase hex to 32 bytes; throws <see cref="ProtocolException"/> otherwise.</summary>
    public static byte[] ParseHex32(string? value)
    {
        if (value is null || value.Length != 64)
        {
            throw new ProtocolException("bad_request", "Invalid pairing value");
        }

        try
        {
            return Convert.FromHexString(value);
        }
        catch (FormatException)
        {
            throw new ProtocolException("bad_request", "Invalid pairing value");
        }
    }
}
