using MrDeX.Core.Adb;
using Xunit;

namespace MrDeX.Core.Tests;

/// <summary>Records every call and answers from a script, so adb logic can be tested without a phone.</summary>
internal sealed class FakeRunner : IProcessRunner
{
    private readonly Func<IReadOnlyList<string>, ProcessResult> _respond;

    public FakeRunner(Func<IReadOnlyList<string>, ProcessResult> respond) => _respond = respond;

    public List<(string Exe, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string>? Env)> Calls { get; } = [];

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null)
    {
        Calls.Add((fileName, arguments, environment));
        return Task.FromResult(_respond(arguments));
    }

    public Task<ProcessResult> RunToFileAsync(string fileName, IReadOnlyList<string> arguments, string outputPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Calls.Add((fileName, arguments, null));
        File.WriteAllBytes(outputPath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        return Task.FromResult(_respond(arguments));
    }

    public static ProcessResult Ok(string stdout = "") => new(0, stdout, "", false);

    public static ProcessResult Fail(string stderr) => new(1, "", stderr, false);
}

/// <summary>Compares string sequences without relying on overload resolution for collection expressions.</summary>
internal static class Expect
{
    public static void Sequence(IEnumerable<string> expected, IEnumerable<string> actual) =>
        Assert.Equal(expected.ToArray(), actual.ToArray());
}

public class AdbParserTests
{
    private const string DevicesOutput = """
        * daemon not running; starting now at tcp:5037
        * daemon started successfully
        List of devices attached
        R5CT123ABC             device usb:1-1 product:CPH2653EEA model:CPH2653 device:OP5D0DL1 transport_id:2
        192.168.1.20:5555      device product:CPH2653EEA model:CPH2653 device:OP5D0DL1 transport_id:3
        adb-0123-abcdef._adb-tls-connect._tcp device product:x model:Pixel_9 device:y transport_id:4
        0123456789ABCDEF       unauthorized usb:1-2 transport_id:5
        emulator-5554          offline
        ZZZ                    no permissions (user in plugdev group; are you root?) usb:1-3 transport_id:6

        """;

    [Fact]
    public void ParsesDeviceStatesAndTransport()
    {
        var devices = AdbParsers.ParseDevices(DevicesOutput);
        Assert.Equal(6, devices.Count);

        Assert.Equal(AdbDeviceState.Ready, devices[0].State);
        Assert.False(devices[0].IsWireless);
        Assert.Equal("CPH2653", devices[0].Model);
        Assert.Equal("2", devices[0].TransportId);

        Assert.True(devices[1].IsWireless);
        Assert.True(devices[2].IsWireless);
        Assert.Equal("Pixel 9", devices[2].DisplayName);
        Assert.Equal(AdbDeviceState.Unauthorized, devices[3].State);
        Assert.Equal(AdbDeviceState.Offline, devices[4].State);
        Assert.Equal(AdbDeviceState.NoPermissions, devices[5].State);
    }

    [Fact]
    public void ParsesMdnsServices()
    {
        const string output = "List of discovered mdns services\n" +
            "adb-R5CT-abcdef\t_adb-tls-connect._tcp.\t192.168.1.20:37453\n" +
            "studio-ab12\t_adb-tls-pairing._tcp.\t192.168.1.20:41234\n" +
            "broken line\n";
        var services = AdbParsers.ParseMdns(output);
        Assert.Equal(2, services.Count);
        Assert.True(services[0].IsConnect);
        Assert.Equal("192.168.1.20:37453", services[0].HostPort);
        Assert.True(services[1].IsPairing);
        Assert.Equal("studio-ab12", services[1].Name);
    }

    [Theory]
    [InlineData("54321\n", 54321)]
    [InlineData("\n  8080  \n", 8080)]
    public void ParsesForwardPort(string output, int expected) => Assert.Equal(expected, AdbParsers.ParseForwardPort(output));

    [Theory]
    [InlineData("error: closed")]
    [InlineData("")]
    [InlineData("99999")]
    public void RejectsBadForwardOutput(string output) => Assert.Null(AdbParsers.ParseForwardPort(output));

    [Fact]
    public void ParsesBatteryDump()
    {
        const string dump = """
            Current Battery Service state:
              AC powered: false
              USB powered: true
              Wireless powered: false
              status: 2
              health: 2
              present: true
              level: 87
              scale: 100
              voltage: 4123
              temperature: 301
            """;
        var b = AdbParsers.ParseBattery(dump);
        Assert.Equal(87, b.Percent);
        Assert.True(b.Charging);
        Assert.Equal(30.1, b.TemperatureC);
        Assert.Equal("usb", b.PoweredBy);
    }

    [Fact]
    public void ScreenStateReportsUnknownInsteadOfGuessing()
    {
        var known = AdbParsers.ParseScreenState("mWakefulness=Asleep\nDisplay Power: state=OFF\n", "mKeyguardShowing=true");
        Assert.Equal(Wakefulness.Asleep, known.Wakefulness);
        Assert.False(known.DisplayOn);
        Assert.True(known.KeyguardShowing);

        var unknown = AdbParsers.ParseScreenState("nothing useful", "nothing useful");
        Assert.Equal(Wakefulness.Unknown, unknown.Wakefulness);
        Assert.Null(unknown.DisplayOn);
        Assert.Null(unknown.KeyguardShowing);
    }

    [Theory]
    [InlineData("    mBaseDisplayInfo=DisplayInfo{\"Built-in Screen, displayId 0\", displayGroupId 0, flags SUPPORTS_PROTECTED_BUFFERS\n    mBaseDisplayInfo=DisplayInfo{\"MrDeX-ab12cd34, displayId 5\", displayGroupId 0", "MrDeX-ab12cd34", 5)]
    [InlineData("DisplayInfo{\"Built-in Screen\", displayId 0, flags\nDisplayInfo{\"MrDeX-ff\", displayId 12, flags", "MrDeX-ff", 12)]
    public void FindsDisplayIdInBothDumpFormats(string dump, string name, int expected) => Assert.Equal(expected, AdbParsers.ParseDisplayId(dump, name));

    [Fact]
    public void DisplayNotFoundIsNull() => Assert.Null(AdbParsers.ParseDisplayId("DisplayInfo{\"Built-in Screen, displayId 0\"", "MrDeX-x"));

    [Theory]
    [InlineData("priority=0 preferredOrder=0 match=0x108000 specificIndex=-1 isDefault=false\ncom.android.chrome/com.google.android.apps.chrome.Main\n", "com.android.chrome/com.google.android.apps.chrome.Main")]
    [InlineData("pkg.a/.Main$Inner\n", "pkg.a/.Main$Inner")]
    [InlineData("pkg.a/Main;reboot\n", null)]
    [InlineData("pkg.a/pkg.a.Main$Inner\n", "pkg.a/pkg.a.Main$Inner")]
    [InlineData("No activity found\n", null)]
    public void ParsesResolvedComponent(string output, string? expected) => Assert.Equal(expected, AdbParsers.ParseResolvedComponent(output));

    [Fact]
    public void PackageListKeepsOnlyValidNames()
    {
        var list = AdbParsers.ParsePackageList("package:com.b.app\npackage:com.a.app\npackage:bad name\nnoise\npackage:x;rm -rf\n");
        Expect.Sequence(["com.a.app", "com.b.app"], list);
    }

    [Fact]
    public void ParsesGetProp()
    {
        var props = AdbParsers.ParseGetProp("[ro.product.model]: [CPH2653]\n[ro.build.version.sdk]: [36]\n[empty]: []\n");
        Assert.Equal("CPH2653", props["ro.product.model"]);
        Assert.Equal("36", props["ro.build.version.sdk"]);
        Assert.Equal("", props["empty"]);
    }
}

public class AdbClientTests
{
    private static AdbClient Client(FakeRunner runner) => new(runner, "adb.exe");

    [Theory]
    [InlineData("R5CT123ABC", true)]
    [InlineData("192.168.1.20:5555", true)]
    [InlineData("adb-0123-abcdef._adb-tls-connect._tcp", true)]
    [InlineData("a b", false)]
    [InlineData("x; rm -rf /", false)]
    [InlineData("", false)]
    [InlineData("$(id)", false)]
    [InlineData("--exec", false)]
    [InlineData("-s", false)]
    [InlineData("abc\n", false)]
    [InlineData("192.168.1.20:5555\n", false)]
    public void SerialValidation(string serial, bool valid) => Assert.Equal(valid, AdbClient.IsValidSerial(serial));

    [Theory]
    [InlineData("192.168.1.20:41234", true)]
    [InlineData("phone.local:5555", true)]
    [InlineData("[fe80::1]:5555", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData("192.168.1.20:0", false)]
    [InlineData("192.168.1.20:70000", false)]
    [InlineData("host name:5555", false)]
    [InlineData("a&b:5555", false)]
    [InlineData("-host:5555", false)]
    [InlineData("host\n:5555", false)]
    public void HostPortValidation(string value, bool valid) => Assert.Equal(valid, AdbClient.IsValidHostPort(value));

    [Fact]
    public async Task ShellRejectsUnsafeTokensBeforeStartingAnything()
    {
        var runner = new FakeRunner(_ => FakeRunner.Ok());
        var adb = Client(runner);
        foreach (var bad in new[] { "a b", "x;y", "$(id)", "`id`", "a|b", "a&b", "'q'", "\"q\"", "a>b", "a\nb", "abc\n", "abc\r\n", "\nabc", "" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => adb.ShellAsync("R5CT123ABC", ["echo", bad]));
        }

        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task ShellPassesValidatedTokensAsSeparateArguments()
    {
        var runner = new FakeRunner(_ => FakeRunner.Ok("ok"));
        await Client(runner).ShellAsync("R5CT123ABC", ["cmd", "display", "power-off", "0"]);
        Expect.Sequence(["-s", "R5CT123ABC", "shell", "cmd", "display", "power-off", "0"], runner.Calls.Single().Args);
    }

    [Fact]
    public async Task ForwardUsesAnAutomaticLocalPortAndReturnsIt()
    {
        var runner = new FakeRunner(_ => FakeRunner.Ok("54321\n"));
        var port = await Client(runner).ForwardAsync("R5CT123ABC", 47653);
        Assert.Equal(54321, port);
        Expect.Sequence(["-s", "R5CT123ABC", "forward", "tcp:0", "tcp:47653"], runner.Calls.Single().Args);
    }

    [Fact]
    public async Task PairValidatesInputAndChecksTheResult()
    {
        var ok = new FakeRunner(_ => FakeRunner.Ok("Successfully paired to 192.168.1.20:41234 [guid=adb-x]"));
        await Client(ok).PairAsync("192.168.1.20:41234", "123456");
        Expect.Sequence(["pair", "192.168.1.20:41234", "123456"], ok.Calls.Single().Args);

        var untouched = new FakeRunner(_ => FakeRunner.Ok());
        await Assert.ThrowsAsync<ArgumentException>(() => Client(untouched).PairAsync("not-an-address", "123456"));
        await Assert.ThrowsAsync<ArgumentException>(() => Client(untouched).PairAsync("192.168.1.20:41234", "12345"));
        await Assert.ThrowsAsync<ArgumentException>(() => Client(untouched).PairAsync("192.168.1.20:41234", "12345a"));
        Assert.Empty(untouched.Calls);

        var failed = new FakeRunner(_ => FakeRunner.Ok("Failed to authenticate to 192.168.1.20:41234"));
        var ex = await Assert.ThrowsAsync<AdbException>(() => Client(failed).PairAsync("192.168.1.20:41234", "123456"));
        Assert.Contains("Failed to authenticate", ex.Output);
    }

    [Fact]
    public async Task ConnectRecognizesSuccessAndFailure()
    {
        await Client(new FakeRunner(_ => FakeRunner.Ok("connected to 192.168.1.20:5555"))).ConnectAsync("192.168.1.20:5555");
        await Client(new FakeRunner(_ => FakeRunner.Ok("already connected to 192.168.1.20:5555"))).ConnectAsync("192.168.1.20:5555");
        await Assert.ThrowsAsync<AdbException>(() => Client(new FakeRunner(_ => FakeRunner.Ok("failed to connect to '192.168.1.20:5555': Connection refused"))).ConnectAsync("192.168.1.20:5555"));
    }

    [Fact]
    public async Task RestartServerStopsThenStartsAndReportsAFailedStart()
    {
        var runner = new FakeRunner(_ => FakeRunner.Ok());
        await Client(runner).RestartServerAsync();
        Assert.Equal(2, runner.Calls.Count);
        Expect.Sequence(["kill-server"], runner.Calls[0].Args);
        Expect.Sequence(["start-server"], runner.Calls[1].Args);

        var failing = new FakeRunner(args => args[0] == "kill-server" ? FakeRunner.Ok() : FakeRunner.Fail("cannot bind to 5037"));
        var ex = await Assert.ThrowsAsync<AdbException>(() => Client(failing).RestartServerAsync());
        Assert.Contains("5037", ex.Output);
    }

    [Fact]
    public async Task StartActivityQuotesOnlyAValidatedComponent()
    {
        var runner = new FakeRunner(_ => FakeRunner.Ok("Starting: Intent { cmp=pkg.a/pkg.a.Main$Inner }"));
        await Client(runner).StartActivityOnDisplayAsync("R5CT123ABC", 5, "pkg.a/pkg.a.Main$Inner");
        Assert.Equal("'pkg.a/pkg.a.Main$Inner'", runner.Calls.Single().Args.Last());

        await Assert.ThrowsAsync<ArgumentException>(() => Client(runner).StartActivityOnDisplayAsync("R5CT123ABC", 5, "pkg.a/Main';reboot;'"));
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task ScreenshotWritesAPngAndRejectsOtherOutput()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mrdex-test-{Guid.NewGuid():N}.png");
        try
        {
            var runner = new FakeRunner(_ => FakeRunner.Ok());
            await Client(runner).ScreenshotAsync("R5CT123ABC", path, displayId: 5);
            Assert.True(File.Exists(path));
            Expect.Sequence(["-s", "R5CT123ABC", "exec-out", "screencap", "-p", "-d", "5"], runner.Calls.Single().Args);

            File.Delete(path);
            var failing = new FakeRunner(_ => FakeRunner.Fail("error: device offline"));
            await Assert.ThrowsAsync<AdbException>(() => Client(failing).ScreenshotAsync("R5CT123ABC", path, null));
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MonitorRaisesOnlyWhenTheListChanges()
    {
        var output = "List of devices attached\nR5CT device model:A\n";
        var adb = Client(new FakeRunner(_ => FakeRunner.Ok(output)));
        await using var monitor = new DeviceMonitor(adb);
        var changes = 0;
        monitor.DevicesChanged += _ => changes++;

        await monitor.PollOnceAsync(CancellationToken.None);
        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(1, changes);
        Assert.Single(monitor.Devices);

        await using var failing = new DeviceMonitor(Client(new FakeRunner(_ => FakeRunner.Fail("cannot connect to daemon"))));
        await failing.PollOnceAsync(CancellationToken.None);
        Assert.NotNull(failing.LastError);
    }
}
