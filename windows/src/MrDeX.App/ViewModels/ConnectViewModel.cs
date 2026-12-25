using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Adb;
using MrDeX.Core.Companion;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Protocol;
using MrDeX.Core.Session;
using QRCoder;

namespace MrDeX.App.ViewModels;

public sealed record DeviceRow(string Serial, string Title, string Detail, bool CanUse, bool IsWireless, bool IsCurrent);

public sealed record TrustedRow(string Fingerprint, string Name, string Detail);

public sealed class ConnectViewModel : PageViewModel
{
    private readonly ObservableCollection<DeviceRow> _devices = [];
    private readonly ObservableCollection<TrustedRow> _trusted = [];
    private DeviceRow? _selectedDevice;
    private string _adbText = "Checking adb…";
    private string _hints = "";
    private bool _busy;

    // pairing with the MrDeX app (code comparison)
    private TaskCompletionSource<bool>? _codeDecision;
    private CancellationTokenSource? _pairCts;
    private bool _isPairing;
    private bool _awaitingConfirmation;
    private string _pairingCode = "";
    private string _pairingStatus = "";

    // wireless debugging
    private string _pairHost = "";
    private string _pairPassword = "";
    private string _connectAddress = "";
    private string _wirelessStatus = "";
    private CancellationTokenSource? _qrCts;
    private ImageSource? _qrImage;
    private bool _qrActive;
    private string _qrStatus = "";

    public ConnectViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Session.PropertyChanged += (_, _) => Ui.Post(OnSessionChanged);
        services.Session.ConnectionChanged += () => Ui.Post(RefreshTrusted);

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        RestartAdbCommand = new AsyncRelayCommand(RestartAdbAsync);
        UseDeviceCommand = new AsyncRelayCommand(UseSelectedAsync, () => SelectedDevice?.CanUse == true);
        DisconnectDeviceCommand = new AsyncRelayCommand(DisconnectSelectedAsync, () => SelectedDevice is not null);
        ConnectAppCommand = new AsyncRelayCommand(ConnectAppAsync, () => S.Session.HasPhone && !S.Session.IsCompanionConnected);
        DisconnectAppCommand = new AsyncRelayCommand(() => S.Session.DisconnectCompanionAsync(userRequested: true), () => S.Session.IsCompanionConnected);
        PairAppCommand = new AsyncRelayCommand(PairAppAsync, () => S.Session.HasPhone && S.Connector is not null && !IsPairing);
        CodeMatchesCommand = new RelayCommand(() => _codeDecision?.TrySetResult(true), () => AwaitingConfirmation);
        CodeDiffersCommand = new RelayCommand(() => _codeDecision?.TrySetResult(false), () => AwaitingConfirmation);
        CancelPairingCommand = new RelayCommand(() => _pairCts?.Cancel(), () => IsPairing);
        PairWithCodeCommand = new AsyncRelayCommand(PairWithCodeAsync);
        ConnectAddressCommand = new AsyncRelayCommand(ConnectAddressAsync);
        StartQrCommand = new AsyncRelayCommand(StartQrAsync, () => !QrActive);
        CancelQrCommand = new RelayCommand(() => _qrCts?.Cancel(), () => QrActive);
        RevokeCommand = new RelayCommand(p => Revoke(p as TrustedRow));

        RebuildDevices();
        RefreshTrusted();
    }

    public override string Title => "Connect Device";

    public ObservableCollection<DeviceRow> Devices => _devices;

    public ObservableCollection<TrustedRow> Trusted => _trusted;

    public DeviceRow? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (Set(ref _selectedDevice, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string AdbText
    {
        get => _adbText;
        private set => Set(ref _adbText, value);
    }

    public string ScrcpyText => S.Scrcpy.IsUsable
        ? $"scrcpy {S.Scrcpy.Version ?? "(version unknown)"}{(S.Scrcpy.IsCustom ? " from your own folder" : "")}"
        : "scrcpy is not available: " + S.Scrcpy.Problem;

    public string Hints
    {
        get => _hints;
        private set => Set(ref _hints, value);
    }

    public bool HasHints => Hints.Length > 0;

    public string SessionMessage => S.Session.Message;

    public string? SessionProblem => S.Session.Problem;

    public bool NoDevices => _devices.Count == 0;

    public string MonitorError => S.Monitor.LastError ?? "";

    public bool IdentityAvailable => S.Connector is not null;

    public string IdentityProblem => S.IdentityProblem ?? "";

    public bool IsAppConnected => S.Session.IsCompanionConnected;

    // ---- pairing with the app

    public bool IsPairing
    {
        get => _isPairing;
        private set
        {
            if (Set(ref _isPairing, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool AwaitingConfirmation
    {
        get => _awaitingConfirmation;
        private set
        {
            if (Set(ref _awaitingConfirmation, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string PairingCode
    {
        get => _pairingCode;
        private set => Set(ref _pairingCode, value);
    }

    public string PairingStatus
    {
        get => _pairingStatus;
        private set => Set(ref _pairingStatus, value);
    }

    // ---- wireless debugging

    public string PairHost
    {
        get => _pairHost;
        set => Set(ref _pairHost, value);
    }

    public string PairPassword
    {
        get => _pairPassword;
        set => Set(ref _pairPassword, value);
    }

    public string ConnectAddress
    {
        get => _connectAddress;
        set => Set(ref _connectAddress, value);
    }

    public string WirelessStatus
    {
        get => _wirelessStatus;
        private set => Set(ref _wirelessStatus, value);
    }

    public ImageSource? QrImage
    {
        get => _qrImage;
        private set => Set(ref _qrImage, value);
    }

    public bool QrActive
    {
        get => _qrActive;
        private set
        {
            if (Set(ref _qrActive, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string QrStatus
    {
        get => _qrStatus;
        private set => Set(ref _qrStatus, value);
    }

    public ICommand RefreshCommand { get; }

    public ICommand RestartAdbCommand { get; }

    public ICommand UseDeviceCommand { get; }

    public ICommand DisconnectDeviceCommand { get; }

    public ICommand ConnectAppCommand { get; }

    public ICommand DisconnectAppCommand { get; }

    public ICommand PairAppCommand { get; }

    public ICommand CodeMatchesCommand { get; }

    public ICommand CodeDiffersCommand { get; }

    public ICommand CancelPairingCommand { get; }

    public ICommand PairWithCodeCommand { get; }

    public ICommand ConnectAddressCommand { get; }

    public ICommand StartQrCommand { get; }

    public ICommand CancelQrCommand { get; }

    public ICommand RevokeCommand { get; }

    public override void OnShown()
    {
        RebuildDevices();
        RefreshTrusted();
        _ = LoadAdbTextAsync();
    }

    public override void OnHidden()
    {
        // A QR code that is still showing would keep scanning for the phone while nobody looks at it.
        _qrCts?.Cancel();
    }

    private async Task LoadAdbTextAsync()
    {
        try
        {
            var version = await S.Adb.VersionAsync();
            AdbText = (S.UsesBundledAdb ? "adb (bundled): " : "adb (from your PATH): ") + version;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or AdbException or TimeoutException or InvalidOperationException)
        {
            AdbText = "adb could not be started: " + e.Message;
        }
    }

    private void OnSessionChanged()
    {
        RebuildDevices();
        OnPropertyChanged(nameof(SessionMessage));
        OnPropertyChanged(nameof(SessionProblem));
        OnPropertyChanged(nameof(IsAppConnected));
        OnPropertyChanged(nameof(MonitorError));
        Hints = BuildHints();
        OnPropertyChanged(nameof(HasHints));
        CommandManager.InvalidateRequerySuggested();
    }

    private string BuildHints()
    {
        var text = string.Join(" ", new[] { S.Session.Problem, S.Monitor.LastError, S.Session.Message }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var hints = Troubleshooter.Diagnose(text);
        return string.Join(Environment.NewLine, hints.Select(h => $"{h.Title}: {h.Advice}"));
    }

    private void RebuildDevices()
    {
        var current = S.Session.Serial;
        var previous = SelectedDevice?.Serial;
        _devices.Clear();
        foreach (var device in S.Session.Devices)
        {
            var state = device.State switch
            {
                AdbDeviceState.Ready => "ready",
                AdbDeviceState.Unauthorized => "waiting for you to allow USB debugging on the phone",
                AdbDeviceState.Offline => "offline, try Restart adb",
                AdbDeviceState.NoPermissions => "Windows has no access to it (check cable and USB mode)",
                _ => "not usable",
            };
            _devices.Add(new DeviceRow(
                device.Serial,
                device.DisplayName,
                $"{(device.IsWireless ? "Wi-Fi" : "USB")} · {state}" + (device.Serial == current ? " · in use" : ""),
                device.State == AdbDeviceState.Ready,
                device.IsWireless,
                device.Serial == current));
        }

        SelectedDevice = _devices.FirstOrDefault(d => d.Serial == previous) ?? _devices.FirstOrDefault(d => d.IsCurrent);
        OnPropertyChanged(nameof(NoDevices));
    }

    private void RefreshTrusted()
    {
        _trusted.Clear();
        foreach (var phone in S.Trust.All.OrderByDescending(p => p.LastSeen ?? p.PairedAt))
        {
            var seen = phone.LastSeen is { } t ? $"last connected {t.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)}" : "not connected yet";
            _trusted.Add(new TrustedRow(phone.Fingerprint, phone.Name, $"paired {phone.PairedAt.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)} · {seen} · fingerprint {phone.Fingerprint[..16]}…"));
        }

        OnPropertyChanged(nameof(Trusted));
    }

    // ---------------------------------------------------------------------------------------------- devices

    private async Task RefreshAsync()
    {
        await S.Monitor.PollOnceAsync(CancellationToken.None);
        Ui.Post(OnSessionChanged);
    }

    private async Task RestartAdbAsync()
    {
        S.Notifier.Show("Restarting adb…");
        await S.Adb.RestartServerAsync();
        await S.Monitor.PollOnceAsync(CancellationToken.None);
        S.Notifier.Show("adb was restarted.");
        await LoadAdbTextAsync();
    }

    private async Task UseSelectedAsync()
    {
        if (SelectedDevice is { CanUse: true } row)
        {
            await S.Session.SelectAsync(row.Serial);
        }
    }

    private async Task DisconnectSelectedAsync()
    {
        if (SelectedDevice is not { } row)
        {
            return;
        }

        if (row.IsCurrent)
        {
            await S.EndAllSessionsAsync(quiet: true);
            S.Session.ForgetSelection();
        }

        if (row.IsWireless)
        {
            await S.Adb.DisconnectAsync(row.Serial);
            await S.Monitor.PollOnceAsync(CancellationToken.None);
            S.Notifier.Show($"{row.Title} was disconnected.");
        }
        else
        {
            S.Notifier.Show("The phone is no longer used by MrDeX. Unplug the cable when you like.");
        }
    }

    private async Task ConnectAppAsync()
    {
        if (!await S.Session.ConnectCompanionAsync())
        {
            S.Notifier.Show(S.Session.Problem ?? "The MrDeX app on the phone did not answer.", isError: true);
        }
    }

    // ---------------------------------------------------------------------------------------------- pairing with the app

    private async Task PairAppAsync()
    {
        if (S.Connector is null)
        {
            S.Notifier.Show(S.IdentityProblem ?? "Pairing is unavailable.", isError: true);
            return;
        }

        _pairCts = new CancellationTokenSource();
        IsPairing = true;
        PairingCode = "";
        PairingStatus = "On the phone: open MrDeX and tap \"Pair this computer\". Waiting for the phone…";
        try
        {
            var result = await S.Session.PairAsync(ConfirmCodeAsync, _pairCts.Token);
            PairingStatus = result.Outcome switch
            {
                PairOutcome.Paired => $"Paired with {result.PhoneName}. This computer is now trusted by that phone.",
                PairOutcome.DeclinedOnPhone => "The phone declined the pairing.",
                _ => "Pairing was cancelled because the codes did not match. Nothing was saved.",
            };
            S.Notifier.Show(PairingStatus, isError: result.Outcome != PairOutcome.Paired);
            Ui.Post(RefreshTrusted);
        }
        catch (OperationCanceledException)
        {
            PairingStatus = "Pairing was cancelled. Nothing was saved.";
        }
        catch (Exception e) when (e is CompanionUnavailableException or InvalidOperationException or IOException or RpcException or CertificateMismatchException or TimeoutException)
        {
            PairingStatus = ErrorText.Describe(e);
            S.Notifier.Show(PairingStatus, isError: true);
        }
        finally
        {
            _codeDecision?.TrySetResult(false);
            AwaitingConfirmation = false;
            IsPairing = false;
            _pairCts?.Dispose();
            _pairCts = null;
        }
    }

    private Task<bool> ConfirmCodeAsync(string code, CancellationToken ct)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _codeDecision = decision;
        ct.Register(() => decision.TrySetCanceled(ct));
        Ui.Post(() =>
        {
            PairingCode = code.Length == 6 ? $"{code[..3]} {code[3..]}" : code;
            PairingStatus = "Compare this code with the one on the phone. Only continue if they are identical.";
            AwaitingConfirmation = true;
            S.Notifier.Show("Compare the pairing code with the phone.");
        });
        return AwaitDecisionAsync(decision);
    }

    private async Task<bool> AwaitDecisionAsync(TaskCompletionSource<bool> decision)
    {
        try
        {
            return await decision.Task;
        }
        finally
        {
            Ui.Post(() => AwaitingConfirmation = false);
        }
    }

    // ---------------------------------------------------------------------------------------------- wireless debugging

    private async Task PairWithCodeAsync()
    {
        var host = PairHost.Trim();
        var code = PairPassword.Trim();
        if (!AdbClient.IsValidHostPort(host))
        {
            WirelessStatus = "Enter the pairing address exactly as the phone shows it, for example 192.168.1.20:41234.";
            return;
        }

        if (!AdbClient.IsValidPairingCode(code))
        {
            WirelessStatus = "The pairing code has six digits.";
            return;
        }

        WirelessStatus = "Pairing…";
        try
        {
            await S.Adb.PairAsync(host, code);
        }
        catch (AdbException e)
        {
            WirelessStatus = e.Message + " The code and port change each time the pairing dialog opens.";
            S.Log.Warn("Wireless pairing failed: " + LogSanitizer.Sanitize(e.Output));
            return;
        }

        PairPassword = "";
        var pairedHost = host[..host.LastIndexOf(':')];
        WirelessStatus = "Paired. Looking for the phone on the network…";
        var address = await FindConnectAddressAsync(pairedHost, TimeSpan.FromSeconds(8), CancellationToken.None);
        if (address is null)
        {
            WirelessStatus = "Paired. Now enter the \"IP address & Port\" from the Wireless debugging screen below and press Connect.";
            ConnectAddress = pairedHost + ":";
            return;
        }

        await ConnectAndReportAsync(address);
    }

    private async Task ConnectAddressAsync()
    {
        var address = ConnectAddress.Trim();
        if (!AdbClient.IsValidHostPort(address))
        {
            WirelessStatus = "Enter the address as 192.168.1.20:37099 (the \"IP address & Port\" on the Wireless debugging screen).";
            return;
        }

        await ConnectAndReportAsync(address);
    }

    private async Task ConnectAndReportAsync(string address)
    {
        WirelessStatus = $"Connecting to {address}…";
        try
        {
            await S.Adb.ConnectAsync(address);
        }
        catch (AdbException e)
        {
            WirelessStatus = e.Message;
            var hint = Troubleshooter.Diagnose(e.Output).FirstOrDefault();
            if (hint is not null)
            {
                WirelessStatus += " " + hint.Advice;
            }

            return;
        }

        await S.Monitor.PollOnceAsync(CancellationToken.None);
        WirelessStatus = $"Connected to {address}. Choose the phone in the list above if it is not selected already.";
        S.Notifier.Show($"Connected to {address}.");
    }

    private async Task<string?> FindConnectAddressAsync(string host, TimeSpan wait, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            var services = await S.Adb.MdnsServicesAsync(ct);
            var match = services.FirstOrDefault(x => x.IsConnect && string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match.HostPort;
            }

            await Task.Delay(1000, ct);
        }

        return null;
    }

    private async Task StartQrAsync()
    {
        _qrCts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = _qrCts.Token;
        QrActive = true;
        var token = WirelessPairingToken.New();
        try
        {
            if (!await S.Adb.MdnsAvailableAsync(ct))
            {
                QrStatus = "This adb cannot discover phones on the network (mDNS is unavailable). Use the pairing code below instead.";
                return;
            }

            using (var generator = new QRCodeGenerator())
            using (var data = generator.CreateQrCode(token.QrPayload, QRCodeGenerator.ECCLevel.Q))
            {
                QrImage = Ui.ImageFromBytes(new PngByteQRCode(data).GetGraphic(8));
            }

            QrStatus = "On the phone: Developer options → Wireless debugging → Pair device with QR code, then scan this code. It stays valid for two minutes.";
            while (!ct.IsCancellationRequested)
            {
                var services = await S.Adb.MdnsServicesAsync(ct);
                if (token.FindPairingService(services) is { } service)
                {
                    QrStatus = "Phone found. Pairing…";
                    await S.Adb.PairAsync(service.HostPort, token.Password, ct);
                    QrStatus = "Paired. Connecting…";
                    var address = await FindConnectAddressAsync(service.Host, TimeSpan.FromSeconds(10), ct);
                    if (address is null)
                    {
                        QrStatus = "Paired, but the phone did not announce its connection address. Enter it below and press Connect.";
                        ConnectAddress = service.Host + ":";
                    }
                    else
                    {
                        await S.Adb.ConnectAsync(address, ct);
                        await S.Monitor.PollOnceAsync(ct);
                        QrStatus = $"Connected to {address}.";
                        S.Notifier.Show($"Connected to {address}.");
                    }

                    return;
                }

                await Task.Delay(1500, ct);
            }
        }
        catch (OperationCanceledException)
        {
            QrStatus = "The QR code is no longer valid. Start again to get a new one.";
        }
        catch (AdbException e)
        {
            QrStatus = e.Message;
            S.Log.Warn("QR pairing failed: " + LogSanitizer.Sanitize(e.Output));
        }
        finally
        {
            QrImage = null;
            QrActive = false;
            _qrCts?.Dispose();
            _qrCts = null;
        }
    }

    // ---------------------------------------------------------------------------------------------- trusted phones

    private void Revoke(TrustedRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!Dialogs.ConfirmDanger(
                "Forget this phone",
                $"Forget \"{row.Name}\"? This computer will no longer connect to its MrDeX app until you pair again." +
                Environment.NewLine + Environment.NewLine +
                "To also remove this computer from the phone's list, open MrDeX on the phone and revoke it there."))
        {
            return;
        }

        var connectedFingerprint = S.Session.Connection?.Client.PeerFingerprintHex;
        S.Trust.Remove(row.Fingerprint);
        if (string.Equals(connectedFingerprint, row.Fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            _ = S.Session.DisconnectCompanionAsync(userRequested: true);
        }

        RefreshTrusted();
        S.Notifier.Show($"\"{row.Name}\" was forgotten.");
    }
}
