using System.Globalization;
using System.Text.RegularExpressions;
using MrDeX.Core.Protocol;

namespace MrDeX.Core.Adb;

public sealed class AdbException(string message, string output) : Exception(message)
{
    /// <summary>Raw adb output, for the troubleshooter and the diagnostics log (it is sanitized before logging).</summary>
    public string Output { get; } = output;
}

public sealed record DeviceInfo(string Manufacturer, string Model, string AndroidRelease, int Sdk, string Brand, string DeviceName);

/// <summary>
/// Thin wrapper around adb.exe. Every call passes an argument list (no shell on this computer). Commands that run on the
/// phone's shell only accept tokens from a conservative character set, so nothing received from a phone can be injected.
/// </summary>
public sealed partial class AdbClient(IProcessRunner runner, string adbPath)
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    public string AdbPath { get; } = adbPath;

    [GeneratedRegex(@"^[A-Za-z0-9_.:/=@,+\-]+\z")]
    private static partial Regex SafeShellToken();

    [GeneratedRegex(@"^[A-Za-z0-9._][A-Za-z0-9._\-]*\z|^\[[0-9a-fA-F:]+\]\z")]
    private static partial Regex HostRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.\-]*(\._adb-tls-connect\._tcp)?\z")]
    private static partial Regex SerialRegex();

    public static bool IsValidSerial(string serial) => serial.Length is > 0 and <= 128 && SerialRegex().IsMatch(serial) || IsValidHostPort(serial);

    public static bool IsValidHostPort(string value)
    {
        var colon = value.LastIndexOf(':');
        return colon > 0
            && int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is >= 1 and <= 65535
            && HostRegex().IsMatch(value[..colon]);
    }

    public static bool IsValidPairingCode(string code) => code.Length == 6 && code.All(char.IsAsciiDigit);

    // ------------------------------------------------------------------ server and devices

    public async Task<string> VersionAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["version"], DefaultTimeout, ct).ConfigureAwait(false);
        return result.StdOut.Split('\n').FirstOrDefault()?.Trim() ?? "";
    }

    /// <summary>Stops and starts the adb server (the "Restart adb" fix for offline devices and a stuck server).</summary>
    public async Task RestartServerAsync(CancellationToken ct = default)
    {
        await RunAsync(["kill-server"], DefaultTimeout, ct).ConfigureAwait(false); // fine if no server was running
        var started = await RunAsync(["start-server"], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (!started.Success)
        {
            throw new AdbException("The adb server did not start.", started.Combined);
        }
    }

    public async Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["devices", "-l"], DefaultTimeout, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new AdbException("adb could not list devices.", result.Combined);
        }

        return AdbParsers.ParseDevices(result.StdOut);
    }

    public async Task<DeviceInfo> GetDeviceInfoAsync(string serial, CancellationToken ct = default)
    {
        var result = await RunForDeviceAsync(serial, ["shell", "getprop"], DefaultTimeout, ct).ConfigureAwait(false);
        var props = AdbParsers.ParseGetProp(result.StdOut);
        string Prop(string key) => props.TryGetValue(key, out var v) ? v : "";
        _ = int.TryParse(Prop("ro.build.version.sdk"), NumberStyles.None, CultureInfo.InvariantCulture, out var sdk);
        return new DeviceInfo(
            Prop("ro.product.manufacturer"), Prop("ro.product.model"), Prop("ro.build.version.release"), sdk, Prop("ro.product.brand"), Prop("ro.product.device"));
    }

    // ------------------------------------------------------------------ forwarding

    /// <summary>
    /// Makes the phone's companion port reachable on a free loopback port of this computer, through the adb connection that is
    /// already authorized (USB or wireless debugging). Returns the local port.
    /// </summary>
    public async Task<int> ForwardAsync(string serial, int remotePort, CancellationToken ct = default)
    {
        var result = await RunForDeviceAsync(serial, ["forward", "tcp:0", $"tcp:{remotePort}"], DefaultTimeout, ct).ConfigureAwait(false);
        return AdbParsers.ParseForwardPort(result.StdOut)
            ?? throw new AdbException("adb did not report the local port it opened.", result.Combined);
    }

    public async Task RemoveForwardAsync(string serial, int localPort, CancellationToken ct = default)
    {
        await RunForDeviceAsync(serial, ["forward", "--remove", $"tcp:{localPort}"], DefaultTimeout, ct, throwOnFailure: false).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ wireless debugging

    public async Task<bool> MdnsAvailableAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["mdns", "check"], DefaultTimeout, ct).ConfigureAwait(false);
        return result.Success && !result.Combined.Contains("unavailable", StringComparison.OrdinalIgnoreCase) && !result.Combined.Contains("ERROR", StringComparison.Ordinal);
    }

    public async Task<IReadOnlyList<MdnsService>> MdnsServicesAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["mdns", "services"], DefaultTimeout, ct).ConfigureAwait(false);
        return result.Success ? AdbParsers.ParseMdns(result.StdOut) : [];
    }

    /// <summary>Pairs with a phone using the six-digit code from Developer options. The code is single-use and expires quickly.</summary>
    public async Task PairAsync(string hostPort, string code, CancellationToken ct = default)
    {
        if (!IsValidHostPort(hostPort))
        {
            throw new ArgumentException("Enter the pairing address as address:port.", nameof(hostPort));
        }

        if (!IsValidPairingCode(code))
        {
            throw new ArgumentException("The pairing code has six digits.", nameof(code));
        }

        var result = await RunAsync(["pair", hostPort, code], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (!AdbParsers.PairSucceeded(result.Combined))
        {
            throw new AdbException("Pairing failed. Check the code and that the phone still shows the pairing dialog.", result.Combined);
        }
    }

    public async Task ConnectAsync(string hostPort, CancellationToken ct = default)
    {
        if (!IsValidHostPort(hostPort))
        {
            throw new ArgumentException("Enter the address as address:port.", nameof(hostPort));
        }

        var result = await RunAsync(["connect", hostPort], TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        if (!AdbParsers.ConnectSucceeded(result.Combined))
        {
            throw new AdbException("Could not connect to the phone.", result.Combined);
        }
    }

    public async Task DisconnectAsync(string hostPort, CancellationToken ct = default)
    {
        if (IsValidHostPort(hostPort))
        {
            await RunAsync(["disconnect", hostPort], DefaultTimeout, ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ phone shell (validated tokens only)

    /// <summary>Runs a command in the phone's shell. Every token must match a conservative character set.</summary>
    public async Task<string> ShellAsync(string serial, IReadOnlyList<string> tokens, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        foreach (var token in tokens)
        {
            if (!SafeShellToken().IsMatch(token))
            {
                throw new ArgumentException($"Unsafe shell token rejected: {token.Length} characters.", nameof(tokens));
            }
        }

        var result = await RunForDeviceAsync(serial, ["shell", .. tokens], timeout ?? DefaultTimeout, ct, throwOnFailure: false).ConfigureAwait(false);
        return result.StdOut;
    }

    public Task<string> DumpsysAsync(string serial, string service, CancellationToken ct = default) =>
        ShellAsync(serial, ["dumpsys", service], ct, TimeSpan.FromSeconds(30));

    public async Task<ScreenState> GetScreenStateAsync(string serial, CancellationToken ct = default)
    {
        var power = await DumpsysAsync(serial, "power", ct).ConfigureAwait(false);
        var window = await ShellAsync(serial, ["dumpsys", "window", "policy"], ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        return AdbParsers.ParseScreenState(power, window);
    }

    public async Task<BatterySnapshot> GetBatteryAsync(string serial, CancellationToken ct = default) =>
        AdbParsers.ParseBattery(await DumpsysAsync(serial, "battery", ct).ConfigureAwait(false));

    /// <summary>Asks Android to turn a display's power off (Android 15 and newer). Locking and credentials are not affected.</summary>
    public Task DisplayPowerAsync(string serial, int displayId, bool on, CancellationToken ct = default) =>
        ShellAsync(serial, ["cmd", "display", on ? "power-on" : "power-off", displayId.ToString(CultureInfo.InvariantCulture)], ct);

    /// <summary>
    /// Turns the screen on if it is off. The lock screen stays: this never unlocks the phone and the owner still has to
    /// authenticate with their PIN, pattern or biometrics.
    /// </summary>
    public Task WakeAsync(string serial, CancellationToken ct = default) => ShellAsync(serial, ["input", "keyevent", "KEYCODE_WAKEUP"], ct);

    public async Task<IReadOnlyList<string>> ListUserPackagesAsync(string serial, CancellationToken ct = default) =>
        AdbParsers.ParsePackageList(await ShellAsync(serial, ["pm", "list", "packages", "-3"], ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false));

    public async Task<int?> FindDisplayIdAsync(string serial, string displayName, CancellationToken ct = default) =>
        AdbParsers.ParseDisplayId(await DumpsysAsync(serial, "display", ct).ConfigureAwait(false), displayName);

    public async Task<string?> ResolveLauncherActivityAsync(string serial, string package, CancellationToken ct = default)
    {
        if (!PathRules.IsValidPackageName(package))
        {
            throw new ArgumentException("Invalid package name", nameof(package));
        }

        var output = await ShellAsync(serial, ["cmd", "package", "resolve-activity", "--brief", "-c", "android.intent.category.LAUNCHER", package], ct).ConfigureAwait(false);
        return AdbParsers.ParseResolvedComponent(output);
    }

    /// <summary>Starts an app's launcher activity on a specific display (used by the shared desktop workspace).</summary>
    public async Task StartActivityOnDisplayAsync(string serial, int displayId, string component, CancellationToken ct = default)
    {
        if (!AdbParsers.ComponentRegex().IsMatch(component))
        {
            throw new ArgumentException("Invalid component name", nameof(component));
        }

        // The component was validated against a strict pattern that may contain '$' (nested classes), so it is single-quoted for the
        // phone's shell; the pattern excludes quotes, so the quoting cannot be broken out of.
        var result = await RunForDeviceAsync(
            serial,
            ["shell", "am", "start", "--display", displayId.ToString(CultureInfo.InvariantCulture), "-n", $"'{component}'"],
            DefaultTimeout,
            ct,
            throwOnFailure: false).ConfigureAwait(false);
        if (result.Combined.Contains("Error", StringComparison.Ordinal) || !result.Success)
        {
            throw new AdbException("The app could not be started on the desktop display.", result.Combined);
        }
    }

    /// <summary>
    /// Saves a PNG of the phone's screen. Protected content (secure windows, DRM video) comes out black because Android itself
    /// refuses to capture it; MrDeX does not try to get around that.
    /// </summary>
    public async Task ScreenshotAsync(string serial, string outputPath, int? displayId, CancellationToken ct = default)
    {
        if (!IsValidSerial(serial))
        {
            throw new ArgumentException("Invalid device serial", nameof(serial));
        }

        List<string> arguments = ["-s", serial, "exec-out", "screencap", "-p"];
        if (displayId is { } id)
        {
            arguments.AddRange(["-d", id.ToString(CultureInfo.InvariantCulture)]);
        }

        var result = await runner.RunToFileAsync(AdbPath, arguments, outputPath, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (!result.Success || !HasPngSignature(outputPath))
        {
            TryDelete(outputPath);
            throw new AdbException("The screenshot could not be taken.", result.Combined);
        }
    }

    private static bool HasPngSignature(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            return stream.Read(head) == 8 && head.SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    // ------------------------------------------------------------------ install and uninstall (only ever after the person confirmed)

    /// <summary>Installs an APK that the person picked and confirmed. Never called without that confirmation.</summary>
    public async Task InstallApkAsync(string serial, string apkPath, CancellationToken ct = default)
    {
        if (!Path.IsPathFullyQualified(apkPath) || !apkPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || !File.Exists(apkPath))
        {
            throw new ArgumentException("Choose an existing .apk file.", nameof(apkPath));
        }

        var result = await RunForDeviceAsync(serial, ["install", "-r", apkPath], TimeSpan.FromMinutes(5), ct, throwOnFailure: false).ConfigureAwait(false);
        if (!result.Success || !result.Combined.Contains("Success", StringComparison.Ordinal))
        {
            throw new AdbException("The app could not be installed.", result.Combined);
        }
    }

    /// <summary>Removes an app the person chose and confirmed. The caller only offers this for apps the person installed.</summary>
    public async Task UninstallAsync(string serial, string package, CancellationToken ct = default)
    {
        if (!PathRules.IsValidPackageName(package))
        {
            throw new ArgumentException("Invalid package name", nameof(package));
        }

        var output = await ShellAsync(serial, ["pm", "uninstall", package], ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (!output.Contains("Success", StringComparison.Ordinal))
        {
            throw new AdbException("The app could not be removed.", output);
        }
    }

    // ------------------------------------------------------------------ plumbing

    private Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct) =>
        runner.RunAsync(AdbPath, arguments, timeout, ct);

    private async Task<ProcessResult> RunForDeviceAsync(
        string serial, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, bool throwOnFailure = true)
    {
        if (!IsValidSerial(serial))
        {
            throw new ArgumentException("Invalid device serial", nameof(serial));
        }

        var result = await runner.RunAsync(AdbPath, ["-s", serial, .. arguments], timeout, ct).ConfigureAwait(false);
        if (throwOnFailure && !result.Success)
        {
            throw new AdbException("adb reported an error.", result.Combined);
        }

        return result;
    }
}
