using System.Diagnostics;
using System.Text;
using MrDeX.Core.Adb;

namespace MrDeX.Core.Scrcpy;

public sealed record ScrcpyExit(int ExitCode, TimeSpan RanFor, bool RequestedByUser, StartFailure Failure, string Output)
{
    /// <summary>The session died soon after start without the user asking for it.</summary>
    public bool EndedEarlyOnItsOwn => !RequestedByUser && ExitCode != 0 && RanFor < TimeSpan.FromSeconds(10);
}

/// <summary>One running scrcpy process: a window on this computer that mirrors the phone (or a virtual display of it).</summary>
public sealed class ScrcpySession : IAsyncDisposable
{
    private const int MaxOutputLines = 400;

    private readonly Process _process;
    private readonly Queue<string> _output = new();
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private volatile bool _stopRequested;
    private int _exitRaised;

    private ScrcpySession(string id, ScrcpyOptions options, IReadOnlyList<string> arguments, Process process)
    {
        Id = id;
        Options = options;
        Arguments = arguments;
        _process = process;
    }

    public string Id { get; }

    public ScrcpyOptions Options { get; }

    public IReadOnlyList<string> Arguments { get; }

    public bool IsRunning
    {
        get
        {
            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public ScrcpyLogInfo Info { get; private set; } = ScrcpyLogInfo.Empty;

    public event Action<string>? OutputLine;

    public event Action<ScrcpyExit>? Exited;

    /// <summary>Handle of scrcpy's window, or zero until it exists. Used to minimize, restore and bring it forward.</summary>
    public IntPtr WindowHandle
    {
        get
        {
            try
            {
                _process.Refresh();
                return _process.HasExited ? IntPtr.Zero : _process.MainWindowHandle;
            }
            catch (InvalidOperationException)
            {
                return IntPtr.Zero;
            }
        }
    }

    public string RecentOutput
    {
        get
        {
            lock (_gate)
            {
                return string.Join('\n', _output);
            }
        }
    }

    public static ScrcpySession Start(ScrcpyInstall install, ScrcpyOptions options)
    {
        if (!install.IsUsable)
        {
            throw new InvalidOperationException(install.Problem);
        }

        var command = ScrcpyArgsBuilder.Build(options);
        var info = new ProcessStartInfo(install.ScrcpyExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = install.Directory,
        };
        foreach (var argument in command.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        // Use the adb that shipped with this scrcpy so that two adb versions never fight over the server.
        info.Environment["ADB"] = install.AdbExe;

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var session = new ScrcpySession(Guid.NewGuid().ToString("N")[..8], options, command.Arguments, process);
        process.OutputDataReceived += (_, e) => session.OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => session.OnLine(e.Data);
        process.Exited += (_, _) => session.OnExited();
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return session;
    }

    private void OnLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_gate)
        {
            _output.Enqueue(line);
            while (_output.Count > MaxOutputLines)
            {
                _output.Dequeue();
            }

            Info = ScrcpyLogParser.Parse(string.Join('\n', _output));
        }

        OutputLine?.Invoke(line);
    }

    private void OnExited()
    {
        if (Interlocked.Exchange(ref _exitRaised, 1) != 0)
        {
            return;
        }

        // Output events can still be queued behind the Exited event; give them a moment to drain.
        Thread.Sleep(150);
        var output = RecentOutput;
        int code;
        try
        {
            code = _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            code = -1;
        }

        Exited?.Invoke(new ScrcpyExit(code, _clock.Elapsed, _stopRequested, code == 0 ? StartFailure.None : ScrcpyLogParser.Classify(output), output));
    }

    /// <summary>Closes the window the way the user would: scrcpy then restores everything it changed on the phone.</summary>
    public async Task StopAsync(TimeSpan? grace = null)
    {
        _stopRequested = true;
        if (!IsRunning)
        {
            return;
        }

        try
        {
            _process.CloseMainWindow();
            using var cts = new CancellationTokenSource(grace ?? TimeSpan.FromSeconds(4));
            await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill();
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }

    public void Kill()
    {
        _stopRequested = true;
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _process.Dispose();
    }
}

/// <summary>One-shot scrcpy queries that do not open a window.</summary>
public sealed class ScrcpyTools(IProcessRunner runner, ScrcpyInstall install)
{
    private readonly Dictionary<string, IReadOnlyList<VideoEncoder>> _encoderCache = [];

    private IReadOnlyDictionary<string, string> Env => new Dictionary<string, string>
    {
        ["ADB"] = install.AdbExe,
    };

    public async Task<string> VersionAsync(CancellationToken ct)
    {
        var result = await runner.RunAsync(install.ScrcpyExe, ["--version"], TimeSpan.FromSeconds(10), ct, Env).ConfigureAwait(false);
        return result.StdOut.Split('\n').FirstOrDefault()?.Trim() ?? "";
    }

    /// <summary>Null when the list could not be read; callers then fall back to H.264 without assuming anything else.</summary>
    public async Task<IReadOnlyList<VideoEncoder>?> ListEncodersAsync(string serial, CancellationToken ct)
    {
        if (_encoderCache.TryGetValue(serial, out var cached))
        {
            return cached;
        }

        var result = await runner.RunAsync(install.ScrcpyExe, [$"--serial={serial}", "--list-encoders"], TimeSpan.FromSeconds(30), ct, Env).ConfigureAwait(false);
        var encoders = EncoderParser.Parse(result.Combined);
        if (!result.Success || encoders.Count == 0)
        {
            return null;
        }

        _encoderCache[serial] = encoders;
        return encoders;
    }
}
