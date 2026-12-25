using System.Text.Json;
using MrDeX.Core.Adb;

namespace MrDeX.Core.Scrcpy;

public enum GuardAction
{
    None,
    Warn,
    RestoreScreen,
}

public sealed record GuardDecision(GuardAction Action, string? Message);

public sealed record ScreenOffGuardSettings(
    int LowBatteryWarnPercent = 20,
    int LowBatteryRestorePercent = 8,
    double TemperatureWarnC = 42.0,
    double TemperatureRestoreC = 46.0);

/// <summary>
/// Decides, from the phone's battery and thermal readings, whether the screen-off mode is still safe. A dark screen hides the
/// usual warning signs, so MrDeX turns the screen back on by itself when the phone is overheating or nearly empty.
/// </summary>
public static class ScreenOffGuard
{
    private static readonly HashSet<string> RestoreThermal = ["severe", "critical", "emergency", "shutdown"];

    public static GuardDecision Evaluate(int? batteryPercent, bool? charging, double? temperatureC, string? thermalState, ScreenOffGuardSettings? settings = null)
    {
        settings ??= new ScreenOffGuardSettings();
        var thermal = thermalState?.ToLowerInvariant();

        if (thermal is not null && RestoreThermal.Contains(thermal))
        {
            return new GuardDecision(GuardAction.RestoreScreen, $"The phone reports a '{thermal}' thermal state. The screen was turned back on so the phone can cool down.");
        }

        if (temperatureC is { } t && t >= settings.TemperatureRestoreC)
        {
            return new GuardDecision(GuardAction.RestoreScreen, $"The battery is at {t:0.#} °C. The screen was turned back on so the phone can cool down.");
        }

        if (batteryPercent is { } p && charging != true && p <= settings.LowBatteryRestorePercent)
        {
            return new GuardDecision(GuardAction.RestoreScreen, $"The battery is at {p}% and not charging. The screen was turned back on.");
        }

        if (thermal == "moderate")
        {
            return new GuardDecision(GuardAction.Warn, "The phone is getting warm (moderate thermal state). Consider a lower quality preset.");
        }

        if (temperatureC is { } warm && warm >= settings.TemperatureWarnC)
        {
            return new GuardDecision(GuardAction.Warn, $"The battery is at {warm:0.#} °C. Consider a lower quality preset or a break.");
        }

        if (batteryPercent is { } low && charging != true && low <= settings.LowBatteryWarnPercent)
        {
            return new GuardDecision(GuardAction.Warn, $"The battery is at {low}% and not charging.");
        }

        return new GuardDecision(GuardAction.None, null);
    }
}

public enum ScreenOffMethod
{
    /// <summary>The display was powered off with Android's own command (Android 15 and newer), while the session keeps running.</summary>
    DisplayPowerCommand,

    /// <summary>This Android version has no such command; the mirroring session must be restarted with scrcpy's screen-off option.</summary>
    RestartWithScrcpyOption,
}

public sealed record PendingRestore(string Serial, DateTimeOffset Since);

/// <summary>
/// Turns the phone's display off and back on without touching the lock: PIN, pattern and biometrics are never bypassed or
/// disabled, and the phone locks by its own timeout as usual. A small state file remembers an unfinished screen-off so the
/// next start can put the screen back.
/// </summary>
public sealed class ScreenOffController(AdbClient adb, string stateFilePath)
{
    public const int DisplayPowerMinSdk = 35;

    public static ScreenOffMethod MethodFor(int sdk) => sdk >= DisplayPowerMinSdk ? ScreenOffMethod.DisplayPowerCommand : ScreenOffMethod.RestartWithScrcpyOption;

    public async Task<ScreenOffMethod> TurnOffAsync(string serial, int sdk, CancellationToken ct)
    {
        var method = MethodFor(sdk);
        if (method == ScreenOffMethod.DisplayPowerCommand)
        {
            WritePending(new PendingRestore(serial, DateTimeOffset.UtcNow)); // record first, so a crash cannot forget it
            await adb.DisplayPowerAsync(serial, 0, on: false, ct).ConfigureAwait(false);
        }

        return method;
    }

    /// <summary>Turns the display back on. Safe to call at any time, even if it is already on.</summary>
    public async Task RestoreAsync(string serial, int sdk, CancellationToken ct)
    {
        if (sdk >= DisplayPowerMinSdk)
        {
            await adb.DisplayPowerAsync(serial, 0, on: true, ct).ConfigureAwait(false);
        }

        await adb.WakeAsync(serial, ct).ConfigureAwait(false);
        ClearPending(serial);
    }

    public PendingRestore? ReadPending()
    {
        try
        {
            return File.Exists(stateFilePath) ? JsonSerializer.Deserialize<PendingRestore>(File.ReadAllText(stateFilePath)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }

    private void WritePending(PendingRestore pending)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
        File.WriteAllText(stateFilePath, JsonSerializer.Serialize(pending));
    }

    private void ClearPending(string serial)
    {
        if (ReadPending() is { } pending && pending.Serial != serial)
        {
            return;
        }

        try
        {
            File.Delete(stateFilePath);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}
