using System.Globalization;
using System.Text.RegularExpressions;

namespace MrDeX.Core.Adb;

public enum AdbDeviceState
{
    Ready,
    Unauthorized,
    Offline,
    NoPermissions,
    Other,
}

public sealed record AdbDevice(string Serial, AdbDeviceState State, string? Model, string? Product, string? TransportId, bool IsWireless)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Model) ? Serial : Model!.Replace('_', ' ');
}

public sealed record MdnsService(string Name, string Type, string Host, int Port)
{
    public bool IsPairing => Type.StartsWith("_adb-tls-pairing", StringComparison.Ordinal);

    public bool IsConnect => Type.StartsWith("_adb-tls-connect", StringComparison.Ordinal);

    public string HostPort => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";
}

public sealed record BatterySnapshot(int? Percent, bool? Charging, double? TemperatureC, string? PoweredBy);

public enum Wakefulness
{
    Unknown,
    Awake,
    Asleep,
    Dozing,
    Dreaming,
}

/// <summary>
/// What could be read about the phone's screen. Every field may be unknown: the output of dumpsys differs between Android
/// versions and vendors, so a missing value is reported as such and never guessed.
/// </summary>
public sealed record ScreenState(Wakefulness Wakefulness, bool? DisplayOn, bool? KeyguardShowing);

/// <summary>Parsers for adb and dumpsys output. Pure functions, covered by unit tests with sample output.</summary>
public static partial class AdbParsers
{
    public static IReadOnlyList<AdbDevice> ParseDevices(string output)
    {
        var devices = new List<AdbDevice>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\t');
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
            {
                continue;
            }

            var tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                continue;
            }

            var serial = tokens[0];
            var noPermissions = line.Contains("no permissions", StringComparison.Ordinal);
            var state = noPermissions ? AdbDeviceState.NoPermissions : tokens[1] switch
            {
                "device" => AdbDeviceState.Ready,
                "unauthorized" => AdbDeviceState.Unauthorized,
                "offline" => AdbDeviceState.Offline,
                _ => AdbDeviceState.Other,
            };

            string? Value(string key) => tokens.Skip(2).Select(t => t.Split(':', 2)).Where(p => p.Length == 2 && p[0] == key).Select(p => p[1]).FirstOrDefault();
            var wireless = serial.Contains("_adb-tls-connect", StringComparison.Ordinal) || serial.StartsWith("adb-", StringComparison.Ordinal) || IpPortRegex().IsMatch(serial);
            devices.Add(new AdbDevice(serial, state, Value("model"), Value("product"), Value("transport_id"), wireless));
        }

        return devices;
    }

    [GeneratedRegex(@"^(\d{1,3}\.){3}\d{1,3}:\d+\z|^\[[0-9a-fA-F:]+\]:\d+\z")]
    private static partial Regex IpPortRegex();

    public static IReadOnlyList<MdnsService> ParseMdns(string output)
    {
        var services = new List<MdnsService>();
        foreach (var raw in output.Split('\n'))
        {
            var tokens = raw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3 || !tokens[1].StartsWith("_adb", StringComparison.Ordinal))
            {
                continue;
            }

            var endpoint = tokens[2];
            var colon = endpoint.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(endpoint[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                continue;
            }

            services.Add(new MdnsService(tokens[0], tokens[1].TrimEnd('.'), endpoint[..colon].Trim('[', ']'), port));
        }

        return services;
    }

    /// <summary>`adb forward tcp:0 tcp:N` prints the local port it chose.</summary>
    public static int? ParseForwardPort(string output)
    {
        var first = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return first is not null && int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;
    }

    public static bool PairSucceeded(string output) => output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);

    public static bool ConnectSucceeded(string output) =>
        output.Contains("connected to", StringComparison.OrdinalIgnoreCase) && !output.Contains("failed", StringComparison.OrdinalIgnoreCase)
        || output.Contains("already connected", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses `adb shell getprop` (lines like "[ro.product.model]: [CPH2653]").</summary>
    public static IReadOnlyDictionary<string, string> ParseGetProp(string output)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in GetPropRegex().Matches(output))
        {
            props[m.Groups[1].Value] = m.Groups[2].Value;
        }

        return props;
    }

    [GeneratedRegex(@"^\[([^\]]+)\]: \[(.*)\]\s*$", RegexOptions.Multiline)]
    private static partial Regex GetPropRegex();

    public static BatterySnapshot ParseBattery(string dumpsysBattery)
    {
        int? Int(string key) => Regex.Match(dumpsysBattery, $@"^\s*{key}:\s*(-?\d+)\s*$", RegexOptions.Multiline) is { Success: true } m
            ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;
        bool? Bool(string key) => Regex.Match(dumpsysBattery, $@"^\s*{key}:\s*(true|false)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } m
            ? m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase)
            : null;

        var level = Int("level");
        var scale = Int("scale") ?? 100;
        int? percent = level is >= 0 && scale > 0 ? level * 100 / scale : null;
        var status = Int("status"); // 2 = charging, 5 = full
        var temperature = Int("temperature");
        var poweredBy = Bool("AC powered") == true ? "ac" : Bool("USB powered") == true ? "usb" : Bool("Wireless powered") == true ? "wireless" : Bool("AC powered") is null ? null : "none";
        return new BatterySnapshot(percent, status is null ? null : status is 2 or 5, temperature is null ? null : temperature / 10.0, poweredBy);
    }

    public static ScreenState ParseScreenState(string dumpsysPower, string dumpsysWindow)
    {
        var wake = Regex.Match(dumpsysPower, @"mWakefulness=(\w+)");
        var wakefulness = wake.Success
            ? wake.Groups[1].Value switch
            {
                "Awake" => Wakefulness.Awake,
                "Asleep" => Wakefulness.Asleep,
                "Dozing" => Wakefulness.Dozing,
                "Dreaming" => Wakefulness.Dreaming,
                _ => Wakefulness.Unknown,
            }
            : Wakefulness.Unknown;

        var display = Regex.Match(dumpsysPower, @"Display Power: state=(\w+)");
        bool? displayOn = display.Success ? display.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase) : null;

        var keyguard = Regex.Match(dumpsysWindow, @"(?:mKeyguardShowing|isKeyguardShowing|mIsShowing)[=:]\s*(true|false)", RegexOptions.IgnoreCase);
        bool? keyguardShowing = keyguard.Success ? keyguard.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase) : null;
        return new ScreenState(wakefulness, displayOn, keyguardShowing);
    }

    /// <summary>
    /// Finds the id of the display with the given name in `dumpsys display`. Android prints either
    /// <c>DisplayInfo{"Name", displayId 5, ...}</c> or <c>DisplayInfo{"Name, displayId 5", ...}</c> depending on the version.
    /// </summary>
    public static int? ParseDisplayId(string dumpsysDisplay, string displayName)
    {
        foreach (Match m in DisplayInfoRegex().Matches(dumpsysDisplay))
        {
            if (m.Groups["name"].Value == displayName && int.TryParse(m.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                return id;
            }
        }

        return null;
    }

    [GeneratedRegex("DisplayInfo\\{\"(?<name>[^\"]*?)(?:\"\\s*,\\s*|,\\s*)displayId\\s+(?<id>\\d+)")]
    private static partial Regex DisplayInfoRegex();

    /// <summary>Extracts "package/Activity" from `cmd package resolve-activity --brief` output.</summary>
    public static string? ParseResolvedComponent(string output)
    {
        var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains('/') && !l.Contains(' '));
        return line is not null && ComponentRegex().IsMatch(line) ? line : null;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+/[A-Za-z0-9_.$]+\z")]
    public static partial Regex ComponentRegex();

    /// <summary>Parses `pm list packages` lines ("package:com.example.app").</summary>
    public static IReadOnlyList<string> ParsePackageList(string output) =>
        [.. output.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("package:", StringComparison.Ordinal))
            .Select(l => l["package:".Length..])
            .Where(Protocol.PathRules.IsValidPackageName)
            .Order(StringComparer.Ordinal)];
}
