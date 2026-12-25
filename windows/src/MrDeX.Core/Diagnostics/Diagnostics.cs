using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MrDeX.Core.Diagnostics;

/// <summary>Removes what must not end up in a log or a bug report: exact addresses, long identifiers and control characters.</summary>
public static partial class LogSanitizer
{
    private const int MaxLength = 500;

    [GeneratedRegex(@"\b(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.\d{1,3}\b")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"\b[0-9a-fA-F]{16,}\b")]
    private static partial Regex LongHex();

    // Windows user names may contain spaces; they cannot contain \ / : * ? " < > |
    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\""'<>|?*:\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserProfile();

    public static string Sanitize(string line)
    {
        var s = Ipv4().Replace(line, "$1.$2.$3.x");
        s = LongHex().Replace(s, m => m.Value[..8] + "...");
        s = UserProfile().Replace(s, "%USERPROFILE%");
        var builder = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            builder.Append(c < 0x20 || c == 0x7F ? ' ' : c);
        }

        var cleaned = builder.ToString();
        return cleaned.Length > MaxLength ? cleaned[..MaxLength] + "..." : cleaned;
    }
}

/// <summary>
/// In-memory ring buffer plus an optional rotating file. Nothing is sent anywhere; the person can copy or open it to share it.
/// Keystrokes, clipboard contents, file contents and pairing codes are never passed to it.
/// </summary>
public sealed class DiagnosticsLog
{
    private const int MaxLines = 500;
    private const long MaxFileBytes = 1_000_000;
    private const int KeptFiles = 3;

    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private readonly string? _logDirectory;

    public DiagnosticsLog(string? logDirectory = null)
    {
        _logDirectory = logDirectory;
    }

    public event Action<string>? LineAdded;

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    public string AsText() => string.Join(Environment.NewLine, Lines);

    private void Write(string level, string message)
    {
        // Invariant culture: some cultures use another time separator or calendar, which would make logs inconsistent.
        var line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {level} {LogSanitizer.Sanitize(message)}";
        lock (_gate)
        {
            _lines.Enqueue(line);
            while (_lines.Count > MaxLines)
            {
                _lines.Dequeue();
            }

            AppendToFile(line);
        }

        LineAdded?.Invoke(line);
    }

    private void AppendToFile(string line)
    {
        if (_logDirectory is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_logDirectory);
            var current = Path.Combine(_logDirectory, "mrdex.log");
            if (File.Exists(current) && new FileInfo(current).Length > MaxFileBytes)
            {
                Rotate(current);
            }

            File.AppendAllText(current, line + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // logging must never break the app
        }
    }

    private static void Rotate(string current)
    {
        for (var i = KeptFiles - 1; i >= 1; i--)
        {
            var from = i == 1 ? current : $"{current}.{i - 1}";
            var to = $"{current}.{i}";
            if (File.Exists(from))
            {
                File.Move(from, to, overwrite: true);
            }
        }
    }
}

public sealed record TroubleshootingHint(string Id, string Title, string Advice);

/// <summary>Turns raw adb, scrcpy and companion messages into steps a person can follow.</summary>
public static class Troubleshooter
{
    private static readonly (string Id, string[] AnyOf, string Title, string Advice)[] Rules =
    [
        ("unauthorized", ["unauthorized"], "The phone has not approved this computer",
            "Unlock the phone and look for the 'Allow USB debugging?' prompt. Tick 'Always allow from this computer' and tap Allow. " +
            "If no prompt appears, unplug the cable, open Developer options, choose 'Revoke USB debugging authorizations', and connect again."),
        ("offline", ["device offline", "offline"], "The phone is listed as offline",
            "Unplug and reconnect the cable, switch USB debugging off and on, or use 'Restart adb' on the Connect Device page."),
        ("no-permissions", ["no permissions", "insufficient permissions"], "Windows cannot access the phone",
            "Set the phone's USB mode to File transfer, use a data cable (not a charge-only cable) and a different USB port, and install the phone maker's USB driver if Windows does not recognize it."),
        ("no-device", ["no devices/emulators found", "no devices found", "device not found"], "No phone was found",
            "Check that USB debugging is on, the cable carries data, and the phone is unlocked. For wireless, make sure both devices are on the same network."),
        ("multiple", ["more than one device", "more than one emulator"], "More than one device is connected",
            "Choose the phone you want on the Connect Device page, or disconnect the others."),
        ("adb-version", ["adb server version", "doesn't match this client"], "Another adb is running",
            "Close other tools that use adb (Android Studio, other phone managers), then use 'Restart adb'. MrDeX starts its own adb version."),
        ("adb-daemon", ["cannot connect to daemon", "daemon not running", "failed to start daemon"], "The adb server did not start",
            "Use 'Restart adb'. If it keeps failing, check that security software is not blocking adb.exe and that port 5037 is free."),
        ("wireless-refused", ["connection refused", "actively refused", "10061", "failed to connect to", "cannot connect to", "connect timed out"], "The phone did not accept the wireless connection",
            "Make sure Wireless debugging is on, the phone and computer are on the same Wi-Fi network (not a guest network that isolates devices), and the address and port match the ones shown on the phone."),
        ("pairing-failed", ["failed to authenticate", "pairing failed", "wrong password"], "Pairing did not work",
            "The pairing code and port change every time the pairing dialog opens. Open 'Pair device with pairing code' again and enter the new code and port."),
        ("encoder", ["could not open video encoder", "encoding error", "mediacodec"], "The phone could not start the video encoder",
            "MrDeX lowers the quality automatically. If it still fails, choose Battery Saver or H.264 in Screen Mirroring, and close other apps that use the camera or screen recording."),
        ("virtual-display", ["virtual display"], "The phone refused a desktop display",
            "Desktop Mode needs Android 11 or newer. Some phone makers limit which apps may open on a second display; try another app."),
        ("secure", ["secure window", "flag_secure", "protected content"], "Protected content is hidden on purpose",
            "Banking apps, video apps and lock screens block screen capture. MrDeX respects that and does not try to bypass it."),
        ("untrusted", ["untrusted", "not paired"], "This computer is not paired with the phone",
            "Open Connect Device, choose Pair, and compare the six-digit code on both screens."),
        ("permission-denied", ["permission_denied"], "The phone's owner has not allowed this",
            "Open MrDeX on the phone, Privacy and permissions, and turn on the setting you need (for example deleting files)."),
        ("rate-limited", ["rate_limited"], "Too many attempts or transfers",
            "Wait a minute and try again. The phone limits failed connections and the number of transfers at once."),
    ];

    public static IReadOnlyList<TroubleshootingHint> Diagnose(string output)
    {
        var hints = new List<TroubleshootingHint>();
        foreach (var (id, anyOf, title, advice) in Rules)
        {
            if (anyOf.Any(p => output.Contains(p, StringComparison.OrdinalIgnoreCase)))
            {
                hints.Add(new TroubleshootingHint(id, title, advice));
            }
        }

        // "offline" also appears inside "no devices"; drop the weaker hint when a more specific one matched.
        if (hints.Any(h => h.Id is "no-device" or "unauthorized"))
        {
            hints.RemoveAll(h => h.Id == "offline" && !output.Contains("device offline", StringComparison.OrdinalIgnoreCase));
        }

        // "cannot connect to daemon" is an adb server problem, not a wireless one; keep only the daemon advice unless the
        // output also reports a refused or failed wireless connection.
        if (hints.Any(h => h.Id == "adb-daemon") && !WirelessFailure(output))
        {
            hints.RemoveAll(h => h.Id == "wireless-refused");
        }

        return hints;
    }

    private static bool WirelessFailure(string output) =>
        output.Contains("connection refused", StringComparison.OrdinalIgnoreCase)
        || output.Contains("actively refused", StringComparison.OrdinalIgnoreCase)
        || output.Contains("failed to connect to", StringComparison.OrdinalIgnoreCase)
        || output.Contains("connect timed out", StringComparison.OrdinalIgnoreCase)
        || output.Contains("10061", StringComparison.Ordinal);
}
