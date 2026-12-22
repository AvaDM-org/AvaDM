using System.Collections.Concurrent;
using System.Diagnostics;

namespace AvaDM.Core;

// Opening the database, and keeping its rows in step with the live downloads.
public sealed partial class DownloadManager
{
    private readonly SemaphoreSlim _initLock = new(1, 1);

    /// <summary>Every handle's "fully finalized" task (persisted its terminal state, removed
    /// itself from <see cref="_activeHandles"/>, and - for a Failed handle - decided on
    /// auto-retry), keyed by download id. Populated synchronously in <see cref="SyncToRepository"/>
    /// the moment a handle is registered, so it's always present the instant
    /// <see cref="GetActiveHandle"/> can return that handle - unlike awaiting the handle's own
    /// <see cref="DownloadHandle.Completion"/> directly, which only waits for the transfer to stop,
    /// not for <see cref="FinalizeDownloadAsync"/> (a separate, unawaited continuation on that same
    /// task) to actually run. A caller that cancels a stale handle and then persists a *different*
    /// state for the same id needs to await this, not just Completion - otherwise the stale
    /// handle's own terminal-state write can land after the caller's, silently reverting it. See
    /// AddDownloadAsync's stale-handle-replacement step.</summary>
    private readonly ConcurrentDictionary<Guid, Task> _pendingFinalizations = new();

    private bool _initialized;

    /// <summary>Wires a freshly-started handle's events to the repository, throttled independently
    /// of the handle's own ~100ms UI progress cadence - SQLite is single-writer, so this must not
    /// fire on every progress tick.</summary>
    private void SyncToRepository(Guid id, DownloadHandle handle)
    {
        long lastDbWriteTimestamp = 0;
        handle.ProgressChanged += (_, progress) =>
        {
            // Unthrottled, unlike the DB write below: pausing frees this handle's concurrency
            // slot, and a queued download waiting on that slot shouldn't have to wait out the
            // same 3-second window the DB write throttles on. ProgressChanged only fires once per
            // Pause() call (no further progress ticks arrive while paused), so this can't fire
            // repeatedly for one pause.
            if (progress.State == DownloadState.Paused)
                _ = AdmitQueuedDownloadsAsync();

            var now = Stopwatch.GetTimestamp();
            var last = Interlocked.Read(ref lastDbWriteTimestamp);
            if (last != 0 && Stopwatch.GetElapsedTime(last, now) < TimeSpan.FromSeconds(3))
                return;
            Interlocked.Exchange(ref lastDbWriteTimestamp, now);

            _ = _repository.UpdateProgressAsync(id, progress.State, progress.BytesDownloaded, progress.TotalBytes)
                .ContinueWith(
                    t => handle.Log($"DB update failed: {t.Exception?.GetBaseException().Message}"),
                    TaskContinuationOptions.OnlyOnFaulted);
        };

        // Runs regardless of throttling and regardless of success/failure/cancellation, so the
        // terminal state is always recorded even if the last throttled write is stale. The
        // ContinueWith call itself - not its completion - is what has to happen synchronously
        // here: it hands back a Task immediately, which is stored in _pendingFinalizations before
        // this method returns, so that dictionary entry can never race a caller looking it up via
        // GetActiveHandle right after (see that field's doc comment).
        var finalizeTask = handle.Completion.ContinueWith(async t =>
        {
            // Reading Exception is what marks a faulted antecedent "observed" - without it, the
            // fault sits unobserved until the GC finalizes the Task, and the runtime rethrows it
            // on the finalizer thread, which the global TaskScheduler.UnobservedTaskException
            // handler then logs as an alarming "Unobserved task exception" even though the
            // failure is already handled cleanly below via handle.State.
            if (t.Exception is not null)
                handle.Log($"Download failed: {ProxyErrors.Describe(t.Exception.InnerException) ?? t.Exception.GetBaseException().Message}");

            // FinalizeDownloadAsync catches and logs its own exceptions - it won't fault this.
            await FinalizeDownloadAsync(id, handle);
        }).Unwrap();

        _pendingFinalizations[id] = finalizeTask;
        _ = finalizeTask.ContinueWith(_ =>
            // Conditional remove: don't delete a newer entry a resumed download for this same id
            // has since installed - same reasoning as _activeHandles' own conditional remove in
            // FinalizeDownloadAsync.
            ((ICollection<KeyValuePair<Guid, Task>>)_pendingFinalizations).Remove(new(id, finalizeTask)));
    }

    private async Task FinalizeDownloadAsync(Guid id, DownloadHandle handle)
    {
        Guid? queueId = _handleQueues.TryGetValue(id, out var handleQueue) ? handleQueue : null;
        try
        {
            await _repository.UpdateProgressAsync(id, handle.State, handle.BytesDownloaded, handle.TotalBytes);
            await _repository.RecordRunEndedAsync(id, handle.ActiveTime, handle.State == DownloadState.Completed, handle.Chunks.Count);
        }
        catch (Exception ex)
        {
            handle.Log($"DB update failed: {ex.GetBaseException().Message}");
        }

        // Before the handle is dropped below: a schedule or queue-finished check in between would
        // otherwise find neither a handle nor a waiting retry and take the queue for done.
        var retry = handle.State == DownloadState.Failed ? RegisterAutoRetry(id, handle) : null;

        // Conditional remove: if AddDownloadAsync has already raced in a replacement handle
        // for this id (see its stale-handle guard) by the time this finally runs, a plain
        // TryRemove(id) would delete that newer entry out from under it rather than this
        // (now-stale) one.
        if (((ICollection<KeyValuePair<Guid, DownloadHandle>>)_activeHandles).Remove(new(id, handle)))
        {
            _handleQueues.TryRemove(id, out _);
            _startNowRequested.TryRemove(id, out _);
        }

        if (retry is not null)
            _ = RunAutoRetryAsync(id, handle, retry);

        // A finalization that leads to a retry is not the end of anything: the retry's own finalization does
        // the check. Checking here as well could run after the retry has already ended and been followed by
        // another one, and raise the event in the gap between two attempts.
        if (queueId is { } finishedQueue && retry is null && !_requeuing.ContainsKey(id))
            await RaiseQueueFinishedIfDoneAsync(finishedQueue);

        // A terminal handle always frees its slot, also while its own retry is waiting.
        _ = AdmitQueuedDownloadsAsync();
    }

    /// <summary>Runs the real initialization exactly once per <see cref="DownloadManager"/>
    /// instance (the double-checked <c>_initialized</c> flag guarantees that), and - only for
    /// whichever caller was the one to actually perform it - follows up with
    /// <see cref="ResumeAllInterruptedAsync"/> when <see cref="DownloadSettings.AutoResumeDownloadsOnStartup"/>
    /// is on. Every other concurrent caller returns before reaching that point, so it can't run
    /// twice; a caller that returns early may occasionally observe repository state fractionally
    /// ahead of the resume-all pass completing, which is fine - nothing here promises otherwise, and
    /// the UI already reconciles against the repository on its own poll.</summary>
    private async Task EnsureInitializedAsync()
    {
        if (_initialized)
            return;

        await _initLock.WaitAsync();
        try
        {
            if (_initialized)
                return;
            await _repository.InitializeAsync();
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }

        if (_settings.AutoResumeDownloadsOnStartup)
            await ResumeAllInterruptedAsync();
    }
}
