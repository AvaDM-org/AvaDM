using System.Collections.Concurrent;
using System.Diagnostics;

namespace AvaDM.Core;

// Automatic retries of failed downloads.
public sealed partial class DownloadManager
{
    private readonly ConcurrentDictionary<Guid, int> _autoRetryAttempts = new();

    /// <summary>Failed downloads waiting for their next automatic retry. Such a download is still
    /// unfinished work: its queue isn't finished and a schedule window must not close under it. An
    /// entry is added before the failed handle leaves <see cref="_activeHandles"/> and stays until the
    /// retry has really started (or been given up), so there is no moment when neither shows it.</summary>
    private readonly ConcurrentDictionary<Guid, PendingAutoRetry> _pendingAutoRetries = new();

    private sealed record PendingAutoRetry(DateTimeOffset DueAt, Task Wait, CancellationTokenSource Cancellation);

    private static readonly TimeSpan MaxAutoRetryDelay = TimeSpan.FromMinutes(5);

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

        // The same login would be refused every time, and repeated tries can lock an account.
        if (ProxyErrors.IsLoginRefused(handle.Completion.Exception?.InnerException))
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
}
