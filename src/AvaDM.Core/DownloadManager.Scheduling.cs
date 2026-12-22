using System.Collections.Concurrent;
using System.Diagnostics;

namespace AvaDM.Core;

// Scheduled and run-once queues: the loop that opens and closes them.
public sealed partial class DownloadManager
{
    /// <summary>Queues without a stop time whose window is currently open ("opens at the start time,
    /// stays open until the queue runs out of work"). In memory: a restart re-derives it from the
    /// latest start time (a late start), see <see cref="EvaluateSchedulesAsync"/>.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _openLatch = new();

    /// <summary>When each latch-style queue was last evaluated, so a start time crossed since then
    /// (even across a sleep or clock jump) opens its window exactly once.</summary>
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastScheduleEvaluation = new();

    private CancellationTokenSource? _scheduleCts;
    private Task? _scheduleLoop;
    private readonly object _scheduleLoopLock = new();

    /// <summary>Longest the schedule loop sleeps between evaluations. State is recomputed from the
    /// clock on every wake (level-triggered), so a wall-clock jump or a sleep/resume is corrected
    /// within this long even though the loop otherwise wakes exactly at the next open/close.</summary>
    private static readonly TimeSpan MaxScheduleWake = TimeSpan.FromMinutes(1);

    /// <summary>Schedules a download to start once at <paramref name="scheduledStartAtUtc"/>: creates a
    /// run-once queue for that local date and time (minute precision, rounded down) and adds the
    /// download to it through <see cref="AddDownloadAsync"/>, so conflict handling, admission and the
    /// concurrency limits are exactly those of any queued download. The queue is named after the
    /// file, shows up in <see cref="GetQueuesAsync"/>, and is removed again by
    /// <see cref="EvaluateSchedulesAsync"/> once its run has passed and nothing in it is unfinished. If
    /// the add is refused (a conflict, say) the queue is not left behind. A time already in the past
    /// starts the download on the next schedule evaluation.</summary>
    public async Task<AddDownloadResult> ScheduleDownloadAsync(
        Uri uri, string? destinationPath, DateTime scheduledStartAtUtc, DownloadOptions? options = null, ConflictResolution? resolution = null)
    {
        var results = await ScheduleDownloadsAsync([new ScheduledDownload(uri, destinationPath, options, resolution)], scheduledStartAtUtc);
        return results[0];
    }

    /// <summary>Like <see cref="ScheduleDownloadAsync"/> for several downloads at once: they all go into
    /// <b>one</b> run-once queue (named <c>Scheduled: &lt;first file&gt;</c>, plus <c>" + N more"</c> when there
    /// are several), so a bulk import doesn't leave a queue per link. Returns one result per item, in order.
    /// Each add is independent: one that is refused (a conflict, say) doesn't stop the others. The queue is
    /// removed again if none of them was added.</summary>
    public async Task<IReadOnlyList<AddDownloadResult>> ScheduleDownloadsAsync(
        IReadOnlyList<ScheduledDownload> downloads, DateTime scheduledStartAtUtc)
    {
        ArgumentNullException.ThrowIfNull(downloads);
        if (downloads.Count == 0)
            return [];

        await EnsureInitializedAsync();

        var due = TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(scheduledStartAtUtc, DateTimeKind.Utc)), _timeProvider.LocalTimeZone);
        var name = "Scheduled: " + Path.GetFileName(ResolvePath(downloads[0].Uri, downloads[0].DestinationPath));
        if (downloads.Count > 1)
            name += $" + {downloads.Count - 1} more";

        var queue = await CreateQueueAsync(name);
        await _repository.UpdateQueueAsync(queue with
        {
            RunOnceDate = DateOnly.FromDateTime(due.DateTime),
            StartTime = new TimeOnly(due.Hour, due.Minute),
        });

        var results = new List<AddDownloadResult>(downloads.Count);
        try
        {
            foreach (var download in downloads)
                results.Add(await AddDownloadAsync(download.Uri, download.DestinationPath, download.Options, download.Resolution, queue.Id));
        }
        catch
        {
            // Nothing is left half-scheduled: a queue with no downloads is just removed.
            if (!results.Any(r => r.Success))
                await _repository.DeleteQueueAsync(queue.Id);
            throw;
        }

        if (!results.Any(r => r.Success))
        {
            await _repository.DeleteQueueAsync(queue.Id);
            return results;
        }

        await EvaluateSchedulesAsync(); // a time already past opens the queue now
        return results;
    }

    /// <summary>Starts the background loop that opens and closes scheduled queues. Idempotent. Call
    /// once at application launch: schedules only act while this is running, and starting it also
    /// gives a late start - a queue that is inside its window when AvaDM launches begins its
    /// waiting downloads straight away; a window that fully passed while the app was closed is skipped.</summary>
    public void StartScheduling()
    {
        lock (_scheduleLoopLock)
        {
            if (_scheduleLoop is not null)
                return;

            _scheduleCts = new CancellationTokenSource();
            var ct = _scheduleCts.Token;
            _scheduleLoop = Task.Run(() => RunScheduleLoopAsync(ct));
        }
    }

    private async Task RunScheduleLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                await EvaluateSchedulesAsync();
                delay = await NextScheduleWakeAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A failed evaluation (e.g. a locked database) must not end scheduling for good.
                Trace.TraceError($"Queue schedule evaluation failed: {ex}");
                delay = MaxScheduleWake;
            }

            try
            {
                await Task.Delay(delay, _timeProvider, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<TimeSpan> NextScheduleWakeAsync()
    {
        var now = _timeProvider.GetUtcNow();
        var zone = _timeProvider.LocalTimeZone;
        var next = (await _repository.GetQueuesAsync())
            .Where(q => q.Enabled)
            .Select(q => QueueSchedule.NextTransition(q, now, zone))
            .Where(t => t is not null)
            .Min();

        if (next is null)
            return MaxScheduleWake;

        var wait = next.Value - now;
        return wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > MaxScheduleWake ? MaxScheduleWake : wait;
    }

    /// <summary>Brings every queue in line with the clock: opens the window of a no-stop queue whose
    /// start time passed, closes one that ran out of work, sends the running downloads of any closed
    /// or disabled queue back to the queue (start-now ones excepted), then admits whatever may now
    /// start. Level-triggered - it recomputes from the current time, so calling it more often, or
    /// after a sleep or clock change, is always safe.</summary>
    public async Task EvaluateSchedulesAsync()
    {
        await EnsureInitializedAsync();

        var now = _timeProvider.GetUtcNow();
        var zone = _timeProvider.LocalTimeZone;
        var queues = await _repository.GetQueuesAsync();
        var records = await _repository.GetAllAsync();

        foreach (var queue in queues)
        {
            if (!queue.Enabled || !QueueSchedule.HasSchedule(queue) || queue.StopTime is not null)
            {
                _openLatch.TryRemove(queue.Id, out _);
                _lastScheduleEvaluation.TryRemove(queue.Id, out _);
                continue;
            }

            // First look at this queue (e.g. just launched): count a start within the last day as a late
            // start. A run-once queue has no "next time", so for it a start however long ago still counts.
            var since = _lastScheduleEvaluation.GetValueOrDefault(queue.Id, queue.IsRunOnce ? DateTimeOffset.MinValue : now - TimeSpan.FromHours(24));
            if (QueueSchedule.PreviousStart(queue, now, zone) is { } previous && previous > since)
                _openLatch[queue.Id] = 0;
            _lastScheduleEvaluation[queue.Id] = now;

            var hasWork = records.Any(r => r.QueueId == queue.Id && (r.State == DownloadState.Queued || _pendingAutoRetries.ContainsKey(r.Id)))
                || _handleQueues.Values.Any(q => q == queue.Id);
            if (!hasWork)
                _openLatch.TryRemove(queue.Id, out _);
        }

        var requeuedQueues = new HashSet<Guid>();
        await _admissionLock.WaitAsync();
        try
        {
            var closed = queues.Where(q => !IsQueueOpen(q)).Select(q => q.Id).ToHashSet();
            if (closed.Count > 0)
            {
                var runningHandles = _activeHandles
                    .Where(kv => kv.Value.State == DownloadState.Running
                        && _handleQueues.TryGetValue(kv.Key, out var q) && closed.Contains(q)
                        && !_startNowRequested.ContainsKey(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                if (runningHandles.Count > 0)
                {
                    var toRequeue = (await _repository.GetAllAsync()).Where(r => runningHandles.ContainsKey(r.Id)).ToList();
                    foreach (var id in runningHandles.Keys)
                        requeuedQueues.Add(_handleQueues[id]);
                    await RequeueRunningAsync(toRequeue, runningHandles);
                }
            }
        }
        finally
        {
            _admissionLock.Release();
        }

        // Stopping a queue at its stop time ends its run: nothing of it is waiting for a slot any more.
        foreach (var queueId in requeuedQueues)
            await RaiseQueueFinishedIfDoneAsync(queueId);

        await AdmitQueuedDownloadsAsync();
        await RemovePassedRunOnceQueuesAsync(queues, now, zone);
    }

    /// <summary>Deletes each run-once queue whose run is over and which holds no unfinished download
    /// (running, starting, queued, queued-paused or paused ones keep it, closed, until they finish or
    /// are removed). Whatever is left in it - finished history - moves to Main, as when a queue is
    /// deleted by hand.</summary>
    private async Task RemovePassedRunOnceQueuesAsync(IReadOnlyList<QueueRecord> queues, DateTimeOffset now, TimeZoneInfo zone)
    {
        var passed = queues.Where(q => QueueSchedule.IsRunOncePassed(q, now, zone)).ToList();
        if (passed.Count == 0)
            return;

        var records = await _repository.GetAllAsync();
        foreach (var queue in passed)
        {
            var unfinished = records.Any(r => r.QueueId == queue.Id
                && (r.State is DownloadState.Pending or DownloadState.Running or DownloadState.Queued
                    or DownloadState.QueuedPaused or DownloadState.Paused || _pendingAutoRetries.ContainsKey(r.Id)));
            if (unfinished || _handleQueues.Values.Contains(queue.Id))
                continue;

            // The last download can finish between its state write and its own finish check; if this sweep
            // lands in that gap the queue would be gone before the event could name it. Raise it here first
            // (the mark makes that exactly-once, whichever side wins).
            await RaiseQueueFinishedIfDoneAsync(queue.Id);
            await DeleteQueueAsync(queue.Id);
        }
    }
}
