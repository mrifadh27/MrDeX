using System.Collections.ObjectModel;
using MrDeX.Core.Common;

namespace MrDeX.Core.Companion;

public enum TransferDirection
{
    Download,
    Upload,
}

public enum TransferState
{
    Queued,
    Running,
    Verifying,
    Completed,
    Skipped,
    Failed,
    Cancelled,
}

/// <summary>One file in the transfer list. Created by <see cref="TransferQueue"/>; the properties update while it runs.</summary>
public sealed class TransferJob : ObservableObject
{
    internal delegate Task<TransferResult> WorkFunc(CompanionClient client, IProgress<TransferProgress> progress, CancellationToken ct);

    private TransferState _state = TransferState.Queued;
    private long _bytesDone;
    private long _totalBytes;
    private double _speed;
    private TimeSpan? _eta;
    private string _note = "";
    private bool _noteIsRetry;
    private string? _resultPath;
    private long _lastPush;
    private bool _hasPushed;

    internal TransferJob(long id, TransferDirection direction, string name, string detail, long sizeHint, string? localDirectory, WorkFunc work)
    {
        Id = id;
        Direction = direction;
        Name = name;
        Detail = detail;
        _totalBytes = Math.Max(0, sizeHint);
        LocalDirectory = localDirectory;
        Work = work;
    }

    public long Id { get; }

    public TransferDirection Direction { get; }

    public string Name { get; }

    /// <summary>Where it comes from and goes to, for the tooltip.</summary>
    public string Detail { get; }

    /// <summary>Download destination folder; null for uploads.</summary>
    public string? LocalDirectory { get; }

    internal WorkFunc Work { get; }

    internal CancellationTokenSource? Cts { get; set; }

    public TransferState State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(IsFinished));
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(CanOpen));
            }
        }
    }

    public long BytesDone => Volatile.Read(ref _bytesDone);

    public long TotalBytes => Volatile.Read(ref _totalBytes);

    /// <summary>0 to 1; 0 while the size is unknown.</summary>
    public double Fraction => TotalBytes > 0 ? Math.Clamp((double)BytesDone / TotalBytes, 0, 1) : 0;

    public double SpeedBytesPerSecond => _speed;

    public TimeSpan? Eta => _eta;

    /// <summary>An error, or a short remark such as "Connection problem, retrying". Empty when there is nothing to add.</summary>
    public string Note
    {
        get => _note;
        private set => Set(ref _note, value);
    }

    /// <summary>The finished file on this computer (downloads only).</summary>
    public string? ResultPath
    {
        get => _resultPath;
        private set
        {
            if (Set(ref _resultPath, value))
            {
                OnPropertyChanged(nameof(CanOpen));
            }
        }
    }

    public bool CanOpen => State == TransferState.Completed && ResultPath is not null;

    public bool IsFinished => State is TransferState.Completed or TransferState.Skipped or TransferState.Failed or TransferState.Cancelled;

    public bool IsActive => !IsFinished;

    public bool CanCancel => IsActive;

    public bool CanRetry => State is TransferState.Failed or TransferState.Cancelled;

    public string StateText => State switch
    {
        TransferState.Queued => "Waiting",
        TransferState.Running => Direction == TransferDirection.Download ? "Downloading" : "Uploading",
        TransferState.Verifying => "Verifying",
        TransferState.Completed => "Done",
        TransferState.Skipped => "Skipped",
        TransferState.Failed => "Failed",
        _ => "Cancelled",
    };

    public string SizeText => TotalBytes > 0 ? $"{Format.Size(BytesDone)} of {Format.Size(TotalBytes)}" : BytesDone > 0 ? Format.Size(BytesDone) : "";

    public string SpeedText => State == TransferState.Running && _speed > 0 ? Format.Rate(_speed) : "";

    public string EtaText => State == TransferState.Running && _eta is { } eta ? $"{Format.Duration(eta)} left" : "";

    // ------------------------------------------------------------------ updates from the queue

    internal void MarkRunning()
    {
        State = TransferState.Running;
        Clear();
    }

    internal void ApplyProgress(TransferProgress p, SpeedMeter meter, long nowMs)
    {
        meter.Report(p.BytesDone);
        var verifying = p.Phase == "Verifying";
        var last = p.TotalBytes > 0 && p.BytesDone >= p.TotalBytes;
        if (!verifying && !last && _hasPushed && nowMs - _lastPush < 100)
        {
            return; // the UI does not need every chunk
        }

        _lastPush = nowMs;
        _hasPushed = true;
        if (p.TotalBytes > 0)
        {
            Volatile.Write(ref _totalBytes, p.TotalBytes);
        }

        Volatile.Write(ref _bytesDone, p.BytesDone);
        _speed = verifying ? 0 : meter.BytesPerSecond;
        _eta = verifying ? null : meter.Estimate(TotalBytes - p.BytesDone);
        if (_noteIsRetry)
        {
            _noteIsRetry = false;
            Note = "";
        }

        State = verifying ? TransferState.Verifying : TransferState.Running;
        OnPropertyChanged(nameof(BytesDone));
        OnPropertyChanged(nameof(TotalBytes));
        OnPropertyChanged(nameof(Fraction));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SpeedBytesPerSecond));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(Eta));
        OnPropertyChanged(nameof(EtaText));
    }

    internal void NoteRetry(int attempt, Exception error)
    {
        _noteIsRetry = true;
        Note = $"The connection had a problem. Trying again ({attempt})…";
        _speed = 0;
        _eta = null;
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
    }

    internal void Complete(TransferResult result)
    {
        Volatile.Write(ref _bytesDone, result.Size);
        Volatile.Write(ref _totalBytes, result.Size);
        Clear();
        if (result.Outcome == TransferOutcome.Skipped)
        {
            Note = Direction == TransferDirection.Download ? "A file with this name already exists here." : "A file with this name already exists on the phone.";
            State = TransferState.Skipped;
        }
        else
        {
            Note = "";
            if (LocalDirectory is not null)
            {
                ResultPath = Path.Combine(LocalDirectory, result.Name);
            }

            State = TransferState.Completed;
        }

        OnPropertyChanged(nameof(BytesDone));
        OnPropertyChanged(nameof(TotalBytes));
        OnPropertyChanged(nameof(Fraction));
        OnPropertyChanged(nameof(SizeText));
    }

    internal void Fail(string message)
    {
        Clear();
        Note = message;
        State = TransferState.Failed;
    }

    internal void MarkCancelled()
    {
        Clear();
        Note = Direction == TransferDirection.Download && BytesDone > 0
            ? "Cancelled. The part already downloaded is kept, so Retry continues from there."
            : "Cancelled.";
        State = TransferState.Cancelled;
    }

    internal void ResetForRetry()
    {
        Clear();
        Note = "";
        State = TransferState.Queued;
    }

    private void Clear()
    {
        _speed = 0;
        _eta = null;
        _noteIsRetry = false;
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
    }
}

/// <summary>
/// Runs downloads and uploads a few at a time. Every job gets a fresh client for each attempt (so a reconnected session is used),
/// resumes automatically after a lost connection, and can be cancelled or retried. Jobs stay in the list until removed.
/// </summary>
public sealed class TransferQueue
{
    private readonly Func<CancellationToken, Task<CompanionClient>> _clientProvider;
    private readonly SemaphoreSlim _slots;
    private readonly SynchronizationContext? _ui;
    private readonly RetryOptions _retry;
    private readonly Func<long> _clock;
    private readonly object _gate = new();
    private readonly List<TransferJob> _all = [];
    private long _nextId;
    private int _active;
    private TaskCompletionSource _idle = NewCompletedIdle();

    /// <param name="clientProvider">Returns the connected client; it may reconnect first, or throw when that is not possible.</param>
    /// <param name="uiContext">When set, changes to <see cref="Jobs"/> are posted to it so a WPF list can bind to the collection.</param>
    public TransferQueue(
        Func<CancellationToken, Task<CompanionClient>> clientProvider,
        int maxParallel = 2,
        SynchronizationContext? uiContext = null,
        RetryOptions? retry = null,
        Func<long>? clock = null)
    {
        _clientProvider = clientProvider;
        _slots = new SemaphoreSlim(Math.Clamp(maxParallel, 1, 4));
        _ui = uiContext;
        _retry = retry ?? new RetryOptions();
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public ObservableCollection<TransferJob> Jobs { get; } = [];

    public bool HasActive => ActiveCount > 0;

    public int ActiveCount => Volatile.Read(ref _active);

    /// <summary>Raised (on a worker thread) whenever the number of unfinished jobs changes.</summary>
    public event Action? ActivityChanged;

    public TransferJob EnqueueDownload(DownloadRequest request, long sizeHint = 0)
    {
        var job = new TransferJob(
            Interlocked.Increment(ref _nextId),
            TransferDirection.Download,
            request.RemoteName,
            $"From the phone: {request.RemotePath}  →  {request.LocalDirectory}",
            sizeHint,
            request.LocalDirectory,
            (client, progress, ct) => TransferEngine.DownloadAsync(client, request, progress, ct));
        Add(job);
        return job;
    }

    public TransferJob EnqueueUpload(UploadRequest request)
    {
        long size = 0;
        try
        {
            var info = new FileInfo(request.LocalPath);
            size = info.Exists ? info.Length : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // The size is only a hint for the list; the upload reports the real error.
        }

        var job = new TransferJob(
            Interlocked.Increment(ref _nextId),
            TransferDirection.Upload,
            Path.GetFileName(request.LocalPath),
            $"{request.LocalPath}  →  the phone: {request.RemotePath}",
            size,
            null,
            (client, progress, ct) => TransferEngine.UploadAsync(client, request, progress, ct));
        Add(job);
        return job;
    }

    public void Cancel(TransferJob job)
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = job.Cts;
        }

        if (job.IsActive)
        {
            try
            {
                cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The job was restarted at the same moment; the new run is not affected by this cancel.
            }
        }
    }

    public void CancelAll()
    {
        TransferJob[] jobs;
        lock (_gate)
        {
            jobs = [.. _all.Where(j => j.IsActive)];
        }

        foreach (var job in jobs)
        {
            Cancel(job);
        }
    }

    /// <summary>Starts a failed or cancelled job again; downloads and uploads continue from where they stopped.</summary>
    public bool Retry(TransferJob job)
    {
        lock (_gate)
        {
            if (!job.CanRetry || !_all.Contains(job))
            {
                return false;
            }

            job.ResetForRetry();
        }

        Start(job);
        return true;
    }

    /// <summary>Takes a finished job out of the list. Unfinished jobs must be cancelled first.</summary>
    public bool Remove(TransferJob job)
    {
        lock (_gate)
        {
            if (!job.IsFinished || !_all.Remove(job))
            {
                return false;
            }
        }

        OnUi(() => Jobs.Remove(job));
        return true;
    }

    public int ClearFinished()
    {
        TransferJob[] finished;
        lock (_gate)
        {
            finished = [.. _all.Where(j => j.IsFinished)];
            foreach (var job in finished)
            {
                _all.Remove(job);
            }
        }

        if (finished.Length > 0)
        {
            OnUi(() =>
            {
                foreach (var job in finished)
                {
                    Jobs.Remove(job);
                }
            });
        }

        return finished.Length;
    }

    /// <summary>Completes when no job is queued or running.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        Task idle;
        lock (_gate)
        {
            idle = _idle.Task;
        }

        return idle.WaitAsync(ct);
    }

    // ------------------------------------------------------------------ internals

    private void Add(TransferJob job)
    {
        lock (_gate)
        {
            _all.Add(job);
        }

        OnUi(() => Jobs.Add(job));
        Start(job);
    }

    private void Start(TransferJob job)
    {
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            job.Cts?.Dispose();
            job.Cts = cts;
            if (_active++ == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        ActivityChanged?.Invoke();
        // Ask for the slot here, in call order: SemaphoreSlim hands slots out first come, first served, so queued jobs run in the order they were added.
        var slot = _slots.WaitAsync(cts.Token);
        _ = Task.Run(() => RunAsync(job, cts, slot));
    }

    private void End()
    {
        lock (_gate)
        {
            if (--_active == 0)
            {
                _idle.TrySetResult();
            }
        }

        ActivityChanged?.Invoke();
    }

    private async Task RunAsync(TransferJob job, CancellationTokenSource cts, Task slot)
    {
        var token = cts.Token;
        var acquired = false;
        try
        {
            await slot.ConfigureAwait(false);
            acquired = true;
            job.MarkRunning();
            var meter = new SpeedMeter(_clock);
            var progress = new DirectProgress<TransferProgress>(p => job.ApplyProgress(p, meter, _clock()));
            var result = await TransferEngine.WithRetryAsync(
                async ct =>
                {
                    var client = await _clientProvider(ct).ConfigureAwait(false);
                    return await job.Work(client, progress, ct).ConfigureAwait(false);
                },
                _retry,
                (attempt, error) => job.NoteRetry(attempt, error),
                token).ConfigureAwait(false);
            job.Complete(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            job.MarkCancelled();
        }
        catch (Exception e)
        {
            job.Fail(ErrorText.Describe(e));
        }
        finally
        {
            if (acquired)
            {
                _slots.Release();
            }

            End();
        }
    }

    private void OnUi(Action action)
    {
        if (_ui is null)
        {
            action();
        }
        else
        {
            _ui.Post(_ => action(), null);
        }
    }

    private static TaskCompletionSource NewCompletedIdle()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }

    /// <summary>Like Progress&lt;T&gt; but without posting to a captured context: the job throttles its own updates.</summary>
    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
