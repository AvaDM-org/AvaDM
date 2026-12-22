using System.Collections.Concurrent;
using System.Diagnostics;

namespace AvaDM.Core;

// The queues themselves, their order, and noticing that one has finished.
public sealed partial class DownloadManager
{
    /// <summary>Queues that started a download since their last <see cref="QueueFinished"/> event.
    /// The event is run-based: it needs this mark, so an empty or idle queue never raises it.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _queueRanSinceFinished = new();

    /// <summary>Raised once a queue has nothing left to do: a download of it just ended and no
    /// download of that queue is running, starting, or waiting for a free slot in an open queue.
    /// Completed, failed, cancelled, paused and scheduled downloads don't count as pending, and a
    /// failed one waits for its automatic retries first. Core only raises the event - the host runs the
    /// queue's <see cref="QueueRecord.WhenFinished"/> action. May fire on any thread.</summary>
    public event EventHandler<QueueFinishedEventArgs>? QueueFinished;

    /// <summary>Moves a queued download one place earlier in the queue, swapping <c>QueueOrder</c>
    /// with whichever queued row is currently ahead of it. Returns <c>false</c> (a no-op) if the
    /// row isn't found, isn't <see cref="DownloadState.Queued"/>, or is already at the front.</summary>
    public Task<bool> MoveQueuedDownloadUpAsync(Guid id) => SwapQueueOrderWithNeighborAsync(id, offset: -1);

    /// <summary>Same as <see cref="MoveQueuedDownloadUpAsync"/>, one place later instead.</summary>
    public Task<bool> MoveQueuedDownloadDownAsync(Guid id) => SwapQueueOrderWithNeighborAsync(id, offset: 1);

    private async Task<bool> SwapQueueOrderWithNeighborAsync(Guid id, int offset)
    {
        await EnsureInitializedAsync();

        // Under the admission lock so an admission pass never reads a half-reordered queue.
        await _admissionLock.WaitAsync();
        try
        {
            var all = await _repository.GetAllAsync();
            var subject = all.FirstOrDefault(r => r.Id == id);
            if (subject is null || subject.State != DownloadState.Queued)
                return false;

            // Neighbours are taken within the download's own queue only.
            var queued = all
                .Where(r => r.State == DownloadState.Queued && r.QueueId == subject.QueueId)
                .OrderBy(r => r.QueueOrder)
                .ToList();

            var index = queued.FindIndex(r => r.Id == id);
            var neighborIndex = index + offset;
            if (neighborIndex < 0 || neighborIndex >= queued.Count)
                return false;

            await _repository.SwapQueueOrderAsync(queued[index].Id, queued[neighborIndex].Id);
            return true;
        }
        finally
        {
            _admissionLock.Release();
        }
    }

    public async Task<IReadOnlyList<QueueRecord>> GetQueuesAsync()
    {
        await EnsureInitializedAsync();
        return await _repository.GetQueuesAsync();
    }

    /// <summary>Creates a queue at the end of the list. Its schedule is set with
    /// <see cref="UpdateQueueAsync"/>.</summary>
    public async Task<QueueRecord> CreateQueueAsync(string name, int? maxConcurrent = null)
    {
        await EnsureInitializedAsync();
        ValidateQueue(name, maxConcurrent);

        var queue = new QueueRecord(Guid.NewGuid(), name.Trim(), true, false, QueueDays.None, null, null, maxConcurrent, QueueFinishedAction.DoNothing, 0);
        await _repository.InsertQueueAsync(queue);
        return (await _repository.GetQueueByIdAsync(queue.Id))!;
    }

    /// <summary>Saves a queue's settings, then re-applies admission: a raised cap or a re-enabled
    /// queue lets waiting downloads start, a lowered cap sends the excess back to the queue.</summary>
    public async Task<bool> UpdateQueueAsync(QueueRecord queue)
    {
        await EnsureInitializedAsync();
        ValidateQueue(queue.Name, queue.MaxConcurrent);
        if (queue.Days != QueueDays.None && queue.StartTime is null)
            throw new ArgumentException("A queue with repeat days needs a start time.", nameof(queue));
        if (queue.RunOnceDate is not null && queue.StartTime is null)
            throw new ArgumentException("A run-once queue needs a start time.", nameof(queue));
        if (queue.RunOnceDate is not null && queue.Days != QueueDays.None)
            throw new ArgumentException("A queue repeats on days or runs once on a date, not both.", nameof(queue));
        if (queue.StartTime is not null && queue.StartTime == queue.StopTime)
            throw new ArgumentException("Start and stop time can't be the same.", nameof(queue));
        if (await _repository.GetQueueByIdAsync(queue.Id) is null)
            return false;

        await _repository.UpdateQueueAsync(queue with { Name = queue.Name.Trim() });
        await EnforceConcurrencyLimitAsync();
        await EvaluateSchedulesAsync(); // closes the queue if it was just disabled/rescheduled, then admits
        return true;
    }

    /// <summary>Deletes a queue. With <see cref="QueueDeleteMode.MoveToMain"/> its downloads (running
    /// ones keep running) move to Main; the other modes remove them first via
    /// <see cref="RemoveDownloadAsync"/> (cancelling running ones), optionally deleting their files.
    /// Nothing is touched, and <c>Success</c> is <c>false</c>, for the default queue or an unknown
    /// id. If some file deletions fail the queue is still deleted and <c>Error</c> says so.</summary>
    public async Task<(bool Success, string? Error)> DeleteQueueAsync(Guid id, QueueDeleteMode mode = QueueDeleteMode.MoveToMain)
    {
        await EnsureInitializedAsync();

        var queue = await _repository.GetQueueByIdAsync(id);
        if (queue is null)
            return (false, "No queue found with that id.");
        if (queue.IsDefault)
            return (false, "The default queue can't be deleted.");

        string? error = null;
        if (mode != QueueDeleteMode.MoveToMain)
        {
            var failures = new List<string>();
            foreach (var record in (await _repository.GetAllAsync()).Where(r => r.QueueId == id))
            {
                var (removed, removeError) = await RemoveDownloadAsync(record.Id, deleteFile: mode == QueueDeleteMode.RemoveAndDeleteFiles);
                if (!removed && removeError is not null)
                    failures.Add(removeError);
            }

            if (failures.Count > 0)
                error = $"Queue deleted, but {failures.Count} download(s) had problems: {string.Join(" ", failures)}";
        }

        await _admissionLock.WaitAsync();
        try
        {
            // Whatever is still in the queue (the move-to-Main mode, or a download added while the
            // removals above ran) moves to Main inside the same transaction that deletes the queue.
            if (!await _repository.DeleteQueueAsync(id))
                return (false, "No queue found with that id.");

            foreach (var (handleId, handleQueue) in _handleQueues)
            {
                if (handleQueue == id)
                    _handleQueues[handleId] = QueueRecord.MainQueueId;
            }
        }
        finally
        {
            _admissionLock.Release();
        }

        await AdmitQueuedDownloadsAsync();
        return (true, error);
    }

    /// <summary>Moves a download to the end of another queue, whatever its state. A running
    /// download keeps running and from now on counts against the new queue (it may take that
    /// queue over its cap until something finishes; it is not bumped). Returns <c>false</c> for an
    /// unknown download or queue.</summary>
    public async Task<bool> MoveToQueueAsync(Guid id, Guid queueId)
    {
        await EnsureInitializedAsync();

        await _admissionLock.WaitAsync();
        try
        {
            if (await _repository.GetByIdAsync(id) is null || await _repository.GetQueueByIdAsync(queueId) is null)
                return false;

            await _repository.MoveDownloadToQueueAsync(id, queueId);
            if (_handleQueues.ContainsKey(id))
                _handleQueues[id] = queueId;
        }
        finally
        {
            _admissionLock.Release();
        }

        await AdmitQueuedDownloadsAsync();
        return true;
    }

    private static void ValidateQueue(string name, int? maxConcurrent)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A queue needs a name.", nameof(name));
        if (maxConcurrent is < 1)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrent), "Simultaneous downloads must be at least 1, or null for no queue cap.");
    }

    /// <summary>Raises <see cref="QueueFinished"/> for <paramref name="queueId"/> if something ran in it
    /// since the last event and nothing in it is still pending (see the event's doc comment). The
    /// mark is cleared by whichever caller wins it, so concurrent finalizations raise it once.</summary>
    private async Task RaiseQueueFinishedIfDoneAsync(Guid queueId)
    {
        try
        {
            if (!_queueRanSinceFinished.ContainsKey(queueId))
                return;

            var queue = await _repository.GetQueueByIdAsync(queueId);
            if (queue is null)
            {
                _queueRanSinceFinished.TryRemove(queueId, out _);
                return;
            }

            // Under the admission lock, which is where every download becomes Running, so a download that is
            // being admitted can't be missed. What is transferring is read from the live handles, not from the
            // persisted state: a row an earlier process left Running or Pending (the UI's "Interrupted") has
            // no handle and nothing will start it, and the row of a handle that was just paused can still
            // read Running (progress writes are throttled). A handle that is still registered but already
            // Completed/Failed/Cancelled is one whose finalization is in flight (it leaves the map after its
            // final state is written), and that finalization does its own check, so it counts as pending too.
            // Only a download waiting in an open queue, or for its automatic retry, is read from its row.
            bool pending;
            await _admissionLock.WaitAsync();
            try
            {
                var open = IsQueueOpen(queue);
                pending = _activeHandles.Any(kv => kv.Value.State != DownloadState.Paused
                        && _handleQueues.TryGetValue(kv.Key, out var q) && q == queueId)
                    || (await _repository.GetAllAsync()).Any(r => r.QueueId == queueId
                        && ((open && r.State == DownloadState.Queued) || _pendingAutoRetries.ContainsKey(r.Id)));
            }
            finally
            {
                _admissionLock.Release();
            }

            if (pending)
                return;

            if (_queueRanSinceFinished.TryRemove(queueId, out _))
                QueueFinished?.Invoke(this, new QueueFinishedEventArgs(queue));
        }
        catch (Exception ex)
        {
            // Never let a failed check (or a throwing handler) break finalization.
            Trace.TraceError($"Queue finished check failed: {ex}");
        }
    }

    private async Task<Guid?> TryGetQueueIdAsync(Guid id)
    {
        try
        {
            return (await _repository.GetByIdAsync(id))?.QueueId;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not read a download's queue: {ex}");
            return null;
        }
    }
}
