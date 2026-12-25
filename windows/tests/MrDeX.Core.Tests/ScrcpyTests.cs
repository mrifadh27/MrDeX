using System.Security.Cryptography;
using MrDeX.Core.Adb;
using MrDeX.Core.Scrcpy;
using Xunit;

namespace MrDeX.Core.Tests;

public class ScrcpyArgsTests
{
    private static ScrcpyOptions Options(Func<ScrcpyOptions, ScrcpyOptions>? tweak = null)
    {
        var o = new ScrcpyOptions { Serial = "R5CT123ABC", Profile = Presets.For(QualityPreset.Balanced) };
        return tweak is null ? o : tweak(o);
    }

    [Fact]
    public void BalancedPresetProducesExpectedArguments()
    {
        var args = ScrcpyArgsBuilder.Build(Options()).Arguments;
        Assert.Equal("--serial=R5CT123ABC", args[0]);
        Assert.Contains("--video-codec=h264", args);
        Assert.Contains("--video-bit-rate=12M", args);
        Assert.Contains("--max-size=1920", args);
        Assert.Contains("--max-fps=60", args);
    }

    [Fact]
    public void PrivacyDefaultsAreOff()
    {
        var args = ScrcpyArgsBuilder.Build(Options()).Arguments;
        Assert.Contains("--no-clipboard-autosync", args);
        Assert.DoesNotContain("--turn-screen-off", args);
        Assert.DoesNotContain("--stay-awake", args);
        Assert.DoesNotContain("--power-off-on-close", args);
    }

    [Fact]
    public void ClipboardSyncOnlyWhenAskedFor()
    {
        Assert.DoesNotContain("--no-clipboard-autosync", ScrcpyArgsBuilder.Build(Options(o => o with { ClipboardSync = true })).Arguments);
    }

    [Fact]
    public void UltraHasNoSizeOrFpsCap()
    {
        var args = ScrcpyArgsBuilder.Build(Options(o => o with { Profile = Presets.For(QualityPreset.Ultra) })).Arguments;
        Assert.DoesNotContain(args, a => a.StartsWith("--max-size", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.StartsWith("--max-fps", StringComparison.Ordinal));
        Assert.Contains("--video-codec=h265", args);
    }

    [Fact]
    public void ScreenOffAndKeepAwakeOverUsb()
    {
        var command = ScrcpyArgsBuilder.Build(Options(o => o with { TurnScreenOff = true, StayAwake = true, PowerOffOnClose = true }));
        Assert.Contains("--turn-screen-off", command.Arguments);
        Assert.Contains("--stay-awake", command.Arguments);
        Assert.Contains("--power-off-on-close", command.Arguments);
        Assert.Empty(command.Notes);
    }

    [Fact]
    public void KeepAwakeIsNotRequestedOverWirelessAndTheUserIsTold()
    {
        var command = ScrcpyArgsBuilder.Build(Options(o => o with { StayAwake = true, IsWireless = true }));
        Assert.DoesNotContain("--stay-awake", command.Arguments);
        Assert.Single(command.Notes);
    }

    [Fact]
    public void AoaInputFallsBackOverWireless()
    {
        var wireless = ScrcpyArgsBuilder.Build(Options(o => o with { Keyboard = InputMode.Aoa, Mouse = InputMode.Aoa, IsWireless = true }));
        Assert.DoesNotContain(wireless.Arguments, a => a.Contains("aoa", StringComparison.Ordinal));
        Assert.Equal(2, wireless.Notes.Count);

        var usb = ScrcpyArgsBuilder.Build(Options(o => o with { Keyboard = InputMode.Aoa, Mouse = InputMode.Uhid }));
        Assert.Contains("--keyboard=aoa", usb.Arguments);
        Assert.Contains("--mouse=uhid", usb.Arguments);
    }

    [Fact]
    public void NoControlOmitsInputAndClipboardOptions()
    {
        var args = ScrcpyArgsBuilder.Build(Options(o => o with { Control = false, Keyboard = InputMode.Uhid })).Arguments;
        Assert.Contains("--no-control", args);
        Assert.DoesNotContain(args, a => a.StartsWith("--keyboard", StringComparison.Ordinal));
        Assert.DoesNotContain("--no-clipboard-autosync", args);
    }

    [Fact]
    public void DesktopDisplayOptions()
    {
        var args = ScrcpyArgsBuilder.Build(Options(o => DesktopMode.ForAppWindow(o, "com.android.chrome", "Chrome", DesktopDisplayMode.FullHd))).Arguments;
        Assert.Contains("--new-display=1920x1080/240", args);
        Assert.Contains("--start-app=com.android.chrome", args);
        Assert.Contains("--window-title=Chrome", args);

        var workspace = ScrcpyArgsBuilder.Build(Options(o => DesktopMode.ForWorkspace(o, "MrDeX-ab12cd34", DesktopDisplayMode.Hd))).Arguments;
        Assert.Contains("--new-display=1280x720/160", workspace);
        Assert.Contains("--vd-name=MrDeX-ab12cd34", workspace);
    }

    [Fact]
    public void ForceStopUsesThePlusPrefix()
    {
        var args = ScrcpyArgsBuilder.Build(Options(o => o with { NewDisplay = "", StartApp = "com.a.b", ForceStopApp = true })).Arguments;
        Assert.Contains("--new-display", args);
        Assert.Contains("--start-app=+com.a.b", args);
    }

    [Theory]
    [InlineData("bad serial")]
    [InlineData("x;y")]
    [InlineData("--exec")]
    public void RejectsUnsafeSerial(string serial) =>
        Assert.Throws<ArgumentException>(() => ScrcpyArgsBuilder.Build(Options(o => o with { Serial = serial })));

    [Theory]
    [InlineData("com.a.b --no-control")]
    [InlineData("not a package")]
    [InlineData("com..a")]
    public void RejectsUnsafePackage(string package) =>
        Assert.Throws<ArgumentException>(() => ScrcpyArgsBuilder.Build(Options(o => o with { NewDisplay = "", StartApp = package })));

    [Theory]
    [InlineData("1920x1080; calc")]
    [InlineData("big")]
    [InlineData("1920x1080/2")]
    public void RejectsUnsafeDisplaySize(string size) =>
        Assert.Throws<ArgumentException>(() => ScrcpyArgsBuilder.Build(Options(o => o with { NewDisplay = size })));

    [Theory]
    [InlineData("relative.mp4")]
    [InlineData("C:\\videos\\x.exe")]
    [InlineData("C:\\videos\\x")]
    public void RejectsUnsafeRecordingPath(string path) =>
        Assert.Throws<ArgumentException>(() => ScrcpyArgsBuilder.Build(Options(o => o with { RecordPath = path })));

    [Fact]
    public void WindowTitleIsCleaned()
    {
        Assert.Equal("My app", ScrcpyArgsBuilder.CleanTitle("My\u0000 app\u202E"));
        Assert.StartsWith("_", ScrcpyArgsBuilder.CleanTitle("--no-control"));
        Assert.Equal(80, ScrcpyArgsBuilder.CleanTitle(new string('x', 200)).Length);
    }
}

public class StreamPlannerTests
{
    private const string EncoderOutput = """
        [server] INFO: Device: [OnePlus] CPH2653 (Android 16)
            --video-codec=h264 --video-encoder='c2.qti.avc.encoder' (hw)
            --video-codec=h264 --video-encoder='c2.android.avc.encoder' (sw)
            --video-codec=h265 --video-encoder='c2.qti.hevc.encoder' (hw)
            --video-codec=av1 --video-encoder='c2.android.av1.encoder' (sw)
        """;

    [Fact]
    public void ParsesEncoderList()
    {
        var encoders = EncoderParser.Parse(EncoderOutput);
        Assert.Equal(4, encoders.Count);
        Assert.Equal(new VideoEncoder("h264", "c2.qti.avc.encoder", EncoderKind.Hardware), encoders[0]);
        Assert.Equal(EncoderKind.Software, encoders[1].Kind);
    }

    [Fact]
    public void HighQualityUsesHevcWhenTheHardwareHasIt()
    {
        var plan = StreamPlanner.Plan(QualityPreset.HighQuality, CodecPreference.Auto, EncoderParser.Parse(EncoderOutput));
        Assert.Equal(VideoCodec.H265, plan.Effective.Codec);
        Assert.Equal("c2.qti.hevc.encoder", plan.VideoEncoder);
        Assert.False(plan.WasReduced);
    }

    [Fact]
    public void FallsBackToH264AndSaysSoWhenNoHevcEncoderExists()
    {
        var onlyAvc = EncoderParser.Parse("--video-codec=h264 --video-encoder='x.avc' (hw)");
        var plan = StreamPlanner.Plan(QualityPreset.Ultra, CodecPreference.Auto, onlyAvc);
        Assert.Equal(VideoCodec.H264, plan.Effective.Codec);
        Assert.True(plan.WasReduced);
        Assert.Contains(plan.Notes, n => n.Contains("no H.265", StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownEncoderListNeverAssumesHevc()
    {
        var plan = StreamPlanner.Plan(QualityPreset.Ultra, CodecPreference.H265, null);
        Assert.Equal(VideoCodec.H264, plan.Effective.Codec);
        Assert.Null(plan.VideoEncoder);
        Assert.Single(plan.Notes);
    }

    [Fact]
    public void UserCanForceH264()
    {
        var plan = StreamPlanner.Plan(QualityPreset.Ultra, CodecPreference.H264, EncoderParser.Parse(EncoderOutput));
        Assert.Equal(VideoCodec.H264, plan.Effective.Codec);
        Assert.Equal("c2.qti.avc.encoder", plan.VideoEncoder);
    }

    [Fact]
    public void FallbackLadderGivesUpHevcThenStepsDownThenStops()
    {
        var encoders = EncoderParser.Parse(EncoderOutput);
        var plan = StreamPlanner.Plan(QualityPreset.Ultra, CodecPreference.Auto, encoders);
        var seen = new List<string> { Describe(plan) };
        for (var next = StreamPlanner.NextFallback(plan, encoders); next is not null; next = StreamPlanner.NextFallback(next, encoders))
        {
            plan = next;
            seen.Add(Describe(plan));
        }

        Expect.Sequence(["Ultra/H265", "Ultra/H264", "HighQuality/H264", "Balanced/H264", "BatterySaver/H264"], seen);
        Assert.Null(StreamPlanner.NextFallback(plan, encoders));
        Assert.True(plan.WasReduced);
        Assert.Equal(Presets.For(QualityPreset.Ultra), plan.Requested); // the plan still remembers what was asked for

        static string Describe(SessionPlan p) => $"{p.Preset}/{p.Effective.Codec}";
    }

    [Fact]
    public void LogParserReadsEffectiveSettings()
    {
        const string log = """
            [server] INFO: Device: [OnePlus] CPH2653 (Android 16)
            INFO: Renderer: direct3d
            [server] INFO: Using video encoder: 'c2.qti.avc.encoder'
            INFO: Texture: 1080x2376
            """;
        var info = ScrcpyLogParser.Parse(log);
        Assert.Equal("[OnePlus] CPH2653 (Android 16)", info.Device);
        Assert.Equal("c2.qti.avc.encoder", info.VideoEncoder);
        Assert.Equal(1080, info.TextureWidth);
        Assert.Equal(2376, info.TextureHeight);
        Assert.Equal("direct3d", info.Renderer);
    }

    [Theory]
    [InlineData("ERROR: Could not open video encoder: c2.qti.hevc.encoder", StartFailure.Encoder)]
    [InlineData("adb: error: device unauthorized.", StartFailure.Unauthorized)]
    [InlineData("ERROR: no devices/emulators found", StartFailure.DeviceNotFound)]
    [InlineData("ERROR: Could not create virtual display", StartFailure.VirtualDisplay)]
    [InlineData("ERROR: something unexpected", StartFailure.Other)]
    [InlineData("INFO: fine", StartFailure.None)]
    public void ClassifiesStartupFailures(string output, StartFailure expected) => Assert.Equal(expected, ScrcpyLogParser.Classify(output));

    [Fact]
    public void EarlyExitIsReportedOnlyForShortUnrequestedFailures()
    {
        var exit = new ScrcpyExit(1, TimeSpan.FromSeconds(2), false, StartFailure.Unauthorized, "unauthorized");
        Assert.True(exit.EndedEarlyOnItsOwn);
        Assert.False(new ScrcpyExit(1, TimeSpan.FromSeconds(2), true, StartFailure.None, "").EndedEarlyOnItsOwn);
        Assert.False(new ScrcpyExit(1, TimeSpan.FromMinutes(5), false, StartFailure.None, "").EndedEarlyOnItsOwn);
    }
}

public class ScreenOffTests
{
    [Fact]
    public void NormalReadingsAreFine() =>
        Assert.Equal(GuardAction.None, ScreenOffGuard.Evaluate(80, false, 33.0, "none").Action);

    [Theory]
    [InlineData("severe")]
    [InlineData("critical")]
    [InlineData("emergency")]
    [InlineData("shutdown")]
    public void SevereThermalStatesRestoreTheScreen(string state) =>
        Assert.Equal(GuardAction.RestoreScreen, ScreenOffGuard.Evaluate(80, true, 30.0, state).Action);

    [Fact]
    public void HighTemperatureRestoresAndWarmWarns()
    {
        Assert.Equal(GuardAction.RestoreScreen, ScreenOffGuard.Evaluate(80, true, 46.0, "none").Action);
        Assert.Equal(GuardAction.Warn, ScreenOffGuard.Evaluate(80, true, 43.0, "none").Action);
        Assert.Equal(GuardAction.Warn, ScreenOffGuard.Evaluate(80, true, 30.0, "moderate").Action);
    }

    [Fact]
    public void LowBatteryOnlyMattersWhenNotCharging()
    {
        Assert.Equal(GuardAction.RestoreScreen, ScreenOffGuard.Evaluate(8, false, 30.0, "none").Action);
        Assert.Equal(GuardAction.Warn, ScreenOffGuard.Evaluate(20, false, 30.0, "none").Action);
        Assert.Equal(GuardAction.None, ScreenOffGuard.Evaluate(5, true, 30.0, "none").Action);
    }

    [Fact]
    public void MissingReadingsDoNotTriggerAnything() =>
        Assert.Equal(GuardAction.None, ScreenOffGuard.Evaluate(null, null, null, null).Action);

    [Theory]
    [InlineData(34, ScreenOffMethod.RestartWithScrcpyOption)]
    [InlineData(35, ScreenOffMethod.DisplayPowerCommand)]
    [InlineData(36, ScreenOffMethod.DisplayPowerCommand)]
    public void MethodDependsOnAndroidVersion(int sdk, ScreenOffMethod expected) => Assert.Equal(expected, ScreenOffController.MethodFor(sdk));

    [Fact]
    public async Task TurnOffRecordsPendingStateAndRestoreClearsIt()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mrdex-test-" + Guid.NewGuid().ToString("N"));
        var state = Path.Combine(dir, "pending.json");
        try
        {
            var runner = new FakeRunner(_ => FakeRunner.Ok());
            var controller = new ScreenOffController(new AdbClient(runner, "adb.exe"), state);

            Assert.Equal(ScreenOffMethod.DisplayPowerCommand, await controller.TurnOffAsync("R5CT123ABC", 36, CancellationToken.None));
            Assert.Equal("R5CT123ABC", controller.ReadPending()?.Serial);
            Assert.Contains(runner.Calls, c => c.Args.SequenceEqual(new[] { "-s", "R5CT123ABC", "shell", "cmd", "display", "power-off", "0" }));

            await controller.RestoreAsync("R5CT123ABC", 36, CancellationToken.None);
            Assert.Null(controller.ReadPending());
            Assert.Contains(runner.Calls, c => c.Args.SequenceEqual(new[] { "-s", "R5CT123ABC", "shell", "cmd", "display", "power-on", "0" }));
            Assert.Contains(runner.Calls, c => c.Args.Contains("KEYCODE_WAKEUP"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public async Task OlderAndroidUsesTheScrcpyOptionAndSendsNoDisplayCommand()
    {
        var runner = new FakeRunner(_ => FakeRunner.Ok());
        var controller = new ScreenOffController(new AdbClient(runner, "adb.exe"), Path.Combine(Path.GetTempPath(), "mrdex-unused.json"));
        Assert.Equal(ScreenOffMethod.RestartWithScrcpyOption, await controller.TurnOffAsync("R5CT123ABC", 34, CancellationToken.None));
        Assert.Empty(runner.Calls);
    }
}

public class ScrcpyLocatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-scrcpy-" + Guid.NewGuid().ToString("N"));

    public ScrcpyLocatorTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_dir, name), content);

    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));

    private void Install(string scrcpy = "scrcpy-bytes", string adb = "adb-bytes")
    {
        Write("scrcpy.exe", scrcpy);
        Write("adb.exe", adb);
        Write("VERSION", "5.1\n");
        Write(ScrcpyLocator.ManifestName, $"{Hash("scrcpy-bytes")}  scrcpy.exe\n{Hash("adb-bytes")} *adb.exe\n");
    }

    [Fact]
    public void IntactInstallIsVerified()
    {
        Install();
        var install = ScrcpyLocator.Inspect(_dir, isCustom: false);
        Assert.True(install.IsUsable);
        Assert.True(install.IntegrityVerified);
        Assert.Equal("5.1", install.Version);
    }

    [Fact]
    public void ModifiedFileIsRefused()
    {
        Install(scrcpy: "tampered");
        var install = ScrcpyLocator.Inspect(_dir, isCustom: false);
        Assert.False(install.IsUsable);
        Assert.Contains("scrcpy.exe", install.Problem);
    }

    [Fact]
    public void MissingManifestIsRefused()
    {
        Install();
        File.Delete(Path.Combine(_dir, ScrcpyLocator.ManifestName));
        Assert.False(ScrcpyLocator.Inspect(_dir, false).IsUsable);
    }

    [Theory]
    [InlineData("zz  scrcpy.exe")]
    [InlineData("")]
    public void DamagedOrEmptyManifestIsRefused(string manifest)
    {
        Install();
        Write(ScrcpyLocator.ManifestName, manifest);
        Assert.False(ScrcpyLocator.Inspect(_dir, false).IsUsable);
    }

    [Fact]
    public void ManifestCannotPointOutsideTheFolder()
    {
        Install();
        Write(ScrcpyLocator.ManifestName, $"{Hash("x")}  ..\\..\\Windows\\notepad.exe\n");
        Assert.False(ScrcpyLocator.Inspect(_dir, false).IsUsable);
    }

    [Fact]
    public void CustomFolderIsUsableButNotMarkedVerified()
    {
        Write("scrcpy.exe", "custom");
        Write("adb.exe", "custom");
        var install = ScrcpyLocator.Inspect(_dir, isCustom: true);
        Assert.True(install.IsUsable);
        Assert.False(install.IntegrityVerified);
        Assert.True(install.IsCustom);
    }
}
