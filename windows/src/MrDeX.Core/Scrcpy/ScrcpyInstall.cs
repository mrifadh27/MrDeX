using System.Security.Cryptography;

namespace MrDeX.Core.Scrcpy;

/// <param name="Version">From the VERSION file written by scripts/fetch-scrcpy.ps1; null for a custom path.</param>
/// <param name="IntegrityVerified">True only when every file in MANIFEST.sha256 was found and matched.</param>
/// <param name="Problem">Human-readable reason this install cannot be used, or null.</param>
public sealed record ScrcpyInstall(string Directory, string ScrcpyExe, string AdbExe, string? Version, bool IsCustom, bool IntegrityVerified, string? Problem)
{
    public bool IsUsable => Problem is null;
}

/// <summary>
/// Finds the scrcpy that ships with MrDeX (pinned in streaming/scrcpy.lock.json, hash-checked when the files are downloaded) and
/// re-verifies it against MANIFEST.sha256 on every start, so a swapped or damaged component is noticed before it is run.
/// </summary>
public static class ScrcpyLocator
{
    public const string ManifestName = "MANIFEST.sha256";
    public const string VersionName = "VERSION";

    public static ScrcpyInstall Locate(string appBaseDirectory, string? customDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            return Inspect(customDirectory, isCustom: true);
        }

        return Inspect(Path.Combine(appBaseDirectory, "scrcpy"), isCustom: false);
    }

    public static ScrcpyInstall Inspect(string directory, bool isCustom)
    {
        var scrcpy = Path.Combine(directory, "scrcpy.exe");
        var adb = Path.Combine(directory, "adb.exe");
        if (!System.IO.Directory.Exists(directory) || !File.Exists(scrcpy))
        {
            return new ScrcpyInstall(directory, scrcpy, adb, null, isCustom, false,
                isCustom ? "scrcpy.exe was not found in the folder you selected." : "The bundled scrcpy is missing. Reinstall MrDeX.");
        }

        if (!File.Exists(adb))
        {
            return new ScrcpyInstall(directory, scrcpy, adb, null, isCustom, false, "adb.exe must be in the same folder as scrcpy.exe.");
        }

        var versionFile = Path.Combine(directory, VersionName);
        var version = File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : null;
        if (isCustom)
        {
            return new ScrcpyInstall(directory, scrcpy, adb, version, true, false, null);
        }

        var problem = VerifyManifest(directory);
        return new ScrcpyInstall(directory, scrcpy, adb, version, false, problem is null, problem);
    }

    /// <summary>Returns null when every listed file matches, otherwise a description of the first problem.</summary>
    public static string? VerifyManifest(string directory)
    {
        var manifest = Path.Combine(directory, ManifestName);
        if (!File.Exists(manifest))
        {
            return "The bundled scrcpy has no checksum manifest. Reinstall MrDeX.";
        }

        var count = 0;
        foreach (var line in File.ReadAllLines(manifest))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            // "<64 hex>  <relative path>" (sha256sum format; '*' marks binary mode)
            var space = trimmed.IndexOf(' ');
            if (space != 64)
            {
                return "The checksum manifest of the bundled scrcpy is damaged. Reinstall MrDeX.";
            }

            var expected = trimmed[..64];
            var relative = trimmed[65..].TrimStart(' ', '*');
            if (relative.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            {
                return "The checksum manifest of the bundled scrcpy is damaged. Reinstall MrDeX.";
            }

            var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                return $"The bundled component '{relative}' is missing. Reinstall MrDeX.";
            }

            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                return $"The bundled component '{relative}' was modified or damaged. Reinstall MrDeX.";
            }

            count++;
        }

        return count == 0 ? "The checksum manifest of the bundled scrcpy is empty. Reinstall MrDeX." : null;
    }
}
