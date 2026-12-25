using System.Globalization;
using System.Security.Authentication;
using MrDeX.Core.Adb;
using MrDeX.Core.Common;
using MrDeX.Core.Companion;
using MrDeX.Core.Library;
using MrDeX.Core.Protocol;
using MrDeX.Core.Session;
using Xunit;

namespace MrDeX.Core.Tests;

public sealed class AppLibraryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-library-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "library.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // temp folder: best effort
        }
    }

    [Fact]
    public void StartsEmpty()
    {
        var library = new AppLibrary(FilePath);
        Assert.Empty(library.Favorites);
        Assert.Empty(library.Pinned);
        Assert.Empty(library.Recent);
        Assert.Null(library.WallpaperPath);
        Assert.False(library.LoadedFromCorruptFile);
    }

    [Fact]
    public void FavoritesAndPinsAreSavedAndReloaded()
    {
        var library = new AppLibrary(FilePath);
        library.SetFavorite("com.example.maps", true);
        library.SetFavorite("com.example.maps", true); // no duplicate
        Assert.True(library.SetPinned("com.example.notes", true));
        library.SetWallpaper(@"C:\Pictures\wall.jpg");
        library.AddRecent("com.example.chat");

        var reloaded = new AppLibrary(FilePath);
        Expect.Sequence(["com.example.maps"], reloaded.Favorites);
        Expect.Sequence(["com.example.notes"], reloaded.Pinned);
        Expect.Sequence(["com.example.chat"], reloaded.Recent);
        Assert.Equal(@"C:\Pictures\wall.jpg", reloaded.WallpaperPath);
        Assert.True(reloaded.IsFavorite("com.example.maps"));
        Assert.False(reloaded.IsPinned("com.example.maps"));

        reloaded.SetFavorite("com.example.maps", false);
        Assert.Empty(new AppLibrary(FilePath).Favorites);
    }

    [Fact]
    public void RecentAppsAreMostRecentFirstWithoutDuplicatesAndCapped()
    {
        var library = new AppLibrary(FilePath);
        for (var i = 0; i < AppLibrary.MaxRecent + 5; i++)
        {
            library.AddRecent($"com.example.app{i}");
        }

        Assert.Equal(AppLibrary.MaxRecent, library.Recent.Count);
        Assert.Equal($"com.example.app{AppLibrary.MaxRecent + 4}", library.Recent[0]);

        library.AddRecent($"com.example.app{AppLibrary.MaxRecent}"); // already in the list: moves to the front
        Assert.Equal($"com.example.app{AppLibrary.MaxRecent}", library.Recent[0]);
        Assert.Equal(AppLibrary.MaxRecent, library.Recent.Count);
        Assert.Equal(library.Recent.Count, library.Recent.Distinct().Count());
    }

    [Fact]
    public void TheTaskbarHasALimit()
    {
        var library = new AppLibrary(FilePath);
        for (var i = 0; i < AppLibrary.MaxPinned; i++)
        {
            Assert.True(library.SetPinned($"com.example.app{i}", true));
        }

        Assert.False(library.SetPinned("com.example.extra", true));
        Assert.DoesNotContain("com.example.extra", library.Pinned);
        Assert.True(library.SetPinned("com.example.app0", true)); // already pinned: still fine
        Assert.True(library.SetPinned("com.example.app0", false));
        Assert.True(library.SetPinned("com.example.extra", true)); // room again
    }

    [Fact]
    public void InvalidPackageNamesAreIgnored()
    {
        var library = new AppLibrary(FilePath);
        library.SetFavorite("not a package; rm -rf /", true);
        library.SetFavorite("com.x\n", true);
        library.AddRecent("");
        Assert.False(library.SetPinned("bad name", true));
        Assert.Empty(library.Favorites);
        Assert.Empty(library.Pinned);
        Assert.Empty(library.Recent);
    }

    [Fact]
    public void ForgetRemovesAnAppEverywhere()
    {
        var library = new AppLibrary(FilePath);
        library.SetFavorite("com.example.one", true);
        library.SetPinned("com.example.one", true);
        library.AddRecent("com.example.one");
        library.AddRecent("com.example.two");

        library.Forget("com.example.one");

        Assert.Empty(library.Favorites);
        Assert.Empty(library.Pinned);
        Expect.Sequence(["com.example.two"], library.Recent);
    }

    [Fact]
    public void ChangedIsRaisedForEveryChange()
    {
        var library = new AppLibrary(FilePath);
        var count = 0;
        library.Changed += () => count++;
        library.SetFavorite("com.example.one", true);
        library.AddRecent("com.example.one");
        library.SetWallpaper(null);
        Assert.Equal(3, count);
    }

    [Fact]
    public void ACorruptFileIsSetAsideAndTheLibraryStartsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ this is not json");

        var library = new AppLibrary(FilePath);

        Assert.True(library.LoadedFromCorruptFile);
        Assert.Empty(library.Favorites);
        Assert.Single(Directory.GetFiles(_dir, "library.json.corrupt-*"));
        library.SetFavorite("com.example.one", true); // and it works again
        Expect.Sequence(["com.example.one"], new AppLibrary(FilePath).Favorites);
    }

    [Fact]
    public void AHandEditedFileIsCleaned()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """
            { "Favorites": ["com.example.one", null, "bad name!", "com.example.one", "com.example.two"], "Pinned": null, "Recent": ["x\n"], "WallpaperPath": "  " }
            """);

        var library = new AppLibrary(FilePath);

        Assert.False(library.LoadedFromCorruptFile);
        Expect.Sequence(["com.example.one", "com.example.two"], library.Favorites);
        Assert.Empty(library.Pinned);
        Assert.Empty(library.Recent);
        Assert.Null(library.WallpaperPath);
    }
}

public class AppCatalogFilterTests
{
    private static readonly AppEntry[] Apps =
    [
        new("com.example.maps", "Maps", "1.0", 1, "maps", false),
        new("com.example.chess", "Chess Game", "1", 1, "game", false),
        new("com.android.settings", "Settings", "14", 34, "", true),
        new("com.example.notes", "notes", "1", 1, "productivity", false),
    ];

    private static string[] Labels(IEnumerable<AppEntry> apps) => apps.Select(a => a.Label).ToArray();

    [Fact]
    public void SortsByNameIgnoringCaseAndHidesSystemAppsByDefault()
    {
        Expect.Sequence(["Chess Game", "Maps", "notes"], Labels(AppCatalogFilter.Apply(Apps, null, null, includeSystem: false)));
        Expect.Sequence(["Chess Game", "Maps", "notes", "Settings"], Labels(AppCatalogFilter.Apply(Apps, "", "all", includeSystem: true)));
    }

    [Fact]
    public void EverySearchWordMustMatchTheNameOrThePackage()
    {
        Expect.Sequence(["Chess Game"], Labels(AppCatalogFilter.Apply(Apps, "chess game", null, false)));
        Expect.Sequence(["Maps"], Labels(AppCatalogFilter.Apply(Apps, "EXAMPLE maps", null, false))); // package word + name word
        Assert.Empty(AppCatalogFilter.Apply(Apps, "chess maps", null, false));
        Assert.Empty(AppCatalogFilter.Apply(Apps, "zzz", null, false));
    }

    [Fact]
    public void FiltersByCategory()
    {
        Expect.Sequence(["Chess Game"], Labels(AppCatalogFilter.Apply(Apps, null, "game", false)));
        Expect.Sequence(["Settings"], Labels(AppCatalogFilter.Apply(Apps, null, "other", true)));
        Assert.Empty(AppCatalogFilter.Apply(Apps, null, "other", false));
    }

    [Fact]
    public void UnknownCategoriesBecomeOther()
    {
        Assert.Equal("game", AppCatalogFilter.Normalize(" Game "));
        Assert.Equal("other", AppCatalogFilter.Normalize("weird"));
        Assert.Equal("other", AppCatalogFilter.Normalize(null));
        Assert.Equal("Maps and navigation", AppCatalogFilter.CategoryName("maps"));
        Assert.Equal("All apps", AppCatalogFilter.CategoryName("all"));
        Assert.Equal("Other", AppCatalogFilter.CategoryName("nonsense"));
    }

    [Fact]
    public void ListsOnlyCategoriesThatOccurWithOtherLast()
    {
        Expect.Sequence(["game", "maps", "productivity", "other"], AppCatalogFilter.CategoryIds(Apps));
    }
}

public class SpeedMeterTests
{
    [Fact]
    public void IsZeroUntilThereIsEnoughData()
    {
        long now = 0;
        var meter = new SpeedMeter(() => now);
        Assert.Equal(0, meter.BytesPerSecond);

        meter.Report(0);
        now = 100;
        meter.Report(1000);
        Assert.Equal(0, meter.BytesPerSecond); // less than a quarter second of data
        Assert.Null(meter.Estimate(5000));
    }

    [Fact]
    public void MeasuresBytesPerSecondAndEstimatesTheTimeLeft()
    {
        long now = 0;
        var meter = new SpeedMeter(() => now);
        meter.Report(0);
        now = 1000;
        meter.Report(10_000);

        Assert.Equal(10_000, meter.BytesPerSecond, 1);
        Assert.Equal(5.0, meter.Estimate(50_000)!.Value.TotalSeconds, 3);
        Assert.Equal(TimeSpan.Zero, meter.Estimate(0));
    }

    [Fact]
    public void FollowsASpeedChangeOnceTheWindowHasPassed()
    {
        long now = 0;
        var meter = new SpeedMeter(() => now, windowMs: 4000);
        long bytes = 0;
        for (var t = 0; t <= 10_000; t += 1000) // 1000 bytes per second
        {
            now = t;
            bytes = t;
            meter.Report(bytes);
        }

        Assert.Equal(1000, meter.BytesPerSecond, 1);

        for (var t = 11_000; t <= 15_000; t += 1000) // then 2000 bytes per second
        {
            now = t;
            bytes += 2000;
            meter.Report(bytes);
        }

        Assert.Equal(2000, meter.BytesPerSecond, 1);
    }

    [Fact]
    public void AStalledTransferHasNoEstimate()
    {
        long now = 0;
        var meter = new SpeedMeter(() => now);
        meter.Report(500);
        now = 2000;
        meter.Report(500);

        Assert.Equal(0, meter.BytesPerSecond);
        Assert.Null(meter.Estimate(1000));
    }
}

public class FormatTests
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(10_240L, "10 KB")]
    [InlineData(13_107_200L, "12.5 MB")]
    [InlineData(157_286_400L, "150 MB")]
    [InlineData(-5L, "0 B")]
    public void FormatsSizes(long bytes, string expected) => Assert.Equal(expected, Format.Size(bytes, Invariant));

    [Fact]
    public void FormatsRates()
    {
        Assert.Equal("1.5 KB/s", Format.Rate(1536, Invariant));
        Assert.Equal("0 B/s", Format.Rate(-5, Invariant));
    }

    [Theory]
    [InlineData(0.0, "0 s")]
    [InlineData(0.2, "1 s")]
    [InlineData(59.0, "59 s")]
    [InlineData(60.0, "1 min 0 s")]
    [InlineData(125.0, "2 min 5 s")]
    [InlineData(3600.0, "1 h 0 min")]
    [InlineData(3780.0, "1 h 3 min")]
    public void FormatsDurations(double seconds, string expected) => Assert.Equal(expected, Format.Duration(TimeSpan.FromSeconds(seconds)));
}

public class ErrorTextTests
{
    [Fact]
    public void ExplainsPhoneErrorCodes()
    {
        Assert.Contains("no longer on the phone", ErrorText.Describe(new RpcException("not_found", "Not found")));
        Assert.Contains("out of storage", ErrorText.Describe(new RpcException("no_space", "x")));
        Assert.Contains("checksum", ErrorText.Describe(new RpcException("hash_mismatch", "x")));
        Assert.Contains("no longer paired", ErrorText.Describe(new RpcException("untrusted", "x")));
        Assert.Contains("Pairing is not open", ErrorText.Describe(new RpcException("pairing_closed", "x")));
        Assert.Contains("busy", ErrorText.Describe(new RpcException("rate_limited", "x")));
        Assert.Contains("Update it", ErrorText.Describe(new RpcException("unsupported_op", "x")));
    }

    [Fact]
    public void KeepsTheSpecificPermissionMessageFromThePhone()
    {
        Assert.Equal(
            "Allow Photos access in the MrDeX app first",
            ErrorText.Describe(new RpcException("permission_denied", "Allow Photos access in the MrDeX app first")));
        Assert.Contains("permissions", ErrorText.Describe(new RpcException("permission_denied", "")));
    }

    [Fact]
    public void UnknownCodesShowThePhonesMessage()
    {
        Assert.Equal("The phone reported an error: boom", ErrorText.Describe(new RpcException("something_new", "boom")));
        Assert.Equal("The phone reported an error.", ErrorText.Describe(new RpcException("something_new", "")));
    }

    [Fact]
    public void ExplainsLocalProblems()
    {
        var path = Path.Combine("folder", "b.txt");
        Assert.Contains("b.txt", ErrorText.Describe(new FileNotFoundException("x", path)));
        Assert.Contains("denied", ErrorText.Describe(new UnauthorizedAccessException()));
        Assert.Contains("out of disk space", ErrorText.Describe(new IOException("disk", unchecked((int)0x80070070)))); // ERROR_DISK_FULL
        Assert.Contains("out of disk space", ErrorText.Describe(new IOException("disk", unchecked((int)0x80070027)))); // ERROR_HANDLE_DISK_FULL
        Assert.Equal("The file is in use.", ErrorText.Describe(new IOException("The file is in use.")));
    }

    [Fact]
    public void ExplainsConnectionProblemsWithoutTechnicalDetail()
    {
        Assert.Contains("connection to the phone was lost", ErrorText.Describe(new ConnectionLostException("socket closed")));
        Assert.Contains("did not answer", ErrorText.Describe(new TimeoutException()));
        Assert.Contains("different phone", ErrorText.Describe(new CertificateMismatchException(new string('a', 64), new AuthenticationException())));
        Assert.Contains("secure connection", ErrorText.Describe(new AuthenticationException("The remote certificate is invalid")));
        Assert.Equal("Cancelled.", ErrorText.Describe(new OperationCanceledException()));
        Assert.Equal(new NotPairedException().Message, ErrorText.Describe(new NotPairedException()));
        Assert.Contains("Pair it again", ErrorText.Describe(new PairingRevokedException("Fake Phone")));
    }

    [Fact]
    public void AnythingElseShowsOnlyItsMessage()
    {
        Assert.Equal("plain message", ErrorText.Describe(new InvalidOperationException("plain message")));
    }
}

public class WirelessPairingTokenTests
{
    [Fact]
    public void TokensHaveAnAdbCompatibleNameAndSixDigitPassword()
    {
        var token = WirelessPairingToken.New();
        Assert.Matches(@"^mrdex-[0-9a-f]{8}\z", token.Name);
        Assert.Matches(@"^\d{6}\z", token.Password);
        Assert.True(AdbClient.IsValidPairingCode(token.Password));
    }

    [Fact]
    public void TheQrPayloadUsesTheWifiAdbFormat()
    {
        var token = new WirelessPairingToken("mrdex-0a1b2c3d", "042917");
        Assert.Equal("WIFI:T:ADB;S:mrdex-0a1b2c3d;P:042917;;", token.QrPayload);
    }

    [Fact]
    public void EveryTokenIsDifferent()
    {
        Assert.True(Enumerable.Range(0, 20).Select(_ => WirelessPairingToken.New().Name).Distinct().Count() > 1);
    }

    [Fact]
    public void FindsOnlyThePairingServiceWithTheTokensName()
    {
        var token = new WirelessPairingToken("mrdex-0a1b2c3d", "042917");
        var services = new[]
        {
            new MdnsService("mrdex-0a1b2c3d", "_adb-tls-connect._tcp", "192.168.1.5", 37453), // same name but not the pairing service
            new MdnsService("studio-ffff", "_adb-tls-pairing._tcp", "192.168.1.9", 40000), // somebody else's pairing
            new MdnsService("mrdex-0a1b2c3d", "_adb-tls-pairing._tcp", "192.168.1.5", 41234),
        };

        var found = token.FindPairingService(services);

        Assert.NotNull(found);
        Assert.Equal("192.168.1.5:41234", found.HostPort);
        Assert.Null(token.FindPairingService(services.Take(2)));
        Assert.Null(token.FindPairingService([]));
    }
}

public sealed class FolderMappingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mrdex-tree-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // temp folder: best effort
        }
    }

    [Fact]
    public void MapsPhonePathsBelowTheLocalFolder()
    {
        var root = Path.Combine(_dir, "Photos");
        Assert.Equal(Path.Combine(root, "2024", "a.jpg"), RemoteTree.ToLocalPath(root, "2024/a.jpg"));
        Assert.Equal(root, RemoteTree.ToLocalPath(root, ""));
    }

    [Fact]
    public void NeverLeavesTheLocalFolderWhateverThePhoneSends()
    {
        var root = Path.GetFullPath(Path.Combine(_dir, "Photos"));
        foreach (var hostile in new[] { "a/../b", "../../evil.txt", "..\\..\\evil.txt", "CON/x:y.txt", "C:/Windows/system.ini", "/etc/passwd", "a/./b" })
        {
            var mapped = Path.GetFullPath(RemoteTree.ToLocalPath(root, hostile));
            Assert.StartsWith(root + Path.DirectorySeparatorChar, mapped, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(Path.Combine(root, "a", "_", "b"), RemoteTree.ToLocalPath(root, "a/../b"));
        Assert.Equal(Path.Combine(root, "_CON", "x_y.txt"), RemoteTree.ToLocalPath(root, "CON/x:y.txt"));
    }

    [Fact]
    public void ListsLocalFilesAndFoldersParentsFirst()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub", "deep"));
        Directory.CreateDirectory(Path.Combine(_dir, "empty"));
        File.WriteAllBytes(Path.Combine(_dir, "a.txt"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "sub", "b.txt"), new byte[20]);
        File.WriteAllBytes(Path.Combine(_dir, "sub", "deep", "c.txt"), new byte[30]);

        var tree = LocalTree.Enumerate(_dir);

        Expect.Sequence(["a.txt", "sub/b.txt", "sub/deep/c.txt"], tree.Files.Select(f => f.RelativePath));
        Assert.Equal(new long[] { 10, 20, 30 }, tree.Files.Select(f => f.Size).ToArray());
        Expect.Sequence(["empty", "sub", "sub/deep"], tree.Directories);
        Assert.False(tree.Truncated);
        Assert.All(tree.Files, f => Assert.True(File.Exists(f.FullPath)));
    }

    [Fact]
    public void StopsAtTheFileLimit()
    {
        Directory.CreateDirectory(_dir);
        for (var i = 0; i < 5; i++)
        {
            File.WriteAllText(Path.Combine(_dir, $"f{i}.txt"), "x");
        }

        var tree = LocalTree.Enumerate(_dir, maxFiles: 2);

        Assert.Equal(2, tree.Files.Count);
        Assert.True(tree.Truncated);
    }

    [Fact]
    public void AMissingFolderListsNothing()
    {
        var tree = LocalTree.Enumerate(Path.Combine(_dir, "does-not-exist"));
        Assert.Empty(tree.Files);
        Assert.Empty(tree.Directories);
    }
}
