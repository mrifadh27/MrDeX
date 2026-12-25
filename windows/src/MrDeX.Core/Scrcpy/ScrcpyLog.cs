using System.Globalization;
using System.Text.RegularExpressions;

namespace MrDeX.Core.Scrcpy;

public enum StartFailure
{
    None,
    Encoder,
    Unauthorized,
    DeviceNotFound,
    VirtualDisplay,
    Other,
}

/// <summary>What scrcpy itself reported about the running session. Used to show the settings that are really in effect.</summary>
public sealed record ScrcpyLogInfo(string? Device, string? VideoEncoder, string? Codec, int? TextureWidth, int? TextureHeight, string? Renderer)
{
    public static ScrcpyLogInfo Empty { get; } = new(null, null, null, null, null, null);
}

public static partial class ScrcpyLogParser
{
    [GeneratedRegex(@"INFO: Device: (?<d>.+)$", RegexOptions.Multiline)]
    private static partial Regex DeviceRegex();

    [GeneratedRegex(@"INFO: Using video encoder: '(?<e>[^']+)'")]
    private static partial Regex EncoderRegex();

    [GeneratedRegex(@"INFO: Texture: (?<w>\d+)x(?<h>\d+)")]
    private static partial Regex TextureRegex();

    [GeneratedRegex(@"INFO: Renderer: (?<r>\S+)")]
    private static partial Regex RendererRegex();

    [GeneratedRegex(@"video codec: (?<c>\S+)|INFO: Video codec: (?<c2>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex CodecRegex();

    public static ScrcpyLogInfo Parse(string output)
    {
        string? Group(Regex r, string name) => r.Match(output) is { Success: true } m ? m.Groups[name].Value.Trim() : null;
        var texture = TextureRegex().Match(output);
        var codecMatch = CodecRegex().Match(output);
        return new ScrcpyLogInfo(
            Group(DeviceRegex(), "d"),
            Group(EncoderRegex(), "e"),
            codecMatch.Success ? (codecMatch.Groups["c"].Success ? codecMatch.Groups["c"].Value : codecMatch.Groups["c2"].Value) : null,
            texture.Success ? int.Parse(texture.Groups["w"].Value, CultureInfo.InvariantCulture) : null,
            texture.Success ? int.Parse(texture.Groups["h"].Value, CultureInfo.InvariantCulture) : null,
            Group(RendererRegex(), "r"));
    }

    /// <summary>
    /// Decides why a session ended early. Only <see cref="StartFailure.Encoder"/> justifies lowering the quality; the others
    /// need the user to do something, and lowering the quality would hide the real problem.
    /// </summary>
    public static StartFailure Classify(string output)
    {
        if (output.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            return StartFailure.Unauthorized;
        }

        if (output.Contains("no devices/emulators found", StringComparison.OrdinalIgnoreCase)
            || output.Contains("device offline", StringComparison.OrdinalIgnoreCase)
            || output.Contains("not found", StringComparison.OrdinalIgnoreCase) && output.Contains("device", StringComparison.OrdinalIgnoreCase))
        {
            return StartFailure.DeviceNotFound;
        }

        if (output.Contains("virtual display", StringComparison.OrdinalIgnoreCase) && output.Contains("ERROR", StringComparison.Ordinal))
        {
            return StartFailure.VirtualDisplay;
        }

        if (output.Contains("Could not open video encoder", StringComparison.OrdinalIgnoreCase)
            || output.Contains("MediaCodec", StringComparison.Ordinal) && output.Contains("ERROR", StringComparison.Ordinal)
            || output.Contains("Encoding error", StringComparison.OrdinalIgnoreCase)
            || output.Contains("encoder", StringComparison.OrdinalIgnoreCase) && output.Contains("ERROR", StringComparison.Ordinal))
        {
            return StartFailure.Encoder;
        }

        return output.Contains("ERROR", StringComparison.Ordinal) ? StartFailure.Other : StartFailure.None;
    }
}
