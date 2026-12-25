using System.Globalization;
using System.Text.RegularExpressions;
using MrDeX.Core.Adb;
using MrDeX.Core.Protocol;

namespace MrDeX.Core.Scrcpy;

public enum InputMode
{
    Sdk,
    Uhid,
    Aoa,
}

/// <summary>Everything the user can choose for one scrcpy session. The effective stream settings come from a <see cref="SessionPlan"/>.</summary>
public sealed record ScrcpyOptions
{
    public required string Serial { get; init; }

    public required StreamProfile Profile { get; init; }

    public string? VideoEncoder { get; init; }

    public bool Audio { get; init; } = true;

    public bool Control { get; init; } = true;

    public bool TurnScreenOff { get; init; }

    public bool StayAwake { get; init; }

    public bool PowerOffOnClose { get; init; }

    public InputMode Keyboard { get; init; } = InputMode.Sdk;

    public InputMode Mouse { get; init; } = InputMode.Sdk;

    /// <summary>Off by default. When on, copied text moves between the computer and the phone automatically.</summary>
    public bool ClipboardSync { get; init; }

    public bool AlwaysOnTop { get; init; }

    public bool Borderless { get; init; }

    public bool Fullscreen { get; init; }

    public string? WindowTitle { get; init; }

    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    public int? WindowWidth { get; init; }

    public int? WindowHeight { get; init; }

    public string? RecordPath { get; init; }

    /// <summary>Null: mirror the phone's own screen. "" or "1920x1080/240": mirror a new virtual display instead.</summary>
    public string? NewDisplay { get; init; }

    public string? VirtualDisplayName { get; init; }

    public string? StartApp { get; init; }

    public bool ForceStopApp { get; init; }

    public bool IsWireless { get; init; }
}

public sealed record ScrcpyCommand(IReadOnlyList<string> Arguments, IReadOnlyList<string> Notes);

public static partial class ScrcpyArgsBuilder
{
    [GeneratedRegex(@"^([0-9]{3,5}x[0-9]{3,5})?(/[0-9]{2,4})?\z")]
    private static partial Regex NewDisplayRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]{1,40}\z")]
    private static partial Regex SafeNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]+\z")]
    private static partial Regex EncoderNameRegex();

    /// <summary>
    /// Builds the argument list for scrcpy 5.x. Every value that comes from the user, a phone or a file is validated here, so a
    /// hostile app label or package name can never become an extra option.
    /// </summary>
    public static ScrcpyCommand Build(ScrcpyOptions o)
    {
        var args = new List<string>();
        var notes = new List<string>();

        if (!AdbClient.IsValidSerial(o.Serial))
        {
            throw new ArgumentException("Invalid device serial.", nameof(o));
        }

        args.Add($"--serial={o.Serial}");

        args.Add($"--video-codec={(o.Profile.Codec == VideoCodec.H265 ? "h265" : "h264")}");
        args.Add($"--video-bit-rate={o.Profile.BitRateMbps.ToString(CultureInfo.InvariantCulture)}M");
        if (o.Profile.MaxSize > 0)
        {
            args.Add($"--max-size={o.Profile.MaxSize.ToString(CultureInfo.InvariantCulture)}");
        }

        if (o.Profile.MaxFps > 0)
        {
            args.Add($"--max-fps={o.Profile.MaxFps.ToString(CultureInfo.InvariantCulture)}");
        }

        if (!string.IsNullOrEmpty(o.VideoEncoder))
        {
            if (!EncoderNameRegex().IsMatch(o.VideoEncoder))
            {
                throw new ArgumentException("Invalid encoder name.", nameof(o));
            }

            args.Add($"--video-encoder={o.VideoEncoder}");
        }

        if (!o.Audio)
        {
            args.Add("--no-audio");
        }

        if (!o.Control)
        {
            args.Add("--no-control");
        }
        else
        {
            AddInput(args, notes, "keyboard", o.Keyboard, o.IsWireless);
            AddInput(args, notes, "mouse", o.Mouse, o.IsWireless);
            if (!o.ClipboardSync)
            {
                args.Add("--no-clipboard-autosync");
            }
        }

        if (o.TurnScreenOff)
        {
            args.Add("--turn-screen-off");
        }

        if (o.StayAwake)
        {
            if (o.IsWireless)
            {
                notes.Add("Keep awake only works while the phone is connected by USB, so it was not requested.");
            }
            else
            {
                args.Add("--stay-awake");
            }
        }

        if (o.PowerOffOnClose)
        {
            args.Add("--power-off-on-close");
        }

        if (o.AlwaysOnTop)
        {
            args.Add("--always-on-top");
        }

        if (o.Borderless)
        {
            args.Add("--window-borderless");
        }

        if (o.Fullscreen)
        {
            args.Add("--fullscreen");
        }

        if (!string.IsNullOrEmpty(o.WindowTitle))
        {
            args.Add($"--window-title={CleanTitle(o.WindowTitle)}");
        }

        AddWindowGeometry(args, o);

        if (!string.IsNullOrEmpty(o.RecordPath))
        {
            if (!Path.IsPathFullyQualified(o.RecordPath) || !(o.RecordPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || o.RecordPath.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("A recording needs a full path ending in .mp4 or .mkv.", nameof(o));
            }

            args.Add($"--record={o.RecordPath}");
        }

        if (o.NewDisplay is not null)
        {
            if (!NewDisplayRegex().IsMatch(o.NewDisplay))
            {
                throw new ArgumentException("Invalid desktop display size.", nameof(o));
            }

            args.Add(o.NewDisplay.Length == 0 ? "--new-display" : $"--new-display={o.NewDisplay}");
            if (!string.IsNullOrEmpty(o.VirtualDisplayName))
            {
                if (!SafeNameRegex().IsMatch(o.VirtualDisplayName))
                {
                    throw new ArgumentException("Invalid desktop display name.", nameof(o));
                }

                args.Add($"--vd-name={o.VirtualDisplayName}");
            }
        }

        if (!string.IsNullOrEmpty(o.StartApp))
        {
            if (!PathRules.IsValidPackageName(o.StartApp))
            {
                throw new ArgumentException("Invalid package name.", nameof(o));
            }

            args.Add($"--start-app={(o.ForceStopApp ? "+" : "")}{o.StartApp}");
        }

        return new ScrcpyCommand(args, notes);
    }

    private static void AddInput(List<string> args, List<string> notes, string device, InputMode mode, bool wireless)
    {
        switch (mode)
        {
            case InputMode.Sdk:
                break; // scrcpy's default
            case InputMode.Uhid:
                args.Add($"--{device}=uhid");
                break;
            case InputMode.Aoa when wireless:
                notes.Add($"The {device} mode 'AOA' needs a USB cable, so the default mode is used over wireless.");
                break;
            case InputMode.Aoa:
                args.Add($"--{device}=aoa");
                break;
        }
    }

    private static void AddWindowGeometry(List<string> args, ScrcpyOptions o)
    {
        void Add(string name, int? value, int min, int max)
        {
            if (value is { } v)
            {
                args.Add($"--{name}={Math.Clamp(v, min, max).ToString(CultureInfo.InvariantCulture)}");
            }
        }

        Add("window-x", o.WindowX, -32768, 32767);
        Add("window-y", o.WindowY, -32768, 32767);
        Add("window-width", o.WindowWidth, 100, 16384);
        Add("window-height", o.WindowHeight, 100, 16384);
    }

    /// <summary>Window titles come from app labels on the phone: strip control characters and keep them short.</summary>
    public static string CleanTitle(string title)
    {
        var cleaned = new string([.. title.Where(c => c >= 0x20 && c != 0x7F && !(c is >= '\u202A' and <= '\u202E') && !(c is >= '\u2066' and <= '\u2069'))]).Trim();
        if (cleaned.StartsWith('-'))
        {
            cleaned = "_" + cleaned[1..]; // never look like an option, even though --window-title= is a single token
        }

        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }
}
