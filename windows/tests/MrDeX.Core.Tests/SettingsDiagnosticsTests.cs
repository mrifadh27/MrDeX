using System.Text.RegularExpressions;
using MrDeX.Core.Companion;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Scrcpy;
using MrDeX.Core.Settings;
using Xunit;

namespace MrDeX.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-settings-" + Guid.NewGuid().ToString("N"));

    public SettingsTests() => Directory.CreateDirectory(_dir);

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void DefaultsFavorPrivacyAndSafety()
    {
        var settings = new AppSettings();

        Assert.False(settings.ClipboardSync);
        Assert.Equal(ConflictPolicy.Rename, settings.ConflictPolicy); // never overwrites unasked
        Assert.Equal(InputMode.Sdk, settings.Keyboard);
        Assert.Equal(InputMode.Sdk, settings.Mouse);
        Assert.Equal(QualityPreset.Balanced, settings.Preset);
        Assert.Equal(8, settings.LowBatteryRestorePercent);
        Assert.Equal(46.0, settings.TemperatureRestoreC);
        Assert.Null(settings.LastPhoneFingerprint);
    }

    [Fact]
    public void AMissingFileGivesDefaultsWithoutReportingACorruption()
    {
        var result = SettingsStore.Load(SettingsPath);

        Assert.Equal(new AppSettings(), result.Settings);
        Assert.False(result.RecoveredFromCorruptFile);
        Assert.Null(result.CorruptBackupPath);
    }

    [Fact]
    public void SettingsSurviveASaveAndLoadAndEnumsAreStoredByName()
    {
        var settings = new AppSettings
        {
            Theme = ThemeChoice.Dark,
            Preset = QualityPreset.HighQuality,
            Codec = CodecPreference.H265,
            Audio = false,
            ClipboardSync = true,
            Keyboard = InputMode.Uhid,
            Mouse = InputMode.Uhid,
            StayAwakeWhileMirroring = false,
            AlwaysOnTop = true,
            DesktopSize = DesktopSize.Qhd,
            DesktopLayout = DesktopLayout.Workspace,
            DownloadFolder = @"D:\Phone",
            ConflictPolicy = ConflictPolicy.Replace,
            CustomScrcpyFolder = @"C:\Tools\scrcpy",
            MinimizeToTray = false,
            LastPhoneFingerprint = new string('b', 64),
            LowBatteryRestorePercent = 12,
            TemperatureRestoreC = 44.5,
        };

        SettingsStore.Save(SettingsPath, settings);
        var text = File.ReadAllText(SettingsPath);
        var loaded = SettingsStore.Load(SettingsPath);

        Assert.Contains("\"HighQuality\"", text);
        Assert.Contains("\"Dark\"", text);
        Assert.Equal(settings, loaded.Settings);
        Assert.False(loaded.RecoveredFromCorruptFile);
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Fact]
    public void SaveCreatesTheFolder()
    {
        var nested = Path.Combine(_dir, "a", "b", "settings.json");
        SettingsStore.Save(nested, new AppSettings());
        Assert.True(File.Exists(nested));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"Theme\":\"Purple\"}")]
    [InlineData("{\"Preset\":99}")]
    [InlineData("{\"Audio\":\"yes\"}")]
    public void ADamagedFileIsKeptAsABackupAndDefaultsAreUsed(string content)
    {
        File.WriteAllText(SettingsPath, content);

        var result = SettingsStore.Load(SettingsPath);

        Assert.True(result.RecoveredFromCorruptFile);
        Assert.Equal(new AppSettings(), result.Settings);
        Assert.NotNull(result.CorruptBackupPath);
        Assert.Contains(".corrupt-", result.CorruptBackupPath);
        Assert.Equal(content, File.ReadAllText(result.CorruptBackupPath!));
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void OutOfRangeValuesInAHandEditedFileAreClamped()
    {
        File.WriteAllText(SettingsPath, """{"LowBatteryRestorePercent": 1000, "TemperatureRestoreC": 5, "DownloadFolder": "   ", "LastPhoneFingerprint": "abc"}""");

        var settings = SettingsStore.Load(SettingsPath).Settings;

        Assert.Equal(30, settings.LowBatteryRestorePercent);
        Assert.Equal(40.0, settings.TemperatureRestoreC); // a lower limit would turn the screen back on all the time
        Assert.Null(settings.DownloadFolder);
        Assert.Null(settings.LastPhoneFingerprint);
    }

    [Fact]
    public void SafetyLimitsStayInsideSaneBounds()
    {
        var settings = new AppSettings { LowBatteryRestorePercent = 0, TemperatureRestoreC = 200 }.Validated();

        Assert.Equal(3, settings.LowBatteryRestorePercent);
        Assert.Equal(55.0, settings.TemperatureRestoreC);
    }

    [Fact]
    public void AFingerprintIsAcceptedOnlyAsSixtyFourHexCharactersAndStoredLowercase()
    {
        var upper = new string('A', 64);
        Assert.Equal(new string('a', 64), new AppSettings { LastPhoneFingerprint = upper }.Validated().LastPhoneFingerprint);
        Assert.Null(new AppSettings { LastPhoneFingerprint = new string('a', 63) }.Validated().LastPhoneFingerprint);
        Assert.Null(new AppSettings { LastPhoneFingerprint = new string('z', 64) }.Validated().LastPhoneFingerprint);
    }

    [Fact]
    public void UndefinedEnumValuesFallBackToSafeDefaults()
    {
        var settings = new AppSettings
        {
            Theme = (ThemeChoice)42,
            Preset = (QualityPreset)99,
            Codec = (CodecPreference)99,
            Keyboard = (InputMode)99,
            Mouse = (InputMode)99,
            DesktopSize = (DesktopSize)99,
            DesktopLayout = (DesktopLayout)99,
            ConflictPolicy = (ConflictPolicy)99,
        }.Validated();

        Assert.Equal(ThemeChoice.System, settings.Theme);
        Assert.Equal(QualityPreset.Balanced, settings.Preset);
        Assert.Equal(CodecPreference.Auto, settings.Codec);
        Assert.Equal(InputMode.Sdk, settings.Keyboard);
        Assert.Equal(InputMode.Sdk, settings.Mouse);
        Assert.Equal(DesktopSize.FullHd, settings.DesktopSize);
        Assert.Equal(DesktopLayout.AppWindows, settings.DesktopLayout);
        Assert.Equal(ConflictPolicy.Rename, settings.ConflictPolicy);
        Assert.NotNull(Presets.For(settings.Preset)); // and the result can be used without throwing
    }

    [Fact]
    public void SettingsFromANewerVersionWithUnknownEntriesStillLoad()
    {
        File.WriteAllText(SettingsPath, """{"Theme": "Dark", "SomethingFromTheFuture": {"a": 1}}""");

        var result = SettingsStore.Load(SettingsPath);

        Assert.Equal(ThemeChoice.Dark, result.Settings.Theme);
        Assert.False(result.RecoveredFromCorruptFile);
    }

    [Fact]
    public void DesktopSizeMapsToTheMatchingDisplayMode()
    {
        Assert.Equal(DesktopDisplayMode.Hd, new AppSettings { DesktopSize = DesktopSize.Hd }.DesktopMode);
        Assert.Equal(DesktopDisplayMode.FullHd, new AppSettings { DesktopSize = DesktopSize.FullHd }.DesktopMode);
        Assert.Equal(DesktopDisplayMode.Qhd, new AppSettings { DesktopSize = DesktopSize.Qhd }.DesktopMode);
    }

    [Fact]
    public void TheDownloadFolderDefaultsToADedicatedFolderAndHonorsTheChoice()
    {
        Assert.EndsWith(Path.Combine("Downloads", "MrDeX"), new AppSettings().EffectiveDownloadFolder);
        Assert.Equal(@"D:\Phone", new AppSettings { DownloadFolder = @"D:\Phone" }.EffectiveDownloadFolder);
    }

    // ------------------------------------------------------------------ paths

    [Fact]
    public void WithoutThePortableMarkerDataLivesInTheUserProfile()
    {
        var program = Path.Combine(_dir, "program");
        Directory.CreateDirectory(program);

        var paths = AppPaths.Resolve(program, localAppData: Path.Combine(_dir, "local"));

        Assert.False(paths.IsPortable);
        Assert.Equal(Path.Combine(_dir, "local", "MrDeX"), paths.DataDirectory);
        Assert.Equal(Path.Combine(paths.DataDirectory, "settings.json"), paths.SettingsFile);
        Assert.Equal(Path.Combine(paths.DataDirectory, "identity.bin"), paths.IdentityFile);
        Assert.Equal(Path.Combine(paths.DataDirectory, "trusted-phones.json"), paths.TrustFile);
        Assert.Equal(Path.Combine(paths.DataDirectory, "screen-off-pending.json"), paths.ScreenOffStateFile);
    }

    [Fact]
    public void ThePortableMarkerKeepsEverythingBesideTheProgram()
    {
        var program = Path.Combine(_dir, "portable");
        Directory.CreateDirectory(program);
        File.WriteAllText(Path.Combine(program, "portable.flag"), "");

        var paths = AppPaths.Resolve(program, localAppData: Path.Combine(_dir, "local"));

        Assert.True(paths.IsPortable);
        Assert.Equal(Path.Combine(program, "data"), paths.DataDirectory);
        paths.EnsureDirectories();
        Assert.True(Directory.Exists(paths.LogDirectory));
        Assert.False(Directory.Exists(Path.Combine(_dir, "local"))); // nothing was written to the user profile
    }
}

public class LogSanitizerTests
{
    [Fact]
    public void TheLastIpv4NumberIsHiddenButThePortIsKept() =>
        Assert.Equal("connected to 192.168.1.x:5555", LogSanitizer.Sanitize("connected to 192.168.1.20:5555"));

    [Theory]
    [InlineData("device 0123456789ABCDEF ready", "device 01234567... ready")]
    [InlineData("pin 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "pin 01234567...")]
    public void LongIdentifiersAreShortened(string input, string expected) => Assert.Equal(expected, LogSanitizer.Sanitize(input));

    [Fact]
    public void ShortHexAndVersionsAreLeftAlone() =>
        Assert.Equal("scrcpy 5.1 code 0xDEADBEEF abc123", LogSanitizer.Sanitize("scrcpy 5.1 code 0xDEADBEEF abc123"));

    [Theory]
    [InlineData(@"open C:\Users\Alice\Documents\a.txt failed", @"open %USERPROFILE%\Documents\a.txt failed")]
    [InlineData(@"open C:\Users\Alice Smith\Documents\a.txt: denied", @"open %USERPROFILE%\Documents\a.txt: denied")]
    [InlineData(@"d:\users\BOB\x", @"%USERPROFILE%\x")]
    public void TheWindowsUserNameIsHidden(string input, string expected) => Assert.Equal(expected, LogSanitizer.Sanitize(input));

    [Fact]
    public void ControlCharactersCannotForgeLogLines() =>
        Assert.Equal("a  b  c", LogSanitizer.Sanitize("a\r\nb\u0000\u001bc"));

    [Fact]
    public void VeryLongLinesAreCut()
    {
        var sanitized = LogSanitizer.Sanitize(new string('x', 2_000));
        Assert.Equal(503, sanitized.Length);
        Assert.EndsWith("...", sanitized);
    }
}

public sealed class DiagnosticsLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-log-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void LinesAreTimestampedAndSanitized()
    {
        var log = new DiagnosticsLog();
        log.Info("connect 192.168.1.20");
        log.Warn("slow");
        log.Error("failed");

        Assert.Equal(3, log.Lines.Count);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} INFO connect 192\.168\.1\.x$", log.Lines[0]);
        Assert.EndsWith(" WARN slow", log.Lines[1]);
        Assert.EndsWith(" ERROR failed", log.Lines[2]);
        Assert.Equal(string.Join(Environment.NewLine, log.Lines), log.AsText());
    }

    [Fact]
    public void OnlyTheNewestFiveHundredLinesAreKept()
    {
        var log = new DiagnosticsLog();
        for (var i = 0; i < 600; i++)
        {
            log.Info($"line {i}");
        }

        Assert.Equal(500, log.Lines.Count);
        Assert.EndsWith("line 100", log.Lines[0]);
        Assert.EndsWith("line 599", log.Lines[^1]);
    }

    [Fact]
    public void ListenersAreToldAboutNewLines()
    {
        var log = new DiagnosticsLog();
        var seen = new List<string>();
        log.LineAdded += seen.Add;

        log.Info("hello");

        Assert.EndsWith(" INFO hello", Assert.Single(seen));
    }

    [Fact]
    public void LinesAreAppendedToTheLogFile()
    {
        var log = new DiagnosticsLog(_dir);
        log.Info("first");
        log.Info("second");

        var text = File.ReadAllText(Path.Combine(_dir, "mrdex.log"));
        Assert.Contains(" INFO first", text);
        Assert.Contains(" INFO second", text);
    }

    [Fact]
    public void ABigLogFileIsRotated()
    {
        Directory.CreateDirectory(_dir);
        var current = Path.Combine(_dir, "mrdex.log");
        File.WriteAllBytes(current, new byte[1_000_001]);

        new DiagnosticsLog(_dir).Warn("after rotation");

        Assert.Equal(1_000_001, new FileInfo(current + ".1").Length);
        var fresh = File.ReadAllText(current);
        Assert.Contains(" WARN after rotation", fresh);
        Assert.True(fresh.Length < 200);
    }

    [Fact]
    public void AFailingLogFileNeverBreaksTheApp()
    {
        File.WriteAllText(_dir, "this is a file, not a folder"); // the "folder" cannot be created
        var log = new DiagnosticsLog(_dir);

        log.Error("still works");

        Assert.EndsWith(" ERROR still works", Assert.Single(log.Lines));
        File.Delete(_dir);
    }
}

public class TroubleshooterTests
{
    [Theory]
    [InlineData("adb.exe: device unauthorized.\nPlease check the confirmation dialog on your device.", "unauthorized")]
    [InlineData("adb: error: no devices/emulators found", "no-device")]
    [InlineData("error: device offline", "offline")]
    [InlineData("error: more than one device/emulator", "multiple")]
    [InlineData("* daemon not running; starting now at tcp:5037\nadb: cannot connect to daemon at tcp:5037", "adb-daemon")]
    [InlineData("failed to connect to '192.168.1.5:5555': Connection refused", "wireless-refused")]
    [InlineData("cannot connect to 192.168.1.5:5555: No connection could be made because the target machine actively refused it. (10061)", "wireless-refused")]
    [InlineData("Failed to authenticate to 192.168.1.5:41234", "pairing-failed")]
    [InlineData("ERROR: Could not open video encoder: c2.qti.hevc.encoder", "encoder")]
    [InlineData("ERROR: Could not create virtual display", "virtual-display")]
    [InlineData("adb: error: failed to get feature set: error: insufficient permissions for device", "no-permissions")]
    [InlineData("rpc error rate_limited", "rate-limited")]
    [InlineData("untrusted: this computer is not paired", "untrusted")]
    public void CommonFailuresGetOneMatchingHintWithAdvice(string output, string expectedId)
    {
        var hint = Assert.Single(Troubleshooter.Diagnose(output));

        Assert.Equal(expectedId, hint.Id);
        Assert.False(string.IsNullOrWhiteSpace(hint.Title));
        Assert.True(hint.Advice.Length > 30);
    }

    [Fact]
    public void UnknownOutputGivesNoHint() => Assert.Empty(Troubleshooter.Diagnose("everything is fine"));

    [Fact]
    public void SeveralProblemsGiveSeveralHints()
    {
        var ids = Troubleshooter.Diagnose("adb server version (41) doesn't match this client (40); killing...\nerror: device offline").Select(h => h.Id).ToList();

        Assert.Contains("adb-version", ids);
        Assert.Contains("offline", ids);
    }

    [Fact]
    public void AWeakerOfflineHintYieldsToAMoreSpecificOne()
    {
        var ids = Troubleshooter.Diagnose("no devices/emulators found (the phone looks offline)").Select(h => h.Id).ToList();

        Assert.Contains("no-device", ids);
        Assert.DoesNotContain("offline", ids);
    }

    [Fact]
    public void ADaemonProblemIsNotMistakenForAWirelessOne()
    {
        var ids = Troubleshooter.Diagnose("adb: cannot connect to daemon").Select(h => h.Id).ToList();

        Expect.Sequence(["adb-daemon"], ids);
    }

    [Fact]
    public void AdviceNeverTellsPeopleToRootTheirPhoneOrSwitchOffSecurity()
    {
        var all = new[]
        {
            "unauthorized", "device offline", "no permissions", "no devices found", "more than one device",
            "adb server version", "cannot connect to daemon", "connection refused", "failed to authenticate",
            "could not open video encoder", "virtual display", "secure window", "untrusted", "permission_denied", "rate_limited",
        };

        var unsafeAdvice = new Regex(@"\broot(ing)?\b|disable (the )?(antivirus|defender|security)|\bcrack\b|\bjailbreak\b", RegexOptions.IgnoreCase);
        var hints = all.SelectMany(output => Troubleshooter.Diagnose(output)).ToList();

        Assert.NotEmpty(hints);
        foreach (var hint in hints)
        {
            Assert.False(unsafeAdvice.IsMatch(hint.Advice), hint.Advice);
        }
    }
}
