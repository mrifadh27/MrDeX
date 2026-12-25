using System.Text.Json;

namespace MrDeX.Core.Companion;

public sealed record RootInfo(string Id, string Label, string Kind, bool Writable)
{
    public bool IsMedia => Kind == "media";

    internal static RootInfo From(JsonElement e) => new(
        e.GetProperty("id").GetString() ?? "",
        e.GetProperty("label").GetString() ?? "",
        e.GetProperty("kind").GetString() ?? "saf",
        e.TryGetProperty("writable", out var w) && w.ValueKind == JsonValueKind.True);
}

/// <param name="Path">Path relative to the root (for media roots, the MediaStore id).</param>
public sealed record FileEntry(string Name, string Path, bool IsDir, long Size, DateTimeOffset? Modified, string Mime)
{
    internal static FileEntry From(JsonElement e, string parentPath)
    {
        var name = e.GetProperty("name").GetString() ?? "";
        var path = e.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : parentPath.Length == 0 ? name : parentPath + "/" + name;
        var modifiedMs = e.TryGetProperty("modifiedMs", out var m) && m.TryGetInt64(out var ms) ? ms : 0;
        return new FileEntry(
            name,
            path,
            e.TryGetProperty("isDir", out var d) && d.ValueKind == JsonValueKind.True,
            e.TryGetProperty("size", out var s) && s.TryGetInt64(out var size) ? size : 0,
            modifiedMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(modifiedMs) : null,
            e.TryGetProperty("mime", out var mime) ? mime.GetString() ?? "" : "");
    }
}

public sealed record FileListing(IReadOnlyList<FileEntry> Entries, bool HasMore);

public sealed record AppEntry(string Package, string Label, string VersionName, long VersionCode, string Category, bool SystemApp)
{
    internal static AppEntry From(JsonElement e) => new(
        e.GetProperty("package").GetString() ?? "",
        e.GetProperty("label").GetString() ?? "",
        e.TryGetProperty("versionName", out var vn) ? vn.GetString() ?? "" : "",
        e.TryGetProperty("versionCode", out var vc) && vc.TryGetInt64(out var code) ? code : 0,
        e.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "",
        e.TryGetProperty("systemApp", out var sys) && sys.ValueKind == JsonValueKind.True);
}

public sealed record BatteryInfo(int Percent, bool Charging, string Plugged, double? TemperatureC);

public sealed record DeviceStatus(BatteryInfo Battery, string Thermal, long TotalBytes, long FreeBytes, string Transport)
{
    internal static DeviceStatus From(JsonElement e)
    {
        var b = e.GetProperty("battery");
        var storage = e.GetProperty("storage");
        return new DeviceStatus(
            new BatteryInfo(
                b.GetProperty("percent").GetInt32(),
                b.GetProperty("charging").GetBoolean(),
                b.TryGetProperty("plugged", out var plugged) ? plugged.GetString() ?? "none" : "none",
                b.TryGetProperty("temperatureC", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : null),
            e.GetProperty("thermal").GetString() ?? "unknown",
            storage.GetProperty("totalBytes").GetInt64(),
            storage.GetProperty("freeBytes").GetInt64(),
            e.GetProperty("network").GetProperty("transport").GetString() ?? "none");
    }
}

public abstract record TransferItem;

/// <summary>Bytes of a download; the data is <c>Payload[Start..]</c>.</summary>
public sealed record TransferChunk(ulong Offset, byte[] Payload, int Start) : TransferItem
{
    public int Length => Payload.Length - Start;
}

public sealed record TransferEnd(string Sha256) : TransferItem;

public sealed record TransferFailure(string Code, string Message) : TransferItem;

public enum ConflictPolicy
{
    Skip,
    Rename,
    Replace,
}

public sealed record TransferProgress(long BytesDone, long TotalBytes, string Phase);

public enum TransferOutcome
{
    Completed,
    Skipped,
}

public sealed record TransferResult(TransferOutcome Outcome, string Name, long Size);
