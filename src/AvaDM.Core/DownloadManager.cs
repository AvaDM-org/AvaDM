using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;

namespace AvaDM.Core;

/// <summary>How to proceed when <see cref="DownloadManager.AddDownloadAsync"/> finds an existing
/// index row for the same (Uri, DestinationPath) identity. Left to the caller (console/UI) to
/// decide - the manager never guesses.</summary>
public abstract class ConflictResolution
{
    /// <summary>Resume the existing download. <see cref="Downloader"/> itself detects and resumes
    /// from the <c>.avadm</c> sidecar if one is present; if it's missing or corrupt it logs and
    /// starts fresh rather than throwing.</summary>
    public sealed class Resume : ConflictResolution;

    /// <summary>Discard any existing <c>.avadm</c> progress and start over from byte 0.</summary>
    public sealed class Overwrite : ConflictResolution;

    /// <summary>Keep the existing download untouched and start a new, independent one at a
    /// different destination.</summary>
    public sealed class RenameDestination(string newPath) : ConflictResolution
    {
        public string NewPath { get; } = newPath;
    }
}

/// <summary>Event data for <see cref="DownloadManager.QueueFinished"/>; <see cref="Queue"/> carries the
/// <see cref="QueueRecord.WhenFinished"/> action the host should run.</summary>
public sealed record QueueFinishedEventArgs(QueueRecord Queue);

/// <summary>One download of a <see cref="DownloadManager.ScheduleDownloadsAsync"/> batch.</summary>
public sealed record ScheduledDownload(Uri Uri, string? DestinationPath, DownloadOptions? Options = null, ConflictResolution? Resolution = null);

public sealed record AddDownloadResult(bool Success, Guid? Id, DownloadHandle? Handle, ConflictCheckResult? Conflict, string? Error = null);

/// <summary>
/// UI-agnostic orchestration layer that <see cref="Downloader"/> callers (console, and eventually
/// Avalonia) are meant to use instead of talking to <see cref="Downloader"/> directly. Owns the
/// SQLite download index: dedupe-on-add via a conflict-check/resolve API, and keeping index rows
/// in sync with each <see cref="DownloadHandle"/>'s progress for the lifetime of the process.
/// </summary>
public sealed class DownloadManager : IDisposable
{
    private readonly Downloader _downloader;
    private readonly DownloadRepository _repository;
    private readonly DownloadSettings _settings;
    private readonly ConcurrentDictionary<Guid, DownloadHandle> _activeHandles = new();
    private readonly ConcurrentDictionary<Guid, int> _autoRetryAttempts = new();

    /// <summary>Failed downloads waiting for their next automatic retry. Such a download is still
    /// unfinished work: its queue isn't finished and a schedule window must not close under it. An
    /// entry is added before the failed handle leaves <see cref="_activeHandles"/> and stays until the
    /// retry has really started (or been given up), so there is no moment when neither shows it.</summary>
    private readonly ConcurrentDictionary<Guid, PendingAutoRetry> _pendingAutoRetries = new();

    private sealed record PendingAutoRetry(DateTimeOffset DueAt, Task Wait, CancellationTokenSource Cancellation);

    private static readonly TimeSpan MaxAutoRetryDelay = TimeSpan.FromMinutes(5);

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

    private readonly TimeProvider _timeProvider;

    /// <summary>Queues that started a download since their last <see cref="QueueFinished"/> event.
    /// The event is run-based: it needs this mark, so an empty or idle queue never raises it.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _queueRanSinceFinished = new();

    /// <summary>Ids being stopped by <see cref="RequeueRunningAsync"/>: their cancellation is not a
    /// download ending, so finalizing them must not raise <see cref="QueueFinished"/>.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _requeuing = new();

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

    private readonly SemaphoreSlim _initLock = new(1, 1);

    /// <summary>Serializes every decision that reads-then-acts on "how many downloads are running
    /// right now" - <see cref="AddDownloadAsync"/>'s own start-or-queue check and
    /// <see cref="AdmitQueuedDownloadsAsync"/>'s draining loop - so two callers racing each other
    /// (e.g. several <see cref="AddDownloadAsync"/> calls in quick succession, or an admission pass
    /// running at the same moment as a new add) can never both see a free slot and both take it,
    /// running the process over <see cref="DownloadSettings.DefaultMaxConcurrentDownloads"/>.</summary>
    private readonly SemaphoreSlim _admissionLock = new(1, 1);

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

    /// <summary><paramref name="timeProvider"/> defaults to <see cref="TimeProvider.System"/> for
    /// every real caller (the desktop app, the console harness); tests inject a fake one to drive
    /// <see cref="EvaluateSchedulesAsync"/> and the schedule loop deterministically without a real wait.</summary>
    public DownloadManager(HttpClient client, DownloadSettings settings, TimeProvider? timeProvider = null)
    {
        _settings = settings;
        _downloader = new Downloader(client, settings);
        _repository = new DownloadRepository(settings.GetResolvedRepositoryPath());
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Global speed limit in bytes per second shared by all downloads; <c>null</c> = off.</summary>
    public long? GlobalSpeedLimitBytesPerSecond => _downloader.GlobalSpeedLimiter.CurrentLimitBytesPerSecond;

    /// <summary>Raised once a queue has nothing left to do: a download of it just ended and no
    /// download of that queue is running, starting, or waiting for a free slot in an open queue.
    /// Completed, failed, cancelled, paused and scheduled downloads don't count as pending, and a
    /// failed one waits for its automatic retries first. Core only raises the event - the host runs the
    /// queue's <see cref="QueueRecord.WhenFinished"/> action. May fire on any thread.</summary>
    public event EventHandler<QueueFinishedEventArgs>? QueueFinished;

    /// <summary>Raised after <see cref="SetGlobalSpeedLimit"/> with the new limit.</summary>
    public event EventHandler<long?>? GlobalSpeedLimitChanged;

    /// <summary>Sets (or clears, with <c>null</c>) the global limit. Applies immediately to every
    /// running download and is combined with each download's own limit (the tighter wins). Also
    /// mirrored into <see cref="DownloadSettings.DefaultSpeedLimitBytesPerSecond"/>.</summary>
    public void SetGlobalSpeedLimit(long? bytesPerSecond)
    {
        if (bytesPerSecond is <= 0)
            throw new ArgumentOutOfRangeException(nameof(bytesPerSecond), "Limit must be positive, or null for no limit.");

        _settings.DefaultSpeedLimitBytesPerSecond = bytesPerSecond;
        _downloader.GlobalSpeedLimiter.SetLimit(bytesPerSecond);
        GlobalSpeedLimitChanged?.Invoke(this, bytesPerSecond);
    }

    /// <summary>Resolves the destination path the same way <see cref="AddDownloadAsync"/> would,
    /// and reports whether an index row already exists for it, or the path is taken by another
    /// download or a file on disk - without starting anything. Useful
    /// for a caller that wants to ask the user before committing to a resolution.</summary>
    public async Task<ConflictCheckResult> CheckConflictAsync(Uri uri, string? destinationPath)
    {
        await EnsureInitializedAsync();
        var resolvedPath = ResolvePath(uri, destinationPath);
        return await FindConflictAsync(uri, resolvedPath);
    }

    /// <summary>The first free variant of <paramref name="destinationPath"/> for <paramref name="uri"/>:
    /// the path itself, or the same name with <c>" (2)"</c>, <c>" (3)"</c>... before the extension.</summary>
    public async Task<string> FindFreeDestinationAsync(Uri uri, string destinationPath)
    {
        await EnsureInitializedAsync();
        var path = ResolvePath(uri, destinationPath);
        var stem = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileNameWithoutExtension(path));
        var extension = Path.GetExtension(path);
        var candidate = path;
        for (var n = 2; (await FindConflictAsync(uri, candidate)).HasConflict; n++)
            candidate = $"{stem} ({n}){extension}";
        return candidate;
    }

    private async Task<ConflictCheckResult> FindConflictAsync(Uri uri, string resolvedPath)
    {
        var own = await _repository.CheckConflictAsync(uri.AbsoluteUri, resolvedPath);
        if (own.HasConflict)
            return own;

        var others = await _repository.GetByDestinationAsync(resolvedPath);
        if (others.FirstOrDefault(r => r.IsUnfinished) is { } holder)
            return new ConflictCheckResult(true, holder, DestinationTaken: true);

        return File.Exists(resolvedPath)
            ? new ConflictCheckResult(true, others.FirstOrDefault(r => r.State == DownloadState.Completed), DestinationTaken: true)
            : own;
    }

    /// <summary>Starts a download, first checking the index for a conflicting (Uri, DestinationPath)
    /// row. With no conflict, or once <paramref name="resolution"/> has been applied, delegates to
    /// <see cref="Downloader.StartDownload"/> and keeps the index in sync with the resulting handle
    /// for the rest of its life.</summary>
    public async Task<AddDownloadResult> AddDownloadAsync(
        Uri uri, string? destinationPath, DownloadOptions? options = null, ConflictResolution? resolution = null,
        Guid? queueId = null, bool startNow = false)
    {
        await EnsureInitializedAsync();

        // Checked before anything else, so an unknown queue can't leave a half-applied conflict
        // resolution (a deleted .avadm, a cancelled stale handle) behind.
        if (queueId is { } requestedQueue && await _repository.GetQueueByIdAsync(requestedQueue) is null)
            return new AddDownloadResult(false, null, null, null, "No queue found with that id.");

        var (proceed, id, resolvedPath, conflict, error) = await ResolveConflictAsync(uri, destinationPath, resolution);
        if (!proceed)
            return new AddDownloadResult(false, null, null, conflict, error);

        var isRestart = conflict?.HasConflict == true && resolution is ConflictResolution.Resume or ConflictResolution.Overwrite;

        // The per-download limit is persisted with the row: an explicit options object (even with
        // a null limit, i.e. "unlimited") wins; no options at all (a bare resume) keeps whatever
        // the existing row already had.
        // An explicit queue wins; otherwise a restarted row stays where it was, and a new row goes to Main.
        var targetQueueId = queueId ?? (isRestart ? conflict!.ExistingRecord!.QueueId : QueueRecord.MainQueueId);
        var speedLimit = EffectiveSpeedLimit(options, isRestart ? conflict?.ExistingRecord : null);
        options = (options ?? new DownloadOptions()) with { InitialSpeedLimitBytesPerSecond = speedLimit };

        // Persists the row as either Running or Queued, matching whatever TryStartHandleAsync
        // below decides. Queuing under Resume preserves BytesDownloaded/TotalBytes rather than
        // resetting them - the .avadm footer's progress is still genuinely on disk, untouched,
        // since nothing has actually restarted yet. Overwrite already deleted the footer earlier
        // in ResolveConflictAsync regardless of whether the retry starts immediately or queues, so
        // resetting to 0 there is honest either way.
        Task PersistAsync(DownloadState state)
        {
            if (isRestart)
            {
                return RestartAsync(state);
            }

            return _repository.InsertAsync(id, uri.AbsoluteUri, resolvedPath, state, 0, speedLimit, targetQueueId);
        }

        async Task RestartAsync(DownloadState state)
        {
            if (state == DownloadState.Queued && resolution is ConflictResolution.Resume)
                await QueueResumedAsync(id, speedLimit);
            else
                await _repository.ResetForRestartAsync(id, state, 0, speedLimit, keepActiveTime: resolution is ConflictResolution.Resume);

            if (targetQueueId != conflict!.ExistingRecord!.QueueId)
                await _repository.MoveDownloadToQueueAsync(id, targetQueueId);
        }

        // Only actually starts the transfer (and only then calls Downloader.StartDownload) if
        // there's a free concurrency slot right now; otherwise the row is persisted as Queued and
        // AdmitQueuedDownloadsAsync starts it later once one opens up.
        var handle = await TryStartHandleAsync(id, uri, resolvedPath, options, PersistAsync, targetQueueId, startNow);

        if (handle is null)
            _queuedOptions[id] = options;
        // else: TryStartHandleAsync already persisted Running, registered the handle in
        // _activeHandles, and wired SyncToRepository, all under the same lock acquisition as the
        // admission check itself - see that method's doc comment for why that has to be one
        // atomic step, not several.

        return new AddDownloadResult(true, id, handle, null);

        async Task QueueResumedAsync(Guid rowId, long? limit)
        {
            await _repository.UpdateStateAsync(rowId, DownloadState.Queued);
            await _repository.UpdateSpeedLimitAsync(rowId, limit);
        }
    }

    private static long? EffectiveSpeedLimit(DownloadOptions? options, DownloadRecord? existing) =>
        options is not null ? options.InitialSpeedLimitBytesPerSecond : existing?.SpeedLimitBytesPerSecond;

    /// <summary>Sets (or clears, with <c>null</c>) one download's own speed limit. Persisted in
    /// its record so it survives queueing, resume and restart, and applied immediately if the
    /// download has a live handle. Works for rows with no live handle too (queued, paused,
    /// scheduled, interrupted): the limit is simply picked up when they next start. It stacks with
    /// <see cref="GlobalSpeedLimitBytesPerSecond"/>; the tighter of the two wins. Returns
    /// <c>false</c> if no such download exists.</summary>
    public async Task<bool> SetDownloadSpeedLimitAsync(Guid id, long? bytesPerSecond)
    {
        if (bytesPerSecond is <= 0)
            throw new ArgumentOutOfRangeException(nameof(bytesPerSecond), "Limit must be positive, or null for no limit.");

        await EnsureInitializedAsync();
        if (await _repository.GetByIdAsync(id) is null)
            return false;

        // DB first, handle second: paired with the re-read after registering a handle in
        // AdmitQueuedDownloadsAsync, every interleaving leaves the handle with the new value.
        await _repository.UpdateSpeedLimitAsync(id, bytesPerSecond);
        if (_activeHandles.TryGetValue(id, out var handle))
            handle.SetSpeedLimit(bytesPerSecond);
        return true;
    }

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

    /// <summary>Shared conflict-check-and-resolve step for <see cref="AddDownloadAsync"/> and
    /// <see cref="ScheduleDownloadAsync"/>: resolves the destination, checks the index for an
    /// existing (Uri, DestinationPath) row, and - when <paramref name="resolution"/> is given -
    /// applies it (Resume validates the existing row isn't already Completed and otherwise falls
    /// through to Downloader's own .avadm-footer resume logic; Overwrite deletes any existing
    /// working file; RenameDestination re-checks the new path for a conflict of its own). For
    /// Resume/Overwrite, also stops and fully awaits finalization of any handle still live for
    /// that same id before returning - see <see cref="AddDownloadAsync"/>'s original doc comment
    /// (now here) for why this exact await, not just the handle's <see cref="DownloadHandle.Completion"/>,
    /// is required to avoid a stale terminal-state write landing after the caller's own.
    ///
    /// Returns <c>Proceed: false</c> (with <paramref name="conflict"/>/an error message set) when
    /// the caller should stop and hand the conflict back - no resolution given, a Resume onto an
    /// already-Completed row, or a RenameDestination target that's itself conflicting. Otherwise
    /// returns the id to persist under (the existing row's id for Resume/Overwrite, a fresh one
    /// otherwise - RenameDestination always gets a fresh row, since its target path was already
    /// confirmed conflict-free) and the resolved destination path.</summary>
    private async Task<(bool Proceed, Guid Id, string ResolvedPath, ConflictCheckResult? Conflict, string? Error)>
        ResolveConflictAsync(Uri uri, string? destinationPath, ConflictResolution? resolution)
    {
        var resolvedPath = ResolvePath(uri, destinationPath);
        var conflict = await FindConflictAsync(uri, resolvedPath);

        if (conflict.HasConflict)
        {
            if (resolution is null)
                return (false, default, resolvedPath, conflict, null);

            // Restarting a row whose path another download has since taken over would put two
            // downloads on one working file, just like adding a second one (#107).
            if (!conflict.DestinationTaken && resolution is ConflictResolution.Resume or ConflictResolution.Overwrite
                && (await _repository.GetByDestinationAsync(resolvedPath)).Any(r => r.Id != conflict.ExistingRecord!.Id && r.IsUnfinished))
                return (false, default, resolvedPath, null, "Another download in the list is saving to the same file. Remove or finish it first.");

            if (conflict.DestinationTaken && resolution is ConflictResolution.Resume or ConflictResolution.Overwrite)
            {
                if (resolution is ConflictResolution.Resume)
                    return (false, default, resolvedPath, null, "The file belongs to something else, so this download can't resume it. Overwrite it or use another name.");
                if (!conflict.CanOverwrite)
                    return (false, default, resolvedPath, null, "Another download is saving to this file. Use another name.");

                // The caller agreed to replace the file. There is no row to restart, so from here on this
                // is an ordinary new download; the finished file takes the old one's place.
                conflict = new ConflictCheckResult(false, null);
            }
            else if (resolution is ConflictResolution.Resume)
            {
                if (conflict.ExistingRecord!.State == DownloadState.Completed)
                    return (false, default, resolvedPath, conflict, "Download already completed.");
                // Fall through: Downloader detects and resumes from the .avadm sidecar itself.
            }
            else if (resolution is ConflictResolution.Overwrite)
            {
                var workingPath = resolvedPath + ".avadm";
                if (File.Exists(workingPath))
                    File.Delete(workingPath);
            }
            else if (resolution is ConflictResolution.RenameDestination rename)
            {
                var renamedPath = ResolvePath(uri, rename.NewPath);
                var renameConflict = await FindConflictAsync(uri, renamedPath);
                if (renameConflict.HasConflict)
                    return (false, default, resolvedPath, renameConflict, null);
                resolvedPath = renamedPath;
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "Unknown conflict resolution.");
            }
        }

        // Resume/Overwrite restart the *same* (Uri, DestinationPath) row that CheckConflictAsync
        // already found - e.g. paused, app closed, reopened, resumed. If a handle from an earlier
        // run of that same row is still active here (most notably: the UI never learns about the
        // replacement handle an automatic retry starts after a failure, so a user who sees a
        // seemingly-stuck row and clicks Resume could otherwise race a second handle against it),
        // it must be fully stopped before a new one opens the same .avadm file - otherwise two
        // handles end up writing/checkpointing/finalizing the same file concurrently.
        if (conflict.HasConflict && resolution is ConflictResolution.Resume or ConflictResolution.Overwrite)
        {
            var staleHandle = GetActiveHandle(conflict.ExistingRecord!.Id);
            if (staleHandle is not null)
            {
                staleHandle.Cancel();

                // Awaits the stale handle's *entire* finalization, not just its Completion task:
                // Completion finishing only means the transfer stopped, not that
                // FinalizeDownloadAsync (a separate, unawaited continuation on it) has actually
                // written the stale handle's terminal state (Cancelled) to the repository yet.
                // Without this, that write could land after the caller's own Running/Queued/
                // Queued write for the very same id further down, silently reverting it back to
                // Cancelled - found via manual testing of #25, where routing every Resume through
                // here (rather than resuming a Paused handle in place) made this race hit on every
                // single pause-then-resume instead of only on the rarer resume-a-failed-download
                // path.
                if (_pendingFinalizations.TryGetValue(conflict.ExistingRecord!.Id, out var pendingFinalize))
                {
                    try
                    {
                        await pendingFinalize;
                    }
                    catch
                    {
                        // FinalizeDownloadAsync already catches and logs its own exceptions; this
                        // is just defensive in case that ever changes.
                    }
                }
                else
                {
                    try
                    {
                        await staleHandle.Completion;
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected: Cancel() faults Completion with this.
                    }
                }
            }
        }

        // This must update the existing row in place (same Id) rather than INSERT a second row,
        // which would trip the UNIQUE(Uri, DestinationPath) constraint and, even if it didn't,
        // would hand back a new Id that orphans a UI row already keyed on the old one.
        // RenameDestination targets a path already confirmed conflict-free above, so it always
        // gets a fresh row.
        var id = conflict.HasConflict && resolution is ConflictResolution.Resume or ConflictResolution.Overwrite
            ? conflict.ExistingRecord!.Id
            : Guid.NewGuid();

        return (true, id, resolvedPath, conflict.HasConflict ? conflict : null, null);
    }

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

    public async Task<IReadOnlyList<DownloadRecord>> GetAllDownloadsAsync()
    {
        await EnsureInitializedAsync();
        return await _repository.GetAllAsync();
    }

    public async Task<DownloadRecord?> GetDownloadAsync(Guid id)
    {
        await EnsureInitializedAsync();
        return await _repository.GetByIdAsync(id);
    }

    /// <summary>The live handle for a download still running in this process, or <c>null</c> if
    /// it isn't (finished, or started in a previous process and never resumed here).</summary>
    public DownloadHandle? GetActiveHandle(Guid id) => _activeHandles.GetValueOrDefault(id);

    /// <summary>Removes a download from the index, cancelling it first if it's still active in
    /// this process. Optionally also deletes the file(s) left on disk - the final destination if
    /// the download completed, and/or the <c>.avadm</c> working file if it didn't (whichever is
    /// present). File-delete failures are reported back rather than swallowed, since silently
    /// leaving a file behind (or failing to remove one the user asked to remove) is something the
    /// caller needs to be able to surface.</summary>
    public async Task<(bool Success, string? Error)> RemoveDownloadAsync(Guid id, bool deleteFile, CancellationToken ct = default)
    {
        await EnsureInitializedAsync();

        var record = await _repository.GetByIdAsync(id);
        if (record is null)
            return (false, "No download found with that id.");

        var handle = GetActiveHandle(id);
        if (handle is not null)
        {
            handle.Cancel();
            try
            {
                await handle.Completion;
            }
            catch (OperationCanceledException)
            {
                // Expected: Cancel() faults Completion with this.
            }
        }

        await _repository.DeleteAsync(id);
        var wasWaitingForRetry = ResetAutoRetry(id);
        _queuedOptions.TryRemove(id, out _);
        _startNowRequested.TryRemove(id, out _);
        if (wasWaitingForRetry)
            await RaiseQueueFinishedIfDoneAsync(record.QueueId);

        if (deleteFile)
        {
            try
            {
                if (File.Exists(record.DestinationPath))
                    File.Delete(record.DestinationPath);

                var workingPath = record.DestinationPath + ".avadm";
                if (File.Exists(workingPath))
                    File.Delete(workingPath);
            }
            catch (Exception ex)
            {
                return (false, $"Removed from index, but failed to delete file(s): {ex.Message}");
            }
        }

        return (true, null);
    }

    /// <summary>Cancels a download that's still active in this process and deletes its
    /// <c>.avadm</c> working file - i.e. the download's progress is not resumable afterwards.
    /// Unlike <see cref="RemoveDownloadAsync"/>, the index row is left in place (recorded as
    /// Cancelled) rather than deleted, so the row still shows up in the list.</summary>
    public async Task<(bool Success, string? Error)> CancelDownloadAsync(Guid id, CancellationToken ct = default)
    {
        await EnsureInitializedAsync();

        var record = await _repository.GetByIdAsync(id);
        if (record is null)
            return (false, "No download found with that id.");

        var handle = GetActiveHandle(id);
        if (handle is not null)
        {
            handle.Cancel();
            try
            {
                await handle.Completion;
            }
            catch (OperationCanceledException)
            {
                // Expected: Cancel() faults Completion with this.
            }
        }
        else
        {
            // No live handle - a Queued row (or one left over from a previous process) has no
            // Completion continuation to record the cancellation for it, so this is the only
            // place that ever will.
            await _repository.UpdateStateAsync(id, DownloadState.Cancelled);
        }

        var wasWaitingForRetry = ResetAutoRetry(id);
        _queuedOptions.TryRemove(id, out _);
        _startNowRequested.TryRemove(id, out _);
        if (wasWaitingForRetry)
            await RaiseQueueFinishedIfDoneAsync(record.QueueId);

        try
        {
            var workingPath = record.DestinationPath + ".avadm";
            if (File.Exists(workingPath))
                File.Delete(workingPath);
        }
        catch (Exception ex)
        {
            return (false, $"Download cancelled, but failed to delete progress file: {ex.Message}");
        }

        return (true, null);
    }

    /// <summary>Convenience wrapper for resuming a download that isn't live in this process (e.g.
    /// after an app restart, or after <see cref="DownloadState.Failed"/>): looks up its record and
    /// re-adds it with <see cref="ConflictResolution.Resume"/>, which falls through to
    /// <see cref="Downloader"/>'s existing <c>.avadm</c>-footer resume logic - no separate
    /// "rehydration" code path needed. A manual call always resets the automatic-retry counter
    /// (see <see cref="RegisterAutoRetry"/>) and drops a retry that is still waiting, so a user who resumes by hand never runs out of
    /// retries even if the automatic budget was already exhausted.</summary>
    public async Task<AddDownloadResult> ResumeDownloadAsync(Guid id)
    {
        ResetAutoRetry(id);
        return await ResumeDownloadCoreAsync(id);
    }

    private async Task<AddDownloadResult> ResumeDownloadCoreAsync(Guid id)
    {
        await EnsureInitializedAsync();

        var record = await _repository.GetByIdAsync(id);
        if (record is null)
            return new AddDownloadResult(false, null, null, null, "No download found with that id.");

        return await AddDownloadAsync(new Uri(record.Uri), record.DestinationPath, null, new ConflictResolution.Resume());
    }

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

    public void Dispose()
    {
        foreach (var id in _pendingAutoRetries.Keys)
            CancelPendingAutoRetry(id);

        lock (_scheduleLoopLock)
        {
            _scheduleCts?.Cancel();
            _scheduleCts?.Dispose();
            _scheduleCts = null;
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

    private static void ValidateQueue(string name, int? maxConcurrent)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A queue needs a name.", nameof(name));
        if (maxConcurrent is < 1)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrent), "Simultaneous downloads must be at least 1, or null for no queue cap.");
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

    private string ResolvePath(Uri uri, string? destinationPath) =>
        Path.GetFullPath(_downloader.ResolveDestinationPath(uri, destinationPath));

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
                handle.Log($"Download failed: {t.Exception.GetBaseException().Message}");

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

    /// <summary>Schedules an automatic resume of a download that ended in <see cref="DownloadState.Failed"/>,
    /// up to <see cref="DownloadSettings.DefaultAutoRetryAttempts"/> consecutive automatic attempts
    /// for this download id - each one continues from the <c>.avadm</c> footer, so no progress is
    /// lost between attempts. The wait before each one grows (see <see cref="AutoRetryDelay"/>):
    /// without it a network drop used up the whole budget in a fraction of a second. A manual
    /// <see cref="ResumeDownloadAsync"/>, a cancel or a removal clears the counter and drops the
    /// waiting retry. Returns the retry for <see cref="RunAutoRetryAsync"/>, or <c>null</c> for none.</summary>
    private PendingAutoRetry? RegisterAutoRetry(Guid id, DownloadHandle handle)
    {
        var limit = _settings.DefaultAutoRetryAttempts;
        if (limit <= 0)
            return null;

        var attempt = _autoRetryAttempts.AddOrUpdate(id, 1, (_, count) => count + 1);
        if (attempt > limit)
            return null;

        var delay = AutoRetryDelay(attempt, _settings.DefaultAutoRetryBaseDelay);
        var cancellation = new CancellationTokenSource();
        var wait = delay > TimeSpan.Zero ? Task.Delay(delay, _timeProvider, cancellation.Token) : Task.CompletedTask;
        var pending = new PendingAutoRetry(_timeProvider.GetUtcNow() + delay, wait, cancellation);
        _pendingAutoRetries[id] = pending;
        handle.Log($"Retrying automatically in {delay.TotalSeconds:0} s (attempt {attempt} of {limit}).");
        return pending;
    }

    /// <summary>The wait before automatic retry number <paramref name="attempt"/> (from 1): the base
    /// delay, doubled for each further attempt, at most five minutes.</summary>
    internal static TimeSpan AutoRetryDelay(int attempt, TimeSpan baseDelay)
    {
        var seconds = baseDelay.TotalSeconds * Math.Pow(2, Math.Min(attempt - 1, 30));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxAutoRetryDelay.TotalSeconds));
    }

    private async Task RunAutoRetryAsync(Guid id, DownloadHandle handle, PendingAutoRetry pending)
    {
        var started = false;
        try
        {
            await pending.Wait;

            // The row is read again: it may have been removed, or restarted by hand, in the meantime.
            if (pending.Cancellation.IsCancellationRequested
                || (await _repository.GetByIdAsync(id))?.State != DownloadState.Failed)
                return;

            var result = await ResumeDownloadCoreAsync(id);
            started = result.Success;
            if (!started)
                handle.Log($"Automatic retry could not be started: {result.Error}");
        }
        catch (OperationCanceledException)
        {
            // Dropped by the user; whoever cancelled it also does the queue-finished check.
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Automatic retry failed to start: {ex}");
        }
        finally
        {
            ((ICollection<KeyValuePair<Guid, PendingAutoRetry>>)_pendingAutoRetries).Remove(new(id, pending));
        }

        // Nothing else will end this download's run if the retry never started.
        if (!started && !pending.Cancellation.IsCancellationRequested
            && await TryGetQueueIdAsync(id) is { } queueId)
            await RaiseQueueFinishedIfDoneAsync(queueId);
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

    /// <summary>How long until a failed download is retried automatically, or <c>null</c> if no
    /// retry is waiting.</summary>
    public TimeSpan? GetTimeUntilAutoRetry(Guid id)
    {
        if (!_pendingAutoRetries.TryGetValue(id, out var pending))
            return null;
        var left = pending.DueAt - _timeProvider.GetUtcNow();
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>Gives a download its full retry budget back and drops a waiting retry. Returns
    /// whether one was waiting.</summary>
    private bool ResetAutoRetry(Guid id)
    {
        _autoRetryAttempts.TryRemove(id, out _);
        return CancelPendingAutoRetry(id);
    }

    private bool CancelPendingAutoRetry(Guid id)
    {
        if (!_pendingAutoRetries.TryRemove(id, out var pending))
            return false;
        pending.Cancellation.Cancel();
        return true;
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
