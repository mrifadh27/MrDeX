using System.Text.RegularExpressions;

namespace MrDeX.Core.Scrcpy;

public enum QualityPreset
{
    BatterySaver,
    Balanced,
    HighQuality,
    Ultra,
}

public enum VideoCodec
{
    H264,
    H265,
}

public enum CodecPreference
{
    Auto,
    H264,
    H265,
}

/// <param name="MaxSize">Longest side in pixels; 0 means the phone's native resolution.</param>
/// <param name="MaxFps">Frame-rate cap; 0 means no cap beyond the phone's display.</param>
public sealed record StreamProfile(int MaxSize, int MaxFps, int BitRateMbps, VideoCodec Codec)
{
    public string Describe()
    {
        var size = MaxSize == 0 ? "native resolution" : $"up to {MaxSize} px";
        var fps = MaxFps == 0 ? "maximum frame rate" : $"{MaxFps} fps";
        return $"{size}, {fps}, {BitRateMbps} Mbit/s, {(Codec == VideoCodec.H265 ? "H.265" : "H.264")}";
    }
}

public static class Presets
{
    public static StreamProfile For(QualityPreset preset) => preset switch
    {
        QualityPreset.BatterySaver => new StreamProfile(1280, 30, 4, VideoCodec.H264),   // 720p30
        QualityPreset.Balanced => new StreamProfile(1920, 60, 12, VideoCodec.H264),      // 1080p60
        QualityPreset.HighQuality => new StreamProfile(2560, 60, 24, VideoCodec.H265),   // up to 1440p, at most 60 fps
        QualityPreset.Ultra => new StreamProfile(0, 0, 48, VideoCodec.H265),             // as much as the phone and link allow
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    public static string Label(QualityPreset preset) => preset switch
    {
        QualityPreset.BatterySaver => "Battery Saver (720p, 30 fps)",
        QualityPreset.Balanced => "Balanced (1080p, 60 fps)",
        QualityPreset.HighQuality => "High Quality (up to 1440p, 60 fps)",
        QualityPreset.Ultra => "Ultra (native resolution)",
        _ => preset.ToString(),
    };

    public static QualityPreset? Lower(QualityPreset preset) => preset == QualityPreset.BatterySaver ? null : preset - 1;
}

public enum EncoderKind
{
    Unknown,
    Hardware,
    Software,
}

public sealed record VideoEncoder(string Codec, string Name, EncoderKind Kind);

/// <summary>Parses the output of `scrcpy --list-encoders`.</summary>
public static partial class EncoderParser
{
    [GeneratedRegex(@"--video-codec=(?<codec>[a-z0-9]+)\s+--video-encoder='(?<name>[^']+)'(?:\s+\((?<kind>[a-z]+)\))?")]
    private static partial Regex Line();

    public static IReadOnlyList<VideoEncoder> Parse(string output)
    {
        var encoders = new List<VideoEncoder>();
        foreach (Match m in Line().Matches(output))
        {
            var kind = m.Groups["kind"].Value switch
            {
                "hw" => EncoderKind.Hardware,
                "sw" => EncoderKind.Software,
                _ => EncoderKind.Unknown,
            };
            encoders.Add(new VideoEncoder(m.Groups["codec"].Value, m.Groups["name"].Value, kind));
        }

        return encoders;
    }
}

/// <summary>The settings that will actually be used, and the reasons they differ from what was asked for.</summary>
public sealed record SessionPlan(QualityPreset Preset, StreamProfile Requested, StreamProfile Effective, string? VideoEncoder, IReadOnlyList<string> Notes)
{
    public bool WasReduced => Requested != Effective;
}

public static class StreamPlanner
{
    /// <summary>
    /// Turns a preset into a plan the phone can really deliver. <paramref name="encoders"/> is null when the list could not be read;
    /// then H.264 (supported everywhere) is used, never an assumption that H.265 works.
    /// </summary>
    public static SessionPlan Plan(QualityPreset preset, CodecPreference preference, IReadOnlyList<VideoEncoder>? encoders)
    {
        var requested = Presets.For(preset);
        var notes = new List<string>();
        var wanted = preference switch
        {
            CodecPreference.H264 => VideoCodec.H264,
            CodecPreference.H265 => VideoCodec.H265,
            _ => requested.Codec,
        };

        var codec = wanted;
        if (wanted == VideoCodec.H265)
        {
            if (encoders is null)
            {
                codec = VideoCodec.H264;
                notes.Add("The phone's encoder list could not be read, so H.264 is used instead of H.265.");
            }
            else if (!encoders.Any(e => e.Codec == "h265"))
            {
                codec = VideoCodec.H264;
                notes.Add("This phone has no H.265 encoder, so H.264 is used.");
            }
        }

        var effective = requested with { Codec = codec };
        var codecName = codec == VideoCodec.H265 ? "h265" : "h264";
        var encoder = encoders?
            .Where(e => e.Codec == codecName && e.Kind == EncoderKind.Hardware)
            .Select(e => e.Name)
            .FirstOrDefault();
        return new SessionPlan(preset, requested, effective, encoder, notes);
    }

    /// <summary>
    /// The next, more conservative plan after the encoder failed to start: first give up H.265, then step down one preset
    /// (always with H.264). Returns null when nothing lower is left.
    /// </summary>
    public static SessionPlan? NextFallback(SessionPlan failed, IReadOnlyList<VideoEncoder>? encoders)
    {
        if (failed.Effective.Codec == VideoCodec.H265)
        {
            var h264 = failed.Effective with { Codec = VideoCodec.H264 };
            var encoder = encoders?.Where(e => e.Codec == "h264" && e.Kind == EncoderKind.Hardware).Select(e => e.Name).FirstOrDefault();
            return failed with
            {
                Effective = h264,
                VideoEncoder = encoder,
                Notes = [.. failed.Notes, "H.265 could not be started on this phone, so H.264 is used."],
            };
        }

        if (Presets.Lower(failed.Preset) is { } lower)
        {
            var plan = Plan(lower, CodecPreference.H264, encoders);
            return plan with
            {
                Requested = failed.Requested,
                Notes = [.. failed.Notes, $"The phone could not start {failed.Effective.Describe()}; stepped down to {Presets.Label(lower)}."],
            };
        }

        return null;
    }
}
