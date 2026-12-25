using MrDeX.App.Infrastructure;
using MrDeX.Core.Adb;
using MrDeX.Core.Common;
using MrDeX.Core.Companion;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Protocol;
using MrDeX.Core.Security;
using MrDeX.Core.Session;

namespace MrDeX.App.Services;

/// <summary>
/// The phone MrDeX is working with: which adb device is selected, whether the companion channel is open, the latest status readings,
/// and the reconnect behaviour (a re-plugged cable or a dropped Wi-Fi link is picked up again without any clicks).
/// Property changes can come from worker threads; WPF bindings marshal them.
/// </summary>
public sealed class PhoneSession : ObservableObject
{
    private static readonly TimeSpan[] ReconnectDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    private readonly AdbClient _adb;
    private readonly PhoneConnector? _connector;
    private readonly TrustStore _trust;
    private readonly DiagnosticsLog _log;
    private readonly Action<string?> _rememberPhone;
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    private IReadOnlyList<AdbDevice> _devices = [];
    private string? _serial;
    private AdbDevice? _device;
    private DeviceInfo? _info;
    private ConnectedPhone? _connection;
    private DeviceStatus? _status;
    private string _message = "No phone connected.";
    private string? _problem;
    private long _latencyMs;
    private bool _wantConnected;
    private bool _suppressReconnect;
    private int _reconnecting;
    private CancellationTokenSource? _statusLoop;

    public PhoneSession(AdbClient adb, PhoneConnector? connector, TrustStore trust, DiagnosticsLog log, Action<string?> rememberPhone)
    {
        _adb = adb;
        _connector = connector;
        _trust = trust;
        _log = log;
        _rememberPhone = rememberPhone;
    }

    // ------------------------------------------------------------------ state

    public IReadOnlyList<AdbDevice> Devices
    {
        get => _devices;
        private set => Set(ref _devices, value);
    }

    public string? Serial
    {
        get => _serial;
        private set
        {
            if (Set(ref _serial, value))
            {
                OnPropertyChanged(nameof(HasPhone));
            }
        }
    }

    public AdbDevice? Device
    {
        get => _device;
        private set
        {
            if (Set(ref _device, value))
            {
                OnPropertyChanged(nameof(HasPhone));
                OnPropertyChanged(nameof(IsWireless));
                OnPropertyChanged(nameof(PhoneName));
                OnPropertyChanged(nameof(TransportText));
            }
        }
    }

    public DeviceInfo? Info
    {
        get => _info;
        private set
        {
            if (Set(ref _info, value))
            {
                OnPropertyChanged(nameof(PhoneName));
                OnPropertyChanged(nameof(AndroidText));
                OnPropertyChanged(nameof(Sdk));
            }
        }
    }

    public ConnectedPhone? Connection
    {
        get => _connection;
        private set
        {
            if (Set(ref _connection, value))
            {
                OnPropertyChanged(nameof(IsCompanionConnected));
                OnPropertyChanged(nameof(CurrentClient));
            }
        }
    }

    public DeviceStatus? Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    /// <summary>One sentence about the connection, for the Home page and the status bar.</summary>
    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>Why the companion channel is not open, in plain words; null when there is nothing wrong.</summary>
    public string? Problem
    {
        get => _problem;
        private set => Set(ref _problem, value);
    }

    public long LatencyMs
    {
        get => _latencyMs;
        private set => Set(ref _latencyMs, value);
    }

    /// <summary>True when an adb device is selected and adb reports it as ready.</summary>
    public bool HasPhone => Serial is not null && Device is { State: AdbDeviceState.Ready };

    public bool IsWireless => Device?.IsWireless == true;

    public bool IsCompanionConnected => Connection?.Client.IsConnected == true;

    public CompanionClient? CurrentClient => IsCompanionConnected ? Connection!.Client : null;

    public int Sdk => Info?.Sdk ?? 0;

    public string PhoneName
    {
        get
        {
            if (Info is { } info)
            {
                var maker = string.IsNullOrWhiteSpace(info.Manufacturer) ? "" : char.ToUpperInvariant(info.Manufacturer[0]) + info.Manufacturer[1..] + " ";
                return (maker + info.Model).Trim();
            }

            return Device?.DisplayName ?? "No phone";
        }
    }

    public string AndroidText => Info is { } info ? $"Android {info.AndroidRelease} (API {info.Sdk})" : "";

    public string TransportText => Device is null ? "" : Device.IsWireless ? "Wireless" : "USB";

    // ------------------------------------------------------------------ events

    /// <summary>The selected phone became ready (plugged in, authorized, or reconnected).</summary>
    public event Action<string>? PhoneReady;

    /// <summary>The selected phone is gone (unplugged or lost).</summary>
    public event Action<string>? PhoneGone;

    /// <summary>The companion channel opened or closed.</summary>
    public event Action? ConnectionChanged;

    // ------------------------------------------------------------------ device list

    public void Attach(DeviceMonitor monitor)
    {
        monitor.DevicesChanged += devices => Ui.Post(() => OnDevices(devices));
        monitor.Start();
    }

    private void OnDevices(IReadOnlyList<AdbDevice> devices)
    {
        Devices = devices;
        if (Serial is null)
        {
            var ready = devices.Where(d => d.State == AdbDeviceState.Ready).ToList();
            if (ready.Count == 1)
            {
                _ = SelectAsync(ready[0].Serial);
            }

            return;
        }

        var current = devices.FirstOrDefault(d => d.Serial == Serial);
        var wasReady = HasPhone;
        Device = current;
        if (current is { State: AdbDeviceState.Ready })
        {
            if (!wasReady)
            {
                _log.Info($"The phone is ready again ({current.Serial}).");
                _ = OnPhoneReadyAsync(Serial);
            }
        }
        else if (wasReady || Connection is not null)
        {
            HandleGone(current is null ? "The phone was disconnected." : $"The phone is not ready ({current.State}).");
        }
    }

    private async Task OnPhoneReadyAsync(string serial)
    {
        try
        {
            Info = await _adb.GetDeviceInfoAsync(serial);
        }
        catch (AdbException e)
        {
            _log.Warn($"Could not read the phone's details: {e.Message}");
        }

        PhoneReady?.Invoke(serial);
        if (_wantConnected && !_suppressReconnect && !IsCompanionConnected)
        {
            await ConnectCompanionAsync(quiet: true);
        }
    }

    private void HandleGone(string reason)
    {
        var serial = Serial;
        DropConnection();
        Message = $"{reason} Plug it back in or reconnect, and MrDeX continues.";
        if (serial is not null)
        {
            PhoneGone?.Invoke(serial);
        }
    }

    /// <summary>Chooses the phone to work with and, if this computer has been paired with any phone, tries to open the companion channel.</summary>
    public async Task SelectAsync(string serial)
    {
        if (!AdbClient.IsValidSerial(serial))
        {
            return;
        }

        if (Serial is not null && Serial != serial)
        {
            await DisconnectCompanionAsync(userRequested: false);
        }

        Serial = serial;
        Device = Devices.FirstOrDefault(d => d.Serial == serial);
        Problem = null;
        try
        {
            Info = await _adb.GetDeviceInfoAsync(serial);
            Message = $"{PhoneName} is connected over {TransportText}.";
        }
        catch (AdbException e)
        {
            Info = null;
            Message = "The phone was found, but its details could not be read.";
            Problem = e.Message;
            _log.Warn($"Reading phone details failed: {e.Message}");
        }

        PhoneReady?.Invoke(serial);
        if (_trust.All.Count > 0)
        {
            await ConnectCompanionAsync(quiet: true);
        }
        else
        {
            Problem = "This computer is not paired with a phone yet. Open Connect Device and pair it to browse files and apps.";
        }
    }

    public void ForgetSelection()
    {
        DropConnection();
        Serial = null;
        Device = null;
        Info = null;
        _wantConnected = false;
        Message = "No phone connected.";
    }

    // ------------------------------------------------------------------ companion channel

    public async Task<bool> ConnectCompanionAsync(bool quiet = false)
    {
        if (Serial is null)
        {
            Problem = "Connect a phone first.";
            return false;
        }

        if (_connector is null)
        {
            Problem = "The identity file of this computer could not be read, so pairing is unavailable. See Security and Privacy.";
            return false;
        }

        await _connectGate.WaitAsync();
        try
        {
            if (IsCompanionConnected)
            {
                return true;
            }

            Message = "Connecting to the MrDeX app on the phone…";
            var connection = await _connector.ConnectAsync(Serial);
            OpenConnection(connection);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            Problem = ErrorText.Describe(e);
            Message = HasPhone ? $"{PhoneName} is connected, but the MrDeX app is not reachable." : Message;
            _log.Warn($"Companion connection failed: {e.GetType().Name}: {e.Message}");
            if (e is PairingRevokedException or NotPairedException)
            {
                _wantConnected = false;
            }

            return false;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private void OpenConnection(ConnectedPhone connection)
    {
        Connection = connection;
        Problem = null;
        _wantConnected = true;
        _suppressReconnect = false;
        _rememberPhone(connection.Phone.Fingerprint);
        connection.Client.Disconnected += reason => Ui.Post(() => OnDisconnected(connection, reason));
        connection.Client.EventReceived += e => Ui.Post(() => OnPhoneEvent(connection, e));
        Message = $"{PhoneName} is connected. The MrDeX app on the phone is showing this session.";
        _log.Info($"Companion session opened with {connection.Phone.Name}.");
        StartStatusLoop(connection);
        ConnectionChanged?.Invoke();
    }

    private void OnDisconnected(ConnectedPhone connection, string reason)
    {
        if (!ReferenceEquals(connection, Connection))
        {
            return;
        }

        _log.Warn($"Companion connection ended: {reason}");
        DropConnection();
        Message = $"The connection to the phone was lost ({reason}).";
        if (_wantConnected && !_suppressReconnect)
        {
            _ = ReconnectLoopAsync();
        }
    }

    private void OnPhoneEvent(ConnectedPhone connection, MrDeX.Core.Protocol.PhoneEvent e)
    {
        if (!ReferenceEquals(connection, Connection) || e.Event != "session.terminated")
        {
            return;
        }

        _suppressReconnect = true;
        _log.Info("The phone's owner ended the session.");
        DropConnection();
        Message = "The phone's owner ended the session. Connect again when you want to continue.";
    }

    private async Task ReconnectLoopAsync()
    {
        if (Interlocked.Exchange(ref _reconnecting, 1) != 0)
        {
            return;
        }

        try
        {
            foreach (var delay in ReconnectDelays)
            {
                await Task.Delay(delay);
                if (IsCompanionConnected || !_wantConnected || _suppressReconnect || Serial is null)
                {
                    return;
                }

                if (!HasPhone)
                {
                    continue; // the cable is still out; the device list triggers the reconnect when it returns
                }

                if (await ConnectCompanionAsync(quiet: true))
                {
                    return;
                }
            }
        }
        finally
        {
            Volatile.Write(ref _reconnecting, 0);
        }
    }

    public async Task DisconnectCompanionAsync(bool userRequested)
    {
        if (userRequested)
        {
            _wantConnected = false;
        }

        var connection = Connection;
        DropConnection();
        if (connection is not null)
        {
            try
            {
                await connection.DisposeAsync();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or TimeoutException)
            {
                // closing a connection that is already gone
            }
        }

        if (userRequested)
        {
            Message = HasPhone ? $"{PhoneName} is connected over {TransportText}. The MrDeX app session is closed." : Message;
        }
    }

    private void DropConnection()
    {
        _statusLoop?.Cancel();
        var connection = Connection;
        Connection = null;
        Status = null;
        LatencyMs = 0;
        if (connection is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await connection.DisposeAsync();
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or TimeoutException)
                {
                    // already closed
                }
            });
            ConnectionChanged?.Invoke();
        }
    }

    private void StartStatusLoop(ConnectedPhone connection)
    {
        _statusLoop?.Cancel();
        var cts = new CancellationTokenSource();
        _statusLoop = cts;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var status = await connection.Client.GetStatusAsync(cts.Token);
                    if (!cts.IsCancellationRequested)
                    {
                        Status = status;
                        LatencyMs = (long)Math.Round(connection.Client.LastLatencyMs ?? 0);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(5), cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e) when (e is IOException or RpcException or TimeoutException or ObjectDisposedException)
                {
                    return; // a lost connection is reported by the Disconnected event
                }
            }
        });
    }

    // ------------------------------------------------------------------ pairing and clients

    public async Task<PairResult> PairAsync(Func<string, CancellationToken, Task<bool>> confirmCode, CancellationToken ct)
    {
        if (Serial is null)
        {
            throw new InvalidOperationException("Connect a phone first.");
        }

        if (_connector is null)
        {
            throw new InvalidOperationException("Pairing is unavailable because the identity file of this computer could not be read.");
        }

        await DisconnectCompanionAsync(userRequested: false);
        var result = await _connector.PairAsync(Serial, confirmCode, ct);
        if (result.Outcome == PairOutcome.Paired)
        {
            _log.Info($"Paired with {result.PhoneName}.");
            _rememberPhone(result.PhoneFingerprintHex);
            await ConnectCompanionAsync();
        }

        return result;
    }

    /// <summary>The connected client, reconnecting first when the channel was lost. Used by the transfer queue and the pages.</summary>
    public async Task<CompanionClient> GetClientAsync(CancellationToken ct = default)
    {
        if (CurrentClient is { } client)
        {
            return client;
        }

        ct.ThrowIfCancellationRequested();
        if (!await ConnectCompanionAsync(quiet: true) || CurrentClient is not { } reconnected)
        {
            throw new CompanionUnavailableException(Problem ?? "The MrDeX app on the phone is not connected.");
        }

        return reconnected;
    }
}
