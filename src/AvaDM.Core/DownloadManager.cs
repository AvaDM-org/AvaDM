using System.Collections.Concurrent;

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
public sealed partial class DownloadManager : IDisposable
{
    private readonly Downloader _downloader;
    private readonly DownloadRepository _repository;
    private readonly DownloadSettings _settings;
    private readonly ConcurrentDictionary<Guid, DownloadHandle> _activeHandles = new();

    private readonly TimeProvider _timeProvider;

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

    private string ResolvePath(Uri uri, string? destinationPath) =>
        Path.GetFullPath(_downloader.ResolveDestinationPath(uri, destinationPath));
}
