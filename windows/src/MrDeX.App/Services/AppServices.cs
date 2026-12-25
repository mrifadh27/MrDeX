using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using MrDeX.App.Infrastructure;
using MrDeX.Core.Adb;
using MrDeX.Core.Companion;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Library;
using MrDeX.Core.Scrcpy;
using MrDeX.Core.Security;
using MrDeX.Core.Session;
using MrDeX.Core.Settings;

namespace MrDeX.App.Services;

/// <summary>
/// Everything the pages share, created once at start-up. Nothing here talks to the internet: it works with the local adb server,
/// the scrcpy window processes and the phone's companion app.
/// </summary>
public sealed class AppServices
{
    private readonly object _settingsGate = new();

    private AppServices(AppPaths paths, AppSettings settings, bool settingsRecovered, ScrcpyInstall scrcpy, CertificateIdentity? identity, string? identityProblem)
    {
        Paths = paths;
        Settings = settings;
        SettingsRecovered = settingsRecovered;
        Scrcpy = scrcpy;
        Identity = identity;
        IdentityProblem = identityProblem;

        Log = new DiagnosticsLog(paths.LogDirectory);
        Notifier = new Notifier();
        Runner = new ProcessRunner();
        UsesBundledAdb = scrcpy.IsUsable;
        Adb = new AdbClient(Runner, scrcpy.IsUsable ? scrcpy.AdbExe : "adb");
        ScrcpyTools = new ScrcpyTools(Runner, scrcpy);
        Trust = new TrustStore(paths.TrustFile);
        Library = new AppLibrary(Path.Combine(paths.DataDirectory, "app-library.json"));
        ScreenOff = new ScreenOffController(Adb, paths.ScreenOffStateFile);
        Monitor = new DeviceMonitor(Adb);

        Connector = identity is null
            ? null
            : new PhoneConnector(Adb, identity, Trust, Environment.MachineName, Version);
        Session = new PhoneSession(Adb, Connector, Trust, Log, fingerprint => UpdateSettings(st => st with { LastPhoneFingerprint = fingerprint }));
        Icons = new AppIconCache(Session);
        Catalog = new AppCatalog(Session);
        Transfers = new TransferQueue(
            ct => Session.GetClientAsync(ct),
            maxParallel: 2,
            uiContext: new DispatcherSynchronizationContext(Application.Current.Dispatcher));
        Mirror = new MirrorController(this);
        Desktop = new DesktopController(this);

        Session.PhoneGone += _ => Mirror.OnPhoneGone();
        Session.PhoneReady += serial => _ = Mirror.RecoverPendingAsync(serial);
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PhoneSession.Serial))
            {
                Catalog.Clear(); // another phone: its apps and icons are different
                Icons.Clear();
            }
        };
        Transfers.ActivityChanged += () => Ui.Post(() => ActivityChanged?.Invoke());
        Mirror.PropertyChanged += (_, _) => Ui.Post(() => ActivityChanged?.Invoke());
        Desktop.PropertyChanged += (_, _) => Ui.Post(() => ActivityChanged?.Invoke());
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PhoneSession.Connection))
            {
                Ui.Post(() => ActivityChanged?.Invoke());
            }
        };
    }

    public AppPaths Paths { get; }

    public AppSettings Settings { get; private set; }

    public bool SettingsRecovered { get; }

    public ScrcpyInstall Scrcpy { get; }

    public bool UsesBundledAdb { get; }

    public CertificateIdentity? Identity { get; private set; }

    public string? IdentityProblem { get; }

    public DiagnosticsLog Log { get; }

    public Notifier Notifier { get; }

    public IProcessRunner Runner { get; }

    public AdbClient Adb { get; }

    public ScrcpyTools ScrcpyTools { get; }

    public TrustStore Trust { get; }

    public AppLibrary Library { get; }

    public ScreenOffController ScreenOff { get; }

    public DeviceMonitor Monitor { get; }

    public PhoneConnector? Connector { get; }

    public PhoneSession Session { get; }

    public AppIconCache Icons { get; }

    public AppCatalog Catalog { get; }

    public TransferQueue Transfers { get; }

    public MirrorController Mirror { get; }

    public DesktopController Desktop { get; }

    public static string Version
    {
        get
        {
            var informational = typeof(AppServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return (informational ?? "1.0.0").Split('+')[0];
        }
    }

    /// <summary>Raised (on the UI thread) when something started or stopped: mirroring, desktop, transfers or the phone connection.</summary>
    public event Action? ActivityChanged;

    public event Action? SettingsChanged;

    /// <param name="confirmIdentityReset">Asked when the identity file cannot be read; returns whether to create a new one.</param>
    public static AppServices Create(Func<string, bool> confirmIdentityReset)
    {
        var baseDirectory = AppContext.BaseDirectory;
        var paths = AppPaths.Resolve(baseDirectory);
        paths.EnsureDirectories();
        var loaded = SettingsStore.Load(paths.SettingsFile);
        var scrcpy = ScrcpyLocator.Locate(baseDirectory, loaded.Settings.CustomScrcpyFolder);

        CertificateIdentity? identity = null;
        string? problem = null;
        var protector = new DpapiProtector();
        try
        {
            identity = CertificateIdentity.LoadOrCreate(paths.IdentityFile, protector);
        }
        catch (IdentityUnavailableException e)
        {
            problem = e.Message;
            if (confirmIdentityReset(e.Message))
            {
                identity = CertificateIdentity.Reset(paths.IdentityFile, protector);
                problem = null;
            }
        }

        return new AppServices(paths, loaded.Settings, loaded.RecoveredFromCorruptFile, scrcpy, identity, problem);
    }

    public void Start()
    {
        Log.Info($"MrDeX {Version} started{(Paths.IsPortable ? " in portable mode" : "")}.");
        if (SettingsRecovered)
        {
            Notifier.Show("The settings file was damaged, so defaults are used. The damaged file was kept next to it.", isError: false);
        }

        if (!Scrcpy.IsUsable)
        {
            Log.Warn($"scrcpy is not usable: {Scrcpy.Problem}");
        }
        else if (!Scrcpy.IntegrityVerified && !Scrcpy.IsCustom)
        {
            Log.Warn("The bundled scrcpy could not be verified.");
        }

        Session.Attach(Monitor);
    }

    public void UpdateSettings(Func<AppSettings, AppSettings> change)
    {
        lock (_settingsGate)
        {
            Settings = change(Settings).Validated();
            try
            {
                SettingsStore.Save(Paths.SettingsFile, Settings);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error($"The settings could not be saved: {e.Message}");
                Ui.Post(() => Notifier.Show("The settings could not be saved. Check that the folder is writable.", isError: true));
            }
        }

        Ui.Post(() => SettingsChanged?.Invoke());
    }

    /// <summary>
    /// The one-click stop: cancels transfers, closes every mirroring and desktop window, and closes the companion session (the phone's
    /// owner sees it end). Used by the "End all sessions" button, the tray menu and on exit.
    /// </summary>
    public async Task EndAllSessionsAsync(bool quiet = false)
    {
        Transfers.CancelAll();
        await Desktop.StopAsync();
        await Mirror.StopAsync();
        await Session.DisconnectCompanionAsync(userRequested: true);
        if (!quiet)
        {
            Notifier.Show("All sessions ended. Nothing is mirrored, transferred or connected to the phone's MrDeX app.");
        }

        Log.Info("All sessions ended.");
    }

    public async Task ShutdownAsync()
    {
        try
        {
            await EndAllSessionsAsync(quiet: true);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Win32Exception or AdbException or OperationCanceledException)
        {
            Log.Warn($"Shutdown cleanup: {e.Message}");
        }

        await Monitor.DisposeAsync();
        Identity?.Dispose();
    }

    /// <summary>Shown on Home and in the tray tooltip: what is running right now.</summary>
    public string ActivitySummary
    {
        get
        {
            var parts = new List<string>();
            if (Mirror.IsRunning)
            {
                parts.Add(Mirror.IsScreenOff ? "Mirroring (phone screen off)" : "Mirroring");
            }

            if (Desktop.IsActive)
            {
                parts.Add("Desktop Mode");
            }

            if (Transfers.HasActive)
            {
                parts.Add($"{Transfers.ActiveCount} transfer(s)");
            }

            if (Session.IsCompanionConnected)
            {
                parts.Add("connected to the phone's MrDeX app");
            }

            return parts.Count == 0 ? "Nothing is running." : string.Join(" · ", parts);
        }
    }

    public bool HasAnythingRunning => Mirror.IsRunning || Desktop.IsActive || Transfers.HasActive || Session.IsCompanionConnected;
}
