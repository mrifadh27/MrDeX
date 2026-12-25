using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MrDeX.Core.Security;
using Xunit;

namespace MrDeX.Core.Tests;

/// <summary>Scrambles what it protects, so tests can prove the identity file is only ever written through the protector.</summary>
internal sealed class RecordingProtector : ISecretProtector
{
    public int ProtectCalls { get; private set; }

    public int UnprotectCalls { get; private set; }

    /// <summary>Simulates a profile restored for another Windows user: unprotecting fails.</summary>
    public bool FailOnUnprotect { get; set; }

    public byte[] Protect(byte[] plain)
    {
        ProtectCalls++;
        return [.. plain.Select(b => (byte)(b ^ 0x5A))];
    }

    public byte[] Unprotect(byte[] protectedData)
    {
        UnprotectCalls++;
        if (FailOnUnprotect)
        {
            throw new CryptographicException("The data was protected for another user.");
        }

        return [.. protectedData.Select(b => (byte)(b ^ 0x5A))];
    }
}

public sealed class CertificateIdentityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-identity-" + Guid.NewGuid().ToString("N"));

    private string IdentityPath => Path.Combine(_dir, "identity.bin");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void ANewIdentityIsAnEcdsaCertificateStoredOnlyThroughTheProtector()
    {
        var protector = new RecordingProtector();
        using var identity = CertificateIdentity.LoadOrCreate(IdentityPath, protector);

        Assert.Equal(1, protector.ProtectCalls);
        Assert.True(identity.Certificate.HasPrivateKey);
        Assert.Equal("CN=MrDeX Computer", identity.Certificate.Subject);
        using var publicKey = identity.Certificate.GetECDsaPublicKey();
        Assert.NotNull(publicKey);
        Assert.Equal(256, publicKey.KeySize);

        var eku = identity.Certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single();
        Assert.Contains(eku.EnhancedKeyUsages.Cast<Oid>(), oid => oid.Value == "1.3.6.1.5.5.7.3.2"); // client authentication

        var stored = File.ReadAllBytes(IdentityPath);
        Assert.True(stored.AsSpan(0, 5).SequenceEqual("MXID1"u8));
        Assert.NotEqual((byte)0x30, stored[5]); // a PFX starts with an ASN.1 SEQUENCE; the stored bytes went through the protector
    }

    [Fact]
    public void TheFingerprintIsTheSha256OfTheCertificate()
    {
        using var identity = CertificateIdentity.LoadOrCreate(IdentityPath, new RecordingProtector());

        Assert.Equal(32, identity.Fingerprint.Length);
        Assert.Equal(SHA256.HashData(identity.Certificate.RawData), identity.Fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", identity.FingerprintHex);
    }

    [Fact]
    public void ReloadingGivesTheSameIdentity()
    {
        var protector = new RecordingProtector();
        string first;
        using (var created = CertificateIdentity.LoadOrCreate(IdentityPath, protector))
        {
            first = created.FingerprintHex;
        }

        using var reloaded = CertificateIdentity.LoadOrCreate(IdentityPath, protector);

        Assert.Equal(first, reloaded.FingerprintHex);
        Assert.True(reloaded.Certificate.HasPrivateKey);
        Assert.Equal(1, protector.ProtectCalls);
        Assert.Equal(1, protector.UnprotectCalls);
    }

    [Fact]
    public void ADamagedIdentityFileIsNeverReplacedSilently()
    {
        Directory.CreateDirectory(_dir);
        byte[] garbage = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        File.WriteAllBytes(IdentityPath, garbage);

        Assert.Throws<IdentityUnavailableException>(() => CertificateIdentity.LoadOrCreate(IdentityPath, new RecordingProtector()));

        Assert.Equal(garbage, File.ReadAllBytes(IdentityPath)); // still there: replacing it would silently unpair every phone
    }

    [Fact]
    public void AFileThatHasOnlyTheMarkerIsRefused()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(IdentityPath, "MXID1"u8.ToArray());

        Assert.Throws<IdentityUnavailableException>(() => CertificateIdentity.LoadOrCreate(IdentityPath, new RecordingProtector()));
    }

    [Fact]
    public void AnIdentityProtectedForAnotherWindowsUserIsReportedNotReplaced()
    {
        var protector = new RecordingProtector();
        using (CertificateIdentity.LoadOrCreate(IdentityPath, protector))
        {
        }

        var before = File.ReadAllBytes(IdentityPath);
        protector.FailOnUnprotect = true;

        var error = Assert.Throws<IdentityUnavailableException>(() => CertificateIdentity.LoadOrCreate(IdentityPath, protector));

        Assert.IsType<CryptographicException>(error.InnerException);
        Assert.Equal(before, File.ReadAllBytes(IdentityPath));
    }

    [Fact]
    public void ResetCreatesADifferentIdentity()
    {
        var protector = new RecordingProtector();
        string first;
        using (var created = CertificateIdentity.LoadOrCreate(IdentityPath, protector))
        {
            first = created.FingerprintHex;
        }

        using var fresh = CertificateIdentity.Reset(IdentityPath, protector);
        using var reloaded = CertificateIdentity.LoadOrCreate(IdentityPath, protector);

        Assert.NotEqual(first, fresh.FingerprintHex);
        Assert.Equal(fresh.FingerprintHex, reloaded.FingerprintHex);
    }

    [Fact]
    public void NoTemporaryFileIsLeftBehind()
    {
        using var identity = CertificateIdentity.LoadOrCreate(IdentityPath, new RecordingProtector());
        Assert.False(File.Exists(IdentityPath + ".tmp"));
    }
}

public sealed class TrustStoreTests : IDisposable
{
    private static readonly string FingerprintA = new('a', 64);
    private static readonly string FingerprintB = new('b', 64);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-trust-" + Guid.NewGuid().ToString("N"));

    private string StorePath => Path.Combine(_dir, "trusted-phones.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static TrustedPhone Phone(string fingerprint, string name = "Phone") =>
        new() { Fingerprint = fingerprint, Name = name, PairedAt = DateTimeOffset.UtcNow };

    [Fact]
    public void AddedPhonesAreFoundIgnoringCaseAndSurviveARestart()
    {
        var store = new TrustStore(StorePath);
        store.Add(Phone(FingerprintA.ToUpperInvariant(), "OnePlus 13"));

        Assert.Equal("OnePlus 13", store.Find(FingerprintA)?.Name);
        Assert.Equal("OnePlus 13", store.Find(FingerprintA.ToUpperInvariant())?.Name);
        Assert.Null(store.Find(FingerprintB));

        var reopened = new TrustStore(StorePath);
        var phone = Assert.Single(reopened.All);
        Assert.Equal(FingerprintA, phone.Fingerprint); // stored normalized
        Assert.False(reopened.LoadedFromCorruptFile);
    }

    [Fact]
    public void AddingTheSamePhoneAgainReplacesItInsteadOfDuplicatingIt()
    {
        var store = new TrustStore(StorePath);
        store.Add(Phone(FingerprintA, "Old name"));
        store.Add(Phone(FingerprintA, "New name"));

        Assert.Equal("New name", Assert.Single(store.All).Name);
    }

    [Fact]
    public void RemovingAPhoneRevokesItPermanently()
    {
        var store = new TrustStore(StorePath);
        store.Add(Phone(FingerprintA));
        store.Add(Phone(FingerprintB));

        Assert.True(store.Remove(FingerprintA.ToUpperInvariant()));
        Assert.False(store.Remove(FingerprintA));
        Assert.Null(store.Find(FingerprintA));
        Assert.Equal(FingerprintB, Assert.Single(new TrustStore(StorePath).All).Fingerprint);

        store.RemoveAll();
        Assert.Empty(new TrustStore(StorePath).All);
    }

    [Fact]
    public void TouchRecordsWhenAndWhereAPhoneWasLastSeen()
    {
        var store = new TrustStore(StorePath);
        store.Add(Phone(FingerprintA));
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

        store.Touch(FingerprintA, "usb:R5CT", now);
        store.Touch(FingerprintB, "ignored", now); // unknown phones are not added by touching them

        var phone = Assert.Single(new TrustStore(StorePath).All);
        Assert.Equal(now, phone.LastSeen);
        Assert.Equal("usb:R5CT", phone.LastAddress);

        store.Touch(FingerprintA, null, now.AddMinutes(1));
        Assert.Equal("usb:R5CT", store.Find(FingerprintA)!.LastAddress); // a missing address keeps the old one
    }

    [Fact]
    public void ADamagedFileIsKeptForInspectionAndTheStoreStartsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(StorePath, "{ definitely not json");

        var store = new TrustStore(StorePath);

        Assert.True(store.LoadedFromCorruptFile);
        Assert.Empty(store.All);
        Assert.Single(Directory.GetFiles(_dir, "trusted-phones.json.corrupt-*"));
        store.Add(Phone(FingerprintA)); // and it is usable afterwards
        Assert.Single(new TrustStore(StorePath).All);
    }

    [Fact]
    public void UnusableEntriesInAHandEditedFileAreDroppedWithoutCrashing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(
            StorePath,
            $$"""
            [
              {"Fingerprint": null, "Name": "no fingerprint"},
              {"Fingerprint": "abc", "Name": "too short"},
              {"Fingerprint": "{{new string('g', 64)}}", "Name": "not hex"},
              null,
              {"Fingerprint": "{{FingerprintB.ToUpperInvariant()}}", "Name": null}
            ]
            """);

        var store = new TrustStore(StorePath);

        var phone = Assert.Single(store.All);
        Assert.Equal(FingerprintB, phone.Fingerprint);
        Assert.Equal("Phone", phone.Name);
        Assert.False(store.LoadedFromCorruptFile);
    }

    [Fact]
    public void ParallelAddsAreAllKeptAndTheFileStaysValid()
    {
        var store = new TrustStore(StorePath);

        Parallel.For(0, 40, i => store.Add(Phone(i.ToString("x64", System.Globalization.CultureInfo.InvariantCulture))));

        Assert.Equal(40, store.All.Count);
        Assert.Equal(40, new TrustStore(StorePath).All.Count);
        Assert.False(File.Exists(StorePath + ".tmp"));
    }
}
