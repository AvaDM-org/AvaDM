using System.Diagnostics;

namespace AvaDM.Core;

public enum DownloadState
{
    Pending,
    Running,
    Paused,
    Completed,
    Failed,
    Cancelled,

    /// <summary>Waiting for a free concurrency slot - see <see cref="DownloadManager"/>'s queue
    /// admission logic. Added last, not alphabetically/logically placed above, because
    /// <see cref="DownloadRepository"/> persists this enum as a raw integer ordinal; inserting a
    /// value anywhere but the end would silently reinterpret every already-stored row's state.</summary>
    Queued,

    /// <summary>Queued, but held back from admission by the user - the queued equivalent of
    /// pausing a running download. No handle exists (nothing has started transferring), so unlike
    /// <see cref="Paused"/> there's no live transfer to suspend; this is a plain state flip. Kept
    /// distinct from <see cref="Paused"/> rather than reusing it, since <see cref="Paused"/>
    /// always implies a handle did/does exist - reusing it here would misclassify this as the UI's
    /// derived "Interrupted" status (a Paused row with no handle normally means a process restart
    /// orphaned it, not that the user deliberately held it back). Excluded from
    /// <see cref="DownloadManager.AdmitQueuedDownloadsAsync"/>'s admission scan by construction (that scan only
    /// looks at <see cref="Queued"/> rows), which is what makes a paused-while-queued download
    /// skipped when its turn comes, without needing to touch its position in the queue at all -
    /// resuming it just flips it back to <see cref="Queued"/>, at the same <c>QueueOrder</c> it
    /// already had.</summary>
    QueuedPaused,

    /// <summary>Retired: "schedule for later" is now a download waiting in a run-once queue (see
    /// <see cref="QueueRecord.RunOnceDate"/>), so nothing writes this state any more. The member stays
    /// because states are persisted as raw integers (see <see cref="Queued"/>); schema version 2
    /// migrates any leftover rows to <see cref="Queued"/>.</summary>
    Scheduled
}

public record DownloadOptions
{
    /// <summary>Number of concurrent Range-request chunks. <c>null</c> means use
    /// <see cref="DownloadSettings.DefaultChunkCount"/>.</summary>
    public int? ChunkCount { get; init; }

    /// <summary>This download's own speed limit in bytes per second; <c>null</c> means none. It is
    /// applied in addition to the global limit (<see cref="DownloadManager.SetGlobalSpeedLimit"/>).</summary>
    public long? InitialSpeedLimitBytesPerSecond { get; init; }
}

public record DownloadProgress(DownloadState State, long BytesDownloaded, long TotalBytes, double? SpeedBytesPerSecond);

public enum ChunkStatus
{
    Pending,
    Downloading,
    Completed,
    Failed
}

/// <summary>
/// Point-in-time snapshot of one chunk's byte range and progress within a download. The
/// whole-file fallback path (no Range support) is represented as a single chunk spanning the
/// entire file, so a UI can render chunk progress uniformly regardless of which path ran.
/// </summary>
public sealed record ChunkProgress(int Index, long StartByte, long EndByte, long BytesDownloaded, ChunkStatus Status, double? SpeedBytesPerSecond)
{
    public long TotalBytes => EndByte - StartByte + 1;
}

/// <summary>
/// A live, controllable handle to one in-progress (or finished) download, returned by
/// <see cref="Downloader.StartDownload"/>. This is the surface a UI (or the console REPL)
/// is meant to hold onto: it carries no shared mutable state with any other download, so
/// any number of handles from the same <see cref="Downloader"/> run fully independently.
/// </summary>
public sealed class DownloadHandle
{
    private static readonly TimeSpan ProgressReportInterval = TimeSpan.FromMilliseconds(100);

    private long _bytesDownloaded;
    private long _lastProgressReportTimestamp;
    private volatile DownloadState _state = DownloadState.Pending;
    private volatile ChunkTracker[] _chunkTrackers = [];
    private readonly SpeedTracker _speedTracker = new();
    private readonly Lock _progressReportLock = new();
    private readonly Lock _activeTimeLock = new();
    private long _activeSinceTimestamp;
    private TimeSpan _activeTime;

    internal DownloadHandle(Uri uri, string destinationPath, DownloadOptions options)
    {
        Uri = uri;
        DestinationPath = destinationPath;
        PauseTokenSource = new PauseTokenSource();
        SpeedLimiter = new SpeedLimiter(options.InitialSpeedLimitBytesPerSecond);
        CancellationTokenSource = new CancellationTokenSource();
    }

    public Uri Uri { get; }
    public string DestinationPath { get; }
    public long TotalBytes { get; internal set; }
    public long BytesDownloaded => Interlocked.Read(ref _bytesDownloaded);
    public DownloadState State => _state;

    /// <summary>Time this handle has spent actually transferring: from <see cref="Start"/> until it
    /// ends, minus any time spent <see cref="Pause">paused</see>.</summary>
    public TimeSpan ActiveTime
    {
        get
        {
            lock (_activeTimeLock)
                return _activeSinceTimestamp == 0 ? _activeTime : _activeTime + Stopwatch.GetElapsedTime(_activeSinceTimestamp);
        }
    }

    private void BeginActiveSpan()
    {
        lock (_activeTimeLock)
        {
            if (_activeSinceTimestamp == 0)
                _activeSinceTimestamp = Stopwatch.GetTimestamp();
        }
    }

    private void EndActiveSpan()
    {
        lock (_activeTimeLock)
        {
            if (_activeSinceTimestamp == 0)
                return;
            _activeTime += Stopwatch.GetElapsedTime(_activeSinceTimestamp);
            _activeSinceTimestamp = 0;
        }
    }

    /// <summary>Snapshot of every chunk's byte range and progress, in chunk order. Empty until
    /// the engine has determined how the file will be split (right after the HEAD request).</summary>
    public IReadOnlyList<ChunkProgress> Chunks
    {
        get
        {
            var trackers = _chunkTrackers;
            var snapshot = new ChunkProgress[trackers.Length];
            for (var i = 0; i < trackers.Length; i++)
                snapshot[i] = trackers[i].ToSnapshot(i);
            return snapshot;
        }
    }

    /// <summary>Completes when the download finishes; faults with the original exception on
    /// failure (including <see cref="OperationCanceledException"/> on cancellation).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    public event EventHandler<DownloadProgress>? ProgressChanged;

    /// <summary>Fired alongside <see cref="ProgressChanged"/> (same throttling) whenever chunk
    /// layout or per-chunk progress changes, so a UI can render each chunk's own progress bar
    /// in addition to the aggregate total.</summary>
    public event EventHandler<IReadOnlyList<ChunkProgress>>? ChunksChanged;

    /// <summary>Fired for human-readable, non-progress notices (chunk retries, range-support
    /// fallback, etc.) so a UI/console can surface them without the engine writing directly
    /// to any output stream. Purely informational - never required for correctness.</summary>
    public event EventHandler<string>? LogMessage;

    internal PauseTokenSource PauseTokenSource { get; }
    internal SpeedLimiter SpeedLimiter { get; }
    internal CancellationTokenSource CancellationTokenSource { get; }

    public void Pause()
    {
        if (_state != DownloadState.Running)
            return;

        PauseTokenSource.Pause();
        EndActiveSpan();
        _state = DownloadState.Paused;
        ReportProgress(force: true);
    }

    public void Resume()
    {
        if (_state != DownloadState.Paused)
            return;

        PauseTokenSource.Resume();
        BeginActiveSpan();
        _state = DownloadState.Running;
        ReportProgress(force: true);
    }

    public void SetSpeedLimit(long? bytesPerSecond) => SpeedLimiter.SetLimit(bytesPerSecond);

    /// <summary>Current speed limit in bytes/sec, or <c>null</c> if unlimited - reflects the
    /// live value after any <see cref="SetSpeedLimit"/> call, not just the value the download
    /// started with.</summary>
    public long? SpeedLimitBytesPerSecond => SpeedLimiter.CurrentLimitBytesPerSecond;

    public void Cancel() => CancellationTokenSource.Cancel();

    /// <summary>Kicks off <paramref name="run"/> against this handle's cancellation token and
    /// wires up <see cref="Completion"/>/<see cref="State"/>. The returned task is "hot" - it
    /// starts executing up to its first await before this method returns, so the caller can
    /// return the handle immediately without waiting on the download.</summary>
    internal void Start(Func<CancellationToken, Task> run)
    {
        BeginActiveSpan();
        _state = DownloadState.Running;
        Completion = RunAndTrackAsync(run);
    }

    private async Task RunAndTrackAsync(Func<CancellationToken, Task> run)
    {
        try
        {
            await run(CancellationTokenSource.Token);
            _state = DownloadState.Completed;
        }
        catch (OperationCanceledException)
        {
            _state = DownloadState.Cancelled;
            throw;
        }
        catch
        {
            _state = DownloadState.Failed;
            throw;
        }
        finally
        {
            EndActiveSpan();
            ReportProgress(force: true);
        }
    }

    internal void Log(string message)
    {
        Serilog.Log.Information("[{Destination}] {Message}", DestinationPath, message);
        LogMessage?.Invoke(this, message);
    }

    /// <summary>Same as <see cref="Log"/> but never raised as a user-facing <see cref="LogMessage"/>
    /// event - for high-frequency detail (e.g. per-attempt Polly retry warnings) that's worth
    /// keeping in the log file for diagnosis but isn't actionable enough to surface as a toast,
    /// and would otherwise spam the UI with one notification per retried request.</summary>
    internal void LogDiagnostic(string message) =>
        Serilog.Log.Information("[{Destination}] {Message}", DestinationPath, message);

    /// <summary>Establishes the chunk layout (index, byte range, initial Pending status) before
    /// any chunk task starts writing. Called by <see cref="Downloader"/>
    /// with one entry per concurrent Range chunk, or with a single whole-file entry when the
    /// server doesn't support Range requests.</summary>
    internal void InitializeChunks(IReadOnlyList<(long Start, long End)> ranges)
    {
        var trackers = new ChunkTracker[ranges.Count];
        for (var i = 0; i < ranges.Count; i++)
            trackers[i] = new ChunkTracker(ranges[i].Start, ranges[i].End);
        _chunkTrackers = trackers;
        // Non-zero only when a ranged attempt is abandoned for a single stream (see Downloader).
        Interlocked.Exchange(ref _bytesDownloaded, 0);
        ReportProgress(force: true);
    }

    /// <summary>Same as <see cref="InitializeChunks"/>, but seeded from a previously-persisted
    /// <c>.avadm</c> footer so a resumed download's progress (and any chunks already fully
    /// downloaded) is visible immediately, rather than starting every chunk back at 0/Pending.</summary>
    internal void InitializeChunksFromFooter(IReadOnlyList<ChunkFooterData> chunks)
    {
        var trackers = new ChunkTracker[chunks.Count];
        long seededTotal = 0;
        for (var i = 0; i < chunks.Count; i++)
        {
            trackers[i] = new ChunkTracker(chunks[i].Start, chunks[i].End, chunks[i].BytesDownloaded, chunks[i].Status);
            seededTotal += chunks[i].BytesDownloaded;
        }
        _chunkTrackers = trackers;
        Interlocked.Exchange(ref _bytesDownloaded, seededTotal);
        ReportProgress(force: true);
    }

    internal void SetChunkStatus(int chunkIndex, ChunkStatus status)
    {
        _chunkTrackers[chunkIndex].SetStatus(status);
        ReportProgress(force: true);
    }

    /// <summary>Backfills the real size once a download that started with an unknown
    /// <see cref="TotalBytes"/> (no <c>Content-Length</c> header - see <see cref="Downloader"/>'s
    /// unknown-size fallback) finishes and the true byte count is finally known. Updates both the
    /// aggregate total and the sole chunk's end byte together so a UI showing "???" while the
    /// download runs flips to a real size/100% on completion rather than staying unknown forever.</summary>
    internal void FinalizeUnknownSizeDownload(long finalTotalBytes)
    {
        TotalBytes = finalTotalBytes;
        if (_chunkTrackers.Length > 0)
            _chunkTrackers[0].SetEnd(finalTotalBytes - 1);
        ReportProgress(force: true);
    }

    /// <summary>Records bytes written for one chunk and folds them into the download's overall
    /// total in a single call, so per-chunk and aggregate progress never drift apart.</summary>
    internal void AddChunkBytesDownloaded(int chunkIndex, int byteCount)
    {
        _chunkTrackers[chunkIndex].AddBytes(byteCount);
        Interlocked.Add(ref _bytesDownloaded, byteCount);
        ReportProgress();
    }

    /// <summary>Overwrites one chunk's downloaded-byte count outright rather than adding to it,
    /// keeping the aggregate total consistent via the delta. Used when a non-resumable attempt
    /// (no Range support) restarts from byte 0 - e.g. after a pause - so bytes credited by the
    /// abandoned attempt don't linger and make progress run ahead of what's actually on disk.</summary>
    internal void SetChunkBytesDownloaded(int chunkIndex, long value)
    {
        var previous = _chunkTrackers[chunkIndex].SetBytes(value);
        Interlocked.Add(ref _bytesDownloaded, value - previous);
        ReportProgress(force: true);
    }

    /// <summary>Every parallel chunk task calls this on its own thread as it writes bytes, so
    /// the throttle check and the snapshot-plus-invoke below are serialized under a lock rather
    /// than left to race: without it, two concurrent callers can each read <see cref="BytesDownloaded"/>
    /// at slightly different moments and then invoke/post their (differently-sized) snapshots in
    /// whichever order the thread scheduler happens to run them, which can deliver a smaller,
    /// stale total to subscribers after a larger one already arrived - visible as the UI's
    /// progress bar momentarily jumping back. Serializing snapshot-capture-and-invoke here means
    /// each subscriber notification always reflects a state at least as recent as the previous
    /// one.</summary>
    internal void ReportProgress(bool force = false)
    {
        if (ProgressChanged is null && ChunksChanged is null)
            return;

        lock (_progressReportLock)
        {
            var now = Stopwatch.GetTimestamp();
            if (!force)
            {
                var last = Interlocked.Read(ref _lastProgressReportTimestamp);
                if (last != 0 && Stopwatch.GetElapsedTime(last, now) < ProgressReportInterval)
                    return;
            }
            Interlocked.Exchange(ref _lastProgressReportTimestamp, now);

            ProgressChanged?.Invoke(this, new DownloadProgress(State, BytesDownloaded, TotalBytes, _speedTracker.AddSample(BytesDownloaded)));
            ChunksChanged?.Invoke(this, Chunks);
        }
    }

    /// <summary>Mutable per-chunk state, updated concurrently by that chunk's own download task
    /// (never by any other chunk's task). The byte range is fixed at construction; only bytes
    /// downloaded and status change afterward, both via lock-free atomics so reading a snapshot
    /// (<see cref="ToSnapshot"/>) never blocks the writer.</summary>
    private sealed class ChunkTracker(long start, long end, long initialBytesDownloaded = 0, ChunkStatus initialStatus = ChunkStatus.Pending)
    {
        private readonly SpeedTracker _speedTracker = new();
        private long _end = end;
        private long _bytesDownloaded = initialBytesDownloaded;
        private volatile int _status = (int)initialStatus;

        public void AddBytes(int count) => Interlocked.Add(ref _bytesDownloaded, count);
        public long SetBytes(long value) => Interlocked.Exchange(ref _bytesDownloaded, value);
        public void SetStatus(ChunkStatus status) => _status = (int)status;

        /// <summary>Corrects the end byte once it becomes known - see
        /// <see cref="FinalizeUnknownSizeDownload"/>. The byte range is otherwise fixed at
        /// construction; this is the one exception.</summary>
        public void SetEnd(long value) => Interlocked.Exchange(ref _end, value);

        public ChunkProgress ToSnapshot(int index)
        {
            var bytes = Interlocked.Read(ref _bytesDownloaded);
            return new(index, start, Interlocked.Read(ref _end), bytes, (ChunkStatus)_status, _speedTracker.AddSample(bytes));
        }
    }
}
