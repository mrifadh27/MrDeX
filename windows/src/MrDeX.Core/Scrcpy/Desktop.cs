using System.Globalization;
using MrDeX.Core.Adb;
using MrDeX.Core.Protocol;

namespace MrDeX.Core.Scrcpy;

public sealed record DesktopDisplayMode(int Width, int Height, int Dpi)
{
    public static DesktopDisplayMode Hd { get; } = new(1280, 720, 160);

    public static DesktopDisplayMode FullHd { get; } = new(1920, 1080, 240);

    public static DesktopDisplayMode Qhd { get; } = new(2560, 1440, 280);

    public string ToScrcpy() => string.Create(CultureInfo.InvariantCulture, $"{Width}x{Height}/{Dpi}");

    public override string ToString() => $"{Width} x {Height}";
}

/// <summary>How Desktop Mode arranges apps: one window per app, or one shared desktop window that apps are opened into.</summary>
public enum DesktopLayout
{
    AppWindows,
    Workspace,
}

public sealed class DesktopModeException(string message) : Exception(message);

/// <summary>
/// Desktop Mode, built on scrcpy's virtual displays. Two layouts are offered:
/// "app windows" (one virtual display and one Windows window per app) and a "shared workspace" (one virtual display in one
/// window, extra apps launched into it). The apps keep running on the phone; the windows are mirrors of them, not Windows apps.
/// </summary>
public sealed class DesktopMode(AdbClient adb)
{
    /// <summary>scrcpy's virtual display needs Android 11 (API 30).</summary>
    public const int MinSdk = 30;

    public static bool IsSupported(int sdk) => sdk >= MinSdk;

    public static ScrcpyOptions ForAppWindow(ScrcpyOptions baseOptions, string package, string appLabel, DesktopDisplayMode mode) =>
        baseOptions with
        {
            NewDisplay = mode.ToScrcpy(),
            StartApp = package,
            WindowTitle = appLabel,
            VirtualDisplayName = null,
        };

    public static string WorkspaceName(string sessionId) => $"MrDeX-{sessionId}";

    public static ScrcpyOptions ForWorkspace(ScrcpyOptions baseOptions, string workspaceName, DesktopDisplayMode mode) =>
        baseOptions with
        {
            NewDisplay = mode.ToScrcpy(),
            VirtualDisplayName = workspaceName,
            WindowTitle = "MrDeX Desktop",
            StartApp = null,
        };

    /// <summary>
    /// Opens an app on the workspace's virtual display. Fails with a plain-language message when the display cannot be found or
    /// the phone refuses to place the app there (some apps and some vendor builds only run on the main screen).
    /// </summary>
    public async Task LaunchInWorkspaceAsync(string serial, string workspaceName, string package, CancellationToken ct)
    {
        if (!PathRules.IsValidPackageName(package))
        {
            throw new DesktopModeException("That app name is not valid.");
        }

        var displayId = await adb.FindDisplayIdAsync(serial, workspaceName, ct).ConfigureAwait(false)
            ?? throw new DesktopModeException("The desktop display was not found on the phone. Restart Desktop Mode.");
        var component = await adb.ResolveLauncherActivityAsync(serial, package, ct).ConfigureAwait(false)
            ?? throw new DesktopModeException("This app has no launcher screen that can be opened from the computer.");
        try
        {
            await adb.StartActivityOnDisplayAsync(serial, displayId, component, ct).ConfigureAwait(false);
        }
        catch (AdbException e)
        {
            throw new DesktopModeException($"The phone would not open this app on the desktop display. {FirstLine(e.Output)}");
        }
    }

    private static string FirstLine(string output) => output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
}
