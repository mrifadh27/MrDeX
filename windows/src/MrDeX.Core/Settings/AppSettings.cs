using System.Text.Json;
using System.Text.Json.Serialization;
using MrDeX.Core.Companion;
using MrDeX.Core.Scrcpy;

namespace MrDeX.Core.Settings;

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public enum DesktopSize
{
    Hd,
    FullHd,
    Qhd,
}

/// <summary>
/// Where MrDeX keeps its data. A file named <c>portable.flag</c> next to the program selects portable mode: everything is kept in
/// a <c>data</c> folder beside it and nothing is written to the user profile.
/// </summary>
public sealed record AppPaths(string DataDirectory, bool IsPortable)
{
    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public string TrustFile => Path.Combine(DataDirectory, "trusted-phones.json");

    public string IdentityFile => Path.Combine(DataDirectory, "identity.bin");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public string ScreenOffStateFile => Path.Combine(DataDirectory, "screen-off-pending.json");

    public static AppPaths Resolve(string appBaseDirectory, string? localAppData = null)
    {
        if (File.Exists(Path.Combine(appBaseDirectory, "portable.flag")))
        {
            return new AppPaths(Path.Combine(appBaseDirectory, "data"), true);
        }

        var root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new AppPaths(Path.Combine(root, "MrDeX"), false);
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}

/// <summary>User preferences. Defaults favor privacy and safety: clipboard sync is off and deletions always ask.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    public QualityPreset Preset { get; init; } = QualityPreset.Balanced;

    public CodecPreference Codec { get; init; } = CodecPreference.Auto;

    public bool Audio { get; init; } = true;

    public bool ClipboardSync { get; init; }

    public InputMode Keyboard { get; init; } = InputMode.Sdk;

    public InputMode Mouse { get; init; } = InputMode.Sdk;

    public bool StayAwakeWhileMirroring { get; init; } = true;

    public bool AlwaysOnTop { get; init; }

    public DesktopSize DesktopSize { get; init; } = DesktopSize.FullHd;

    public DesktopLayout DesktopLayout { get; init; } = DesktopLayout.AppWindows;

    public string? DownloadFolder { get; init; }

    public ConflictPolicy ConflictPolicy { get; init; } = ConflictPolicy.Rename;

    public string? CustomScrcpyFolder { get; init; }

    public bool MinimizeToTray { get; init; } = true;

    public string? LastPhoneFingerprint { get; init; }

    public int LowBatteryRestorePercent { get; init; } = 8;

    public double TemperatureRestoreC { get; init; } = 46.0;

    [JsonIgnore]
    public DesktopDisplayMode DesktopMode => DesktopSize switch
    {
        DesktopSize.Hd => DesktopDisplayMode.Hd,
        DesktopSize.Qhd => DesktopDisplayMode.Qhd,
        _ => DesktopDisplayMode.FullHd,
    };

    /// <summary>Clamps values that a hand-edited file could set out of range.</summary>
    public AppSettings Validated() => this with
    {
        Theme = Enum.IsDefined(Theme) ? Theme : ThemeChoice.System,
        Preset = Enum.IsDefined(Preset) ? Preset : QualityPreset.Balanced,
        Codec = Enum.IsDefined(Codec) ? Codec : CodecPreference.Auto,
        Keyboard = Enum.IsDefined(Keyboard) ? Keyboard : InputMode.Sdk,
        Mouse = Enum.IsDefined(Mouse) ? Mouse : InputMode.Sdk,
        DesktopSize = Enum.IsDefined(DesktopSize) ? DesktopSize : DesktopSize.FullHd,
        DesktopLayout = Enum.IsDefined(DesktopLayout) ? DesktopLayout : DesktopLayout.AppWindows,
        ConflictPolicy = Enum.IsDefined(ConflictPolicy) ? ConflictPolicy : ConflictPolicy.Rename,
        LowBatteryRestorePercent = Math.Clamp(LowBatteryRestorePercent, 3, 30),
        TemperatureRestoreC = Math.Clamp(TemperatureRestoreC, 40.0, 55.0),
        DownloadFolder = string.IsNullOrWhiteSpace(DownloadFolder) ? null : DownloadFolder,
        CustomScrcpyFolder = string.IsNullOrWhiteSpace(CustomScrcpyFolder) ? null : CustomScrcpyFolder,
        LastPhoneFingerprint = LastPhoneFingerprint is { Length: 64 } f && f.All(Uri.IsHexDigit) ? f.ToLowerInvariant() : null,
    };

    [JsonIgnore]
    public string EffectiveDownloadFolder =>
        DownloadFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MrDeX");
}

public sealed record SettingsLoadResult(AppSettings Settings, bool RecoveredFromCorruptFile, string? CorruptBackupPath);

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }, // a number must not smuggle in an undefined value
    };

    /// <summary>A missing file yields defaults. A damaged file is kept as <c>settings.json.corrupt-...</c> and defaults are used.</summary>
    public static SettingsLoadResult Load(string path)
    {
        if (!File.Exists(path))
        {
            return new SettingsLoadResult(new AppSettings(), false, null);
        }

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? throw new JsonException("empty");
            return new SettingsLoadResult(settings.Validated(), false, null);
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
        {
            string? backup = null;
            try
            {
                backup = $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(path, backup, overwrite: true);
            }
            catch (IOException)
            {
                backup = null;
            }

            return new SettingsLoadResult(new AppSettings(), true, backup);
        }
    }

    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings.Validated(), Json));
        File.Move(temp, path, overwrite: true);
    }
}
