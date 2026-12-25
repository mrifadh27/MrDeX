using System.Text.Json;

namespace MrDeX.Core.Security;

public sealed record TrustedPhone
{
    /// <summary>SHA-256 of the phone's certificate, 64 lowercase hex characters.</summary>
    public required string Fingerprint { get; init; }

    public required string Name { get; init; }

    public DateTimeOffset PairedAt { get; init; }

    public DateTimeOffset? LastSeen { get; init; }

    /// <summary>The last address or adb serial this phone was reached at; informational only.</summary>
    public string? LastAddress { get; init; }
}

/// <summary>
/// Phones this computer has paired with. A phone is only ever contacted for a session with a certificate whose fingerprint
/// is listed here. The file holds public fingerprints only.
/// </summary>
public sealed class TrustStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private List<TrustedPhone> _phones;

    public TrustStore(string path)
    {
        _path = path;
        _phones = Load(path);
    }

    public bool LoadedFromCorruptFile { get; private set; }

    public IReadOnlyList<TrustedPhone> All
    {
        get
        {
            lock (_gate)
            {
                return [.. _phones];
            }
        }
    }

    public TrustedPhone? Find(string fingerprintHex)
    {
        lock (_gate)
        {
            return _phones.FirstOrDefault(p => string.Equals(p.Fingerprint, fingerprintHex, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void Add(TrustedPhone phone)
    {
        lock (_gate)
        {
            var normalized = phone with { Fingerprint = phone.Fingerprint.ToLowerInvariant() };
            _phones.RemoveAll(p => p.Fingerprint == normalized.Fingerprint);
            _phones.Add(normalized);
            Save();
        }
    }

    public bool Remove(string fingerprintHex)
    {
        lock (_gate)
        {
            var removed = _phones.RemoveAll(p => string.Equals(p.Fingerprint, fingerprintHex, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                Save();
            }

            return removed;
        }
    }

    public void RemoveAll()
    {
        lock (_gate)
        {
            _phones.Clear();
            Save();
        }
    }

    public void Touch(string fingerprintHex, string? address, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var index = _phones.FindIndex(p => string.Equals(p.Fingerprint, fingerprintHex, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return;
            }

            _phones[index] = _phones[index] with { LastSeen = now ?? DateTimeOffset.UtcNow, LastAddress = address ?? _phones[index].LastAddress };
            Save();
        }
    }

    private List<TrustedPhone> Load(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var phones = JsonSerializer.Deserialize<List<TrustedPhone>>(File.ReadAllText(path), Json) ?? [];
            // Entries from a hand-edited or damaged file may be null or have null members; drop what is unusable.
            return [.. phones.Where(p => p is { Fingerprint: { Length: 64 } fingerprint } && fingerprint.All(Uri.IsHexDigit))
                .Select(p => p with { Fingerprint = p.Fingerprint.ToLowerInvariant(), Name = p.Name ?? "Phone" })];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // Keep the damaged file for inspection and start empty; phones simply need to be paired again.
            LoadedFromCorruptFile = true;
            try
            {
                File.Move(path, path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true);
            }
            catch (IOException)
            {
                // best effort
            }

            return [];
        }
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_phones, Json));
        File.Move(temp, _path, overwrite: true);
    }
}
