using System.Collections.Concurrent;

namespace AvaDM.Core;

// Which downloads may run right now: the global and per-queue limits, and starting and re-queuing downloads by them.
public sealed partial class DownloadManager
{
    /// <summary>Options a still-<see cref="DownloadState.Queued"/> row was originally added/resumed
    /// with, kept only in memory until <see cref="AdmitQueuedDownloadsAsync"/> starts it - not
    /// persisted, so a row still queued across an app restart falls back to default options when
    /// it finally starts. The one exception is the per-download speed limit, which lives in the
    /// download record (<see cref="DownloadRecord.SpeedLimitBytesPerSecond"/>) and always
    /// overrides whatever is held here.</summary>
    private readonly ConcurrentDictionary<Guid, DownloadOptions?> _queuedOptions = new();

    /// <summary>Which queue each live handle counts against. Written (under
    /// <see cref="_admissionLock"/>) before the handle goes into <see cref="_activeHandles"/> and
    /// removed with it, so a per-queue running count never sees a handle with no queue.</summary>
    private readonly ConcurrentDictionary<Guid, Guid> _handleQueues = new();

    /// <summary>Downloads the user explicitly started now (<see cref="StartNowAsync"/>, or an add
    /// with <c>startNow</c>): admitted ahead of everything else, exempt from their queue's cap and
    /// open/enabled state (never from the global cap), and never bumped by a per-queue cap
    /// enforcement. In memory only; cleared when the download's handle finalizes or it is removed.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _startNowRequested = new();

    /// <summary>Ids being stopped by <see cref="RequeueRunningAsync"/>: their cancellation is not a
    /// download ending, so finalizing them must not raise <see cref="QueueFinished"/>.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _requeuing = new();

    /// <summary>Serializes every decision that reads-then-acts on "how many downloads are running
    /// right now" - <see cref="AddDownloadAsync"/>'s own start-or-queue check and
    /// <see cref="AdmitQueuedDownloadsAsync"/>'s draining loop - so two callers racing each other
    /// (e.g. several <see cref="AddDownloadAsync"/> calls in quick succession, or an admission pass
    /// running at the same moment as a new add) can never both see a free slot and both take it,
    /// running the process over <see cref="DownloadSettings.DefaultMaxConcurrentDownloads"/>.</summary>
    private readonly SemaphoreSlim _admissionLock = new(1, 1);

    private int RunningHandleCount() => _activeHandles.Values.Count(h => h.State == DownloadState.Running);

    private int RunningInQueue(Guid queueId) =>
        _activeHandles.Count(kv => kv.Value.State == DownloadState.Running && _handleQueues.TryGetValue(kv.Key, out var q) && q == queueId);

    /// <summary>The admission rule, called with <see cref="_admissionLock"/> held: there must be
    /// room under the global cap, and - unless <paramref name="force"/> (a "start now") - the
    /// download's queue must be enabled and under its own cap. A forced start still respects the
    /// global cap.</summary>
    private bool CanStart(QueueRecord queue, bool force)
    {
        if (RunningHandleCount() >= _settings.DefaultMaxConcurrentDownloads)
            return false;
        if (force)
            return true;
        return IsQueueOpen(queue) && (queue.MaxConcurrent is not { } cap || RunningInQueue(queue.Id) < cap);
    }

    /// <summary>Whether a queue may start downloads right now: enabled, and - if it has a schedule -
    /// inside its window (or, with no stop time, in the window opened by its latest start).</summary>
    private bool IsQueueOpen(QueueRecord queue)
    {
        if (!queue.Enabled)
            return false;
        if (!QueueSchedule.HasSchedule(queue))
            return true;
        if (queue.StopTime is not null)
            return QueueSchedule.IsInsideTimedWindow(queue, _timeProvider.GetUtcNow(), _timeProvider.LocalTimeZone);
        return _openLatch.ContainsKey(queue.Id);
    }

    /// <summary>Starts a transfer and registers it as active only if there's room under
    /// <see cref="DownloadSettings.DefaultMaxConcurrentDownloads"/> right now, returning
    /// <c>null</c> instead of a handle when there isn't (after persisting the row as
    /// <see cref="DownloadState.Queued"/> via <paramref name="persistAsync"/>). A
    /// <see cref="DownloadState.Paused"/> handle doesn't count against the limit - pausing frees
    /// its slot for a queued download to start, and it only reclaims one for itself the next time
    /// it's resumed.
    ///
    /// The count-check, <paramref name="persistAsync"/> call, <see cref="Downloader.StartDownload"/>
    /// call, and <c>_activeHandles</c> registration all happen under one <see cref="_admissionLock"/>
    /// acquisition, in that order. Two things depend on that:
    /// <list type="bullet">
    /// <item>Registration used to happen afterward, back in the caller, outside the lock. That gap
    /// let a concurrent <see cref="AdmitQueuedDownloadsAsync"/> pass (triggered by some unrelated
    /// pause or completion elsewhere) run in between: it would count this brand-new handle as not
    /// yet running (it wasn't in <c>_activeHandles</c> yet) and see this same download's row still
    /// reading its old state in the repository (that write hadn't happened yet either), and admit
    /// it a second time - starting a second <see cref="DownloadHandle"/> for the same id, both
    /// writing the same <c>.avadm</c> file concurrently.</item>
    /// <item><paramref name="persistAsync"/> is called for Running *before* <see cref="Downloader.StartDownload"/>,
    /// not after. <c>StartDownload</c> returns a "hot" handle that's already transferring - for a
    /// download that fails (or completes) near-instantly, its own terminal-state write from
    /// <see cref="FinalizeDownloadAsync"/> could otherwise race the "just started, mark Running"
    /// write for the exact same id, with no guarantee which one actually lands last. Persisting
    /// Running strictly before the handle exists at all means that write always happens-before
    /// anything the handle itself could ever write, by construction.</item>
    /// </list>
    /// Together, these are how a download ended up marked Completed while its actual bytes on
    /// disk were incomplete/corrupted and un-resumable (first bullet), and separately how a
    /// download that failed immediately could get stuck permanently showing Running (second
    /// bullet) - both found via manual testing of #25.</summary>
    private async Task<DownloadHandle?> TryStartHandleAsync(
        Guid id, Uri uri, string resolvedPath, DownloadOptions? options, Func<DownloadState, Task> persistAsync,
        Guid queueId, bool startNow)
    {
        await _admissionLock.WaitAsync();
        try
        {
            var queue = await _repository.GetQueueByIdAsync(queueId)
                ?? await _repository.GetQueueByIdAsync(QueueRecord.MainQueueId)
                ?? throw new InvalidOperationException("The default queue is missing from the database.");

            if (!CanStart(queue, startNow))
            {
                await persistAsync(DownloadState.Queued);
                if (startNow)
                    _startNowRequested[id] = 0; // the global cap was full: next in line for a slot
                return null;
            }

            await persistAsync(DownloadState.Running);
            await _repository.MarkStartedAsync(id);
            CancelPendingAutoRetry(id); // started some other way (e.g. Resume in the Add dialog)
            if (startNow)
                _startNowRequested[id] = 0;
            var handle = _downloader.StartDownload(uri, resolvedPath, options);
            _handleQueues[id] = queue.Id;
            _queueRanSinceFinished[queue.Id] = 0;
            _activeHandles[id] = handle;
            SyncToRepository(id, handle);
            return handle;
        }
        finally
        {
            _admissionLock.Release();
        }
    }

    /// <summary>Starts as many <see cref="DownloadState.Queued"/> rows, in <c>QueueOrder</c>, as
    /// there's room for under <see cref="DownloadSettings.DefaultMaxConcurrentDownloads"/>. This
    /// and <see cref="AddDownloadAsync"/>'s own fast path (via <see cref="TryStartHandleAsync"/>)
    /// are the only places that ever call <see cref="Downloader.StartDownload"/> - so every event
    /// that can free or add a slot funnels through one of the two: a download finishing, failing,
    /// or being cancelled and a running download being paused call this method (see
    /// <see cref="FinalizeDownloadAsync"/> and the pause branch in <see cref="SyncToRepository"/>);
    /// a settings change to the concurrency limit, a queue reorder, or a bulk/manual resume are
    /// expected to call this too. Public because those last three are driven from outside this
    /// class (the Settings page, a queue-reorder action, <see cref="ResumeAllInterruptedAsync"/>).</summary>
    public async Task AdmitQueuedDownloadsAsync()
    {
        await EnsureInitializedAsync();
        await _admissionLock.WaitAsync();
        try
        {
            if (RunningHandleCount() >= _settings.DefaultMaxConcurrentDownloads)
                return;

            var queues = (await _repository.GetQueuesAsync()).ToDictionary(q => q.Id);
            var main = queues[QueueRecord.MainQueueId];

            // Priority across queues: explicit "start now" requests first, then queues in their list
            // order (so when the global cap is scarce, earlier queues win), then position in the queue.
            var queued = (await _repository.GetAllAsync())
                .Where(r => r.State == DownloadState.Queued)
                .OrderBy(r => _startNowRequested.ContainsKey(r.Id) ? 0 : 1)
                .ThenBy(r => queues.GetValueOrDefault(r.QueueId, main).SortOrder)
                .ThenBy(r => r.QueueOrder)
                .ToList();

            foreach (var record in queued)
            {
                if (RunningHandleCount() >= _settings.DefaultMaxConcurrentDownloads)
                    break;

                // Defensive: never start a second handle for an id that already has a live one.
                // _activeHandles is the true "what's actually running right now" source of truth;
                // the repository is a lagging mirror of it and can briefly still say Queued for a
                // download another in-flight call just started (see TryStartHandleAsync's doc
                // comment for the exact race this guards against).
                if (_activeHandles.ContainsKey(record.Id))
                    continue;

                var queue = queues.GetValueOrDefault(record.QueueId, main);
                if (!CanStart(queue, _startNowRequested.ContainsKey(record.Id)))
                    continue;

                _queuedOptions.TryRemove(record.Id, out var queuedOptions);
                var options = (queuedOptions ?? new DownloadOptions()) with
                {
                    InitialSpeedLimitBytesPerSecond = record.SpeedLimitBytesPerSecond,
                };
                // Persisted before starting the (immediately "hot") handle, not after - see
                // TryStartHandleAsync's doc comment for why a fast-failing/fast-completing
                // download could otherwise race this write with its own terminal-state one.
                await _repository.UpdateStateAsync(record.Id, DownloadState.Running);
                await _repository.MarkStartedAsync(record.Id);
                var handle = _downloader.StartDownload(new Uri(record.Uri), record.DestinationPath, options);
                _handleQueues[record.Id] = queue.Id;
                _queueRanSinceFinished[queue.Id] = 0;
                _activeHandles[record.Id] = handle;
                // A SetDownloadSpeedLimitAsync that landed between reading the record and
                // registering the handle wrote the DB but found no handle to update; pick it up.
                if (await _repository.GetByIdAsync(record.Id) is { } fresh
                    && fresh.SpeedLimitBytesPerSecond != handle.SpeedLimitBytesPerSecond)
                    handle.SetSpeedLimit(fresh.SpeedLimitBytesPerSecond);
                SyncToRepository(record.Id, handle);
            }
        }
        finally
        {
            _admissionLock.Release();
        }
    }

    /// <summary>Re-queues (not merely pauses) however many currently-Running downloads are
    /// needed to bring the running count back to (or under)
    /// <see cref="DownloadSettings.DefaultMaxConcurrentDownloads"/> - the counterpart to
    /// <see cref="AdmitQueuedDownloadsAsync"/> for when the limit is *lowered* below what's
    /// already running, which that method alone never addresses (it only ever admits more, never
    /// backs off existing ones). A no-op if nothing is currently over the limit.
    ///
    /// Deliberately re-queues rather than pauses: a paused download only starts again once the
    /// user manually resumes it, whereas a download bumped by a *lowered limit* should pick back
    /// up on its own the moment room exists again, exactly like anything else waiting its turn -
    /// the user didn't ask for it to stop, the limit just changed.
    ///
    /// When there's more to bump than room to cut, the downloads with the highest
    /// <c>QueueOrder</c> (i.e. added or re-queued most recently) go first, leaving whichever have
    /// been running the longest untouched - an arbitrary but deterministic and stable tie-break,
    /// consistent with the FIFO ordering the queue already uses everywhere else.</summary>
    public async Task EnforceConcurrencyLimitAsync()
    {
        await EnsureInitializedAsync();
        await _admissionLock.WaitAsync();
        try
        {
            var runningHandles = _activeHandles
                .Where(kv => kv.Value.State == DownloadState.Running)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            if (runningHandles.Count == 0)
                return;

            var queues = (await _repository.GetQueuesAsync()).ToDictionary(q => q.Id);
            var records = (await _repository.GetAllAsync())
                .Where(r => runningHandles.ContainsKey(r.Id))
                .ToList();

            var toRequeue = new List<DownloadRecord>();

            // Per-queue caps first. A "start now" download is exempt: it is over its queue's cap on purpose.
            foreach (var group in records.GroupBy(r => _handleQueues.GetValueOrDefault(r.Id, r.QueueId)))
            {
                if (!queues.TryGetValue(group.Key, out var queue) || queue.MaxConcurrent is not { } cap)
                    continue;

                var excess = group.Count() - cap;
                if (excess > 0)
                    toRequeue.AddRange(group
                        .Where(r => !_startNowRequested.ContainsKey(r.Id))
                        .OrderByDescending(r => r.QueueOrder)
                        .Take(excess));
            }

            // Then the global cap, over whatever is left running.
            var remaining = records.Except(toRequeue).ToList();
            var globalExcess = remaining.Count - _settings.DefaultMaxConcurrentDownloads;
            if (globalExcess > 0)
                toRequeue.AddRange(remaining.OrderByDescending(r => r.QueueOrder).Take(globalExcess));

            await RequeueRunningAsync(toRequeue, runningHandles);
        }
        finally
        {
            _admissionLock.Release();
        }
    }

    /// <summary>Stops each of <paramref name="records"/>' running handles and puts its row back to
    /// <see cref="DownloadState.Queued"/>, keeping the progress already on disk so it resumes where it
    /// left off. Caller holds <see cref="_admissionLock"/>.</summary>
    private async Task RequeueRunningAsync(IEnumerable<DownloadRecord> records, IReadOnlyDictionary<Guid, DownloadHandle> runningHandles)
    {
        foreach (var record in records)
        {
            var handle = runningHandles[record.Id];
            _requeuing[record.Id] = 0;
            handle.Cancel();

            // Awaits the handle's full finalization, not just its Completion task - same
            // reasoning as AddDownloadAsync's stale-handle-replacement step: without this, the
            // handle's own terminal-state write (Cancelled) could land after this method's own
            // Queued write below and silently revert it.
            if (_pendingFinalizations.TryGetValue(record.Id, out var pendingFinalize))
            {
                try
                {
                    await pendingFinalize;
                }
                catch
                {
                    // FinalizeDownloadAsync already catches and logs its own exceptions.
                }
            }

            // UpdateStateAsync only touches State - the real BytesDownloaded/TotalBytes the
            // cancelled handle just persisted (via its own finalize, awaited above) stays
            // intact, so this download resumes from exactly where it left off once re-admitted.
            await _repository.UpdateStateAsync(record.Id, DownloadState.Queued);
            _requeuing.TryRemove(record.Id, out _);
        }
    }

    /// <summary>"Start now" for a waiting download: puts it at the front of its queue and ahead of
    /// every other queued download, and lets it start regardless of its queue's cap or enabled
    /// state. It still respects the global cap - if that is full it is next in line for a slot.
    /// Returns <c>false</c> if the download isn't queued (or held with <see cref="PauseQueuedDownloadAsync"/>);
    /// <c>true</c> if it is already running.</summary>
    public async Task<bool> StartNowAsync(Guid id)
    {
        await EnsureInitializedAsync();

        var record = await _repository.GetByIdAsync(id);
        if (record is null)
            return false;
        if (GetActiveHandle(id) is not null)
            return true;
        if (record.State is not (DownloadState.Queued or DownloadState.QueuedPaused))
            return false;

        _startNowRequested[id] = 0;
        if (record.State == DownloadState.QueuedPaused)
            await _repository.UpdateStateAsync(id, DownloadState.Queued);
        await _repository.MoveDownloadToFrontAsync(id);
        await AdmitQueuedDownloadsAsync();
        return true;
    }

    /// <summary>Bulk-resumes every download left <see cref="DownloadState.Pending"/>,
    /// <see cref="DownloadState.Running"/>, <see cref="DownloadState.Paused"/>, or
    /// <see cref="DownloadState.Queued"/> by a previous process - i.e. every row with no live
    /// handle in this one, which is exactly what the UI shows with its derived "Interrupted"
    /// status. Flips each straight to <see cref="DownloadState.Queued"/>, preserving its
    /// <c>QueueOrder</c> so a download's place in line survives the round trip, then runs one
    /// <see cref="AdmitQueuedDownloadsAsync"/> pass. Backs both the manual "Resume downloads" UI
    /// action and <see cref="DownloadSettings.AutoResumeDownloadsOnStartup"/> (see
    /// <see cref="EnsureInitializedAsync"/>), so there's one code path for both instead of two.</summary>
    public async Task ResumeAllInterruptedAsync()
    {
        await EnsureInitializedAsync();

        var interrupted = (await _repository.GetAllAsync())
            .Where(r => r.State is DownloadState.Pending or DownloadState.Running or DownloadState.Paused or DownloadState.Queued)
            .Where(r => GetActiveHandle(r.Id) is null);

        foreach (var record in interrupted)
            await _repository.UpdateStateAsync(record.Id, DownloadState.Queued);

        await AdmitQueuedDownloadsAsync();
    }

    /// <summary>Holds a still-<see cref="DownloadState.Queued"/> download back from admission
    /// until explicitly resumed - the queued equivalent of pausing a running download. No handle
    /// exists yet, so there's nothing to call <see cref="DownloadHandle.Pause"/> on; this is a
    /// plain state flip to <see cref="DownloadState.QueuedPaused"/>, which
    /// <see cref="AdmitQueuedDownloadsAsync"/>'s scan simply never selects. A no-op (returns
    /// <c>false</c>) if the row isn't currently <see cref="DownloadState.Queued"/>.</summary>
    public async Task<bool> PauseQueuedDownloadAsync(Guid id)
    {
        await EnsureInitializedAsync();

        var record = await _repository.GetByIdAsync(id);
        if (record is null || record.State != DownloadState.Queued)
            return false;

        await _repository.UpdateStateAsync(id, DownloadState.QueuedPaused);
        return true;
    }
}
