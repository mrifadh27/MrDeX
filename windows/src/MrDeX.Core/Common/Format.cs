using System.Globalization;

namespace MrDeX.Core.Common;

/// <summary>Human-readable sizes, speeds and durations for the UI. Pass <see cref="CultureInfo.InvariantCulture"/> for stable text.</summary>
public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Size(long bytes, IFormatProvider? provider = null)
    {
        provider ??= CultureInfo.CurrentCulture;
        if (bytes < 0)
        {
            bytes = 0;
        }

        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        if (unit == 0)
        {
            return string.Create(provider, $"{bytes} B");
        }

        var text = value >= 100 ? value.ToString("0", provider) : value >= 10 ? value.ToString("0.#", provider) : value.ToString("0.##", provider);
        return $"{text} {Units[unit]}";
    }

    public static string Rate(double bytesPerSecond, IFormatProvider? provider = null) =>
        Size((long)Math.Max(0, bytesPerSecond), provider) + "/s";

    public static string Duration(TimeSpan time)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, time.TotalSeconds));
        if (seconds < 60)
        {
            return $"{seconds} s";
        }

        if (seconds < 3600)
        {
            return $"{seconds / 60} min {seconds % 60} s";
        }

        return $"{seconds / 3600} h {seconds % 3600 / 60} min";
    }
}
