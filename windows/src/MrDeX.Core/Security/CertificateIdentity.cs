using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MrDeX.Core.Protocol;

namespace MrDeX.Core.Security;

public sealed class IdentityUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// This computer's identity for the companion channel: a self-signed ECDSA P-256 certificate. The private key is stored
/// only as a Windows-protected (DPAPI, current user) blob, never as plain text. Its SHA-256 fingerprint is what a phone pins.
/// </summary>
public sealed class CertificateIdentity : IDisposable
{
    private static readonly byte[] FileMagic = "MXID1"u8.ToArray();

    public X509Certificate2 Certificate { get; }

    public byte[] Fingerprint { get; }

    public string FingerprintHex => Convert.ToHexStringLower(Fingerprint);

    private CertificateIdentity(X509Certificate2 certificate)
    {
        Certificate = certificate;
        Fingerprint = SHA256.HashData(certificate.RawData);
    }

    public void Dispose() => Certificate.Dispose();

    /// <summary>Loads the stored identity or creates and stores a new one when none exists.</summary>
    public static CertificateIdentity LoadOrCreate(string path, ISecretProtector protector)
    {
        if (!File.Exists(path))
        {
            return CreateAndStore(path, protector);
        }

        try
        {
            var stored = File.ReadAllBytes(path);
            if (stored.Length <= FileMagic.Length || !stored.AsSpan(0, FileMagic.Length).SequenceEqual(FileMagic))
            {
                throw new InvalidDataException("Unrecognized identity file");
            }

            var pfx = protector.Unprotect(stored[FileMagic.Length..]);
            try
            {
                return new CertificateIdentity(LoadPfx(pfx));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }
        catch (Exception e) when (e is CryptographicException or InvalidDataException or IOException)
        {
            // Typically a profile restored on another machine/user, or a damaged file. Never silently replace it:
            // a replaced identity invalidates every pairing, so the user must choose.
            throw new IdentityUnavailableException(
                "This computer's MrDeX identity could not be read. Reset it in Security and Privacy; your phones will need to be paired again.", e);
        }
    }

    /// <summary>Deletes the stored identity and creates a fresh one. Every phone must pair again.</summary>
    public static CertificateIdentity Reset(string path, ISecretProtector protector)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return CreateAndStore(path, protector);
    }

    private static CertificateIdentity CreateAndStore(string path, ISecretProtector protector)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=MrDeX Computer", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var usages = new OidCollection
        {
            new Oid("1.3.6.1.5.5.7.3.2"), // client authentication
            new Oid("1.3.6.1.5.5.7.3.1"), // server authentication (used by tests and loopback checks)
        };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, false));

        var now = DateTimeOffset.UtcNow;
        using var created = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        var pfx = created.Export(X509ContentType.Pfx, (string?)null);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            byte[] file = [.. FileMagic, .. protector.Protect(pfx)];
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, file);
            File.Move(temp, path, overwrite: true);
            return new CertificateIdentity(LoadPfx(pfx));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    /// <summary>
    /// UserKeySet (not Ephemeral): Windows SChannel cannot use an ephemeral key as a TLS client-authentication key. The key is
    /// not marked persistent, so Windows removes its temporary container when the certificate object is disposed.
    /// </summary>
    private static X509Certificate2 LoadPfx(byte[] pfx) =>
        X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet, Pkcs12LoaderLimits.Defaults);
}
