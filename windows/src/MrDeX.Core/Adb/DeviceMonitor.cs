namespace MrDeX.Core.Adb;

/// <summary>
/// Polls `adb devices` and raises <see cref="DevicesChanged"/> only when the list actually changes. This is how a USB cable
/// being plugged in or pulled out, a wireless device dropping off, or an authorization prompt being accepted is noticed.
/// </summary>
public sealed class DeviceMonitor(AdbClient adb, TimeSpan? interval = null) : IAsyncDisposable
{
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromSeconds(2);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private IReadOnlyList<AdbDevice> _current = [];

    public IReadOnlyList<AdbDevice> Devices => _current;

    /// <summary>Set when the last poll failed (adb missing, server could not start). Null when polling works.</summary>
    public string? LastError { get; private set; }

    public event Action<IReadOnlyList<AdbDevice>>? DevicesChanged;

    public event Action<string?>? ErrorChanged;

    public void Start()
    {
        _loop ??= Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task PollOnceAsync(CancellationToken ct)
    {
        try
        {
            var devices = await adb.ListDevicesAsync(ct).ConfigureAwait(false);
            SetError(null);
            if (!devices.SequenceEqual(_current))
            {
                _current = devices;
                DevicesChanged?.Invoke(devices);
            }
        }
        catch (Exception e) when (e is AdbException or IOException or TimeoutException)
        {
            SetError(e.Message);
            if (_current.Count > 0)
            {
                _current = [];
                DevicesChanged?.Invoke(_current);
            }
        }
    }

    private void SetError(string? error)
    {
        if (LastError != error)
        {
            LastError = error;
            ErrorChanged?.Invoke(error);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            await PollOnceAsync(ct).ConfigureAwait(false);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await PollOnceAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // expected
            }
        }

        _cts.Dispose();
    }
}
