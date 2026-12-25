using System.Text;
using System.Text.RegularExpressions;

namespace MrDeX.Core.Protocol;

/// <summary>
/// Validation for protocol-level relative paths and Android package names, plus the Windows file-name sanitizer that
/// every name received from a phone passes through before it touches the local disk. Behavior matches the shared vectors.
/// </summary>
public static partial class PathRules
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+\z")]
    private static partial Regex PackageNameRegex();

    private static bool IsBidi(int c) => c is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069;

    private static ProtocolException Bad() => new("bad_request", "Invalid path");

    /// <summary>"" is the root and yields an empty list.</summary>
    public static IReadOnlyList<string> SplitRelative(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
        {
            return [];
        }

        if (path.StartsWith('/'))
        {
            throw Bad();
        }

        var segments = path.Split('/');
        foreach (var segment in segments)
        {
            ValidateSegment(segment);
        }

        return segments;
    }

    public static void ValidateSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or "..")
        {
            throw Bad();
        }

        if (Encoding.UTF8.GetByteCount(segment) > 255)
        {
            throw Bad();
        }

        foreach (var ch in segment)
        {
            if (ch == '\\' || ch < 0x20 || ch == 0x7F || IsBidi(ch))
            {
                throw Bad();
            }
        }
    }

    public static bool IsValidSegment(string segment)
    {
        try
        {
            ValidateSegment(segment);
            return true;
        }
        catch (ProtocolException)
        {
            return false;
        }
    }

    public static bool IsValidPackageName(string name) => name.Length <= 255 && PackageNameRegex().IsMatch(name);

    /// <summary>Joins already validated segments with '/'.</summary>
    public static string Join(params string[] segments) => string.Join('/', segments);
}

public static class WindowsFileNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private const string InvalidChars = "<>:\"/\\|?*";

    private static bool IsReplaced(char c) =>
        InvalidChars.Contains(c) || c < 32 || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';

    /// <summary>
    /// Turns any string received from a phone into a name that is safe to create on NTFS: no reserved characters, no
    /// reserved device names, no trailing dots or spaces, no bidirectional overrides, at most <paramref name="maxLength"/>
    /// UTF-16 units with a short extension preserved.
    /// </summary>
    public static string Sanitize(string name, int maxLength = 200)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(IsReplaced(c) ? '_' : c);
        }

        var result = builder.ToString().TrimEnd(' ', '.');
        if (result.Length == 0)
        {
            return "_";
        }

        var firstPart = result.Split('.')[0].ToUpperInvariant();
        if (Reserved.Contains(firstPart))
        {
            result = "_" + result;
        }

        if (result.Length > maxLength)
        {
            var dot = result.LastIndexOf('.');
            var extension = dot > 0 && result.Length - dot <= 20 ? result[dot..] : string.Empty;
            var cut = maxLength - extension.Length;
            if (cut > 0 && char.IsHighSurrogate(result[cut - 1]))
            {
                cut--; // never split a surrogate pair
            }

            var stem = result[..cut].TrimEnd(' ', '.');
            result = (stem.Length == 0 ? "_" : stem) + extension;
        }

        return result;
    }
}
