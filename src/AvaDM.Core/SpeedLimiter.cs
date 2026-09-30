using System.Diagnostics;

namespace AvaDM.Core;

/// <summary>
/// Token-bucket throttle shared across every chunk task of a single download, so a speed
/// limit applies to the download's total throughput rather than being multiplied by the
/// chunk count. One instance per <see cref="DownloadHandle"/>; safe to call concurrently
/// from multiple chunk tasks, and <see cref="SetLimit"/> can be changed mid-download.
///
/// The lock only guards accounting (available tokens, last-refill timestamp) - the actual
/// wait is a <see cref="Task.Delay(TimeSpan, CancellationToken)"/> taken outside the lock,
/// so concurrent callers never serialize on the delay itself, only on the brief bookkeeping.
/// </summary>
internal sealed class SpeedLimiter
{
    private readonly Lock _lock = new();
    private long? _bytesPerSecond;
    private double _availableTokens;
    private long _lastRefillTimestamp;

    public SpeedLimiter(long? initialBytesPerSecond = null)
    {
        _bytesPerSecond = initialBytesPerSecond;
        _lastRefillTimestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>Current limit, or <c>null</c> if unlimited - lets a UI reflect the live value
    /// (e.g. after a resumed download seeds it from <see cref="DownloadOptions"/>) rather than
    /// only ever being able to set it.</summary>
    public long? CurrentLimitBytesPerSecond
    {
        get
        {
            lock (_lock)
                return _bytesPerSecond;
        }
    }

    public void SetLimit(long? bytesPerSecond)
    {
        lock (_lock)
        {
            _bytesPerSecond = bytesPerSecond;
            // Reset the bucket on every limit change: an old accumulated/deficit token count
            // computed under a different rate (or no rate) isn't meaningful under the new one.
            _availableTokens = 0;
            _lastRefillTimestamp = Stopwatch.GetTimestamp();
        }
    }

    public Task WaitForTokensAsync(int byteCount, CancellationToken cancellationToken = default) =>
        WaitForTokensAsync(this, null, byteCount, cancellationToken);

    /// <summary>
    /// Waits until <paramref name="byteCount"/> bytes may be transferred under <em>both</em> the
    /// per-download limiter and the optional global one (the tighter of the two wins). Tokens are
    /// taken from both buckets in a single atomic step, and only when both can cover the request:
    /// a caller blocked on one bucket never drains the other. Locks are always taken global-first,
    /// so concurrent callers can't deadlock.
    /// </summary>
    public static async Task WaitForTokensAsync(
        SpeedLimiter perDownload, SpeedLimiter? global, int byteCount, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            TimeSpan? delay = TryConsumeOrGetDelay(perDownload, global, byteCount);
            if (delay is null)
                return;

            await Task.Delay(delay.Value, cancellationToken);
            // Loop back and re-check: a limit may have changed (or been lifted) during the delay.
        }
    }

    private static TimeSpan? TryConsumeOrGetDelay(SpeedLimiter perDownload, SpeedLimiter? global, int byteCount)
    {
        if (global is null)
        {
            lock (perDownload._lock)
                return TryConsumeLocked(perDownload, null, byteCount);
        }

        lock (global._lock)
        lock (perDownload._lock)
            return TryConsumeLocked(perDownload, global, byteCount);
    }

    // Caller holds every lock involved.
    private static TimeSpan? TryConsumeLocked(SpeedLimiter perDownload, SpeedLimiter? global, int byteCount)
    {
        var now = Stopwatch.GetTimestamp();
        var wait1 = perDownload.RefillAndGetWaitLocked(now, byteCount, out var need1);
        var need2 = 0.0;
        var wait2 = global?.RefillAndGetWaitLocked(now, byteCount, out need2) ?? 0;

        var wait = Math.Max(wait1, wait2);
        if (wait > 0)
            return TimeSpan.FromSeconds(wait);

        perDownload._availableTokens -= need1;
        if (global is not null)
            global._availableTokens -= need2;
        return null;
    }

    /// <summary>Refills the bucket and returns how many seconds until <paramref name="byteCount"/>
    /// bytes are available (0 = available now, or unlimited). <paramref name="needed"/> is the
    /// token cost, clamped to the bucket's capacity: the bucket holds at most one second of
    /// allowance, so a read bigger than that could otherwise never be satisfied.</summary>
    private double RefillAndGetWaitLocked(long now, int byteCount, out double needed)
    {
        needed = 0;
        if (_bytesPerSecond is not { } limit)
            return 0;

        var elapsed = Stopwatch.GetElapsedTime(_lastRefillTimestamp, now);
        _lastRefillTimestamp = now;
        // Cap the bucket at one second's worth of allowance so a long idle/unlimited
        // stretch can't accumulate an unbounded burst once a limit is (re)applied.
        _availableTokens = Math.Min(limit, _availableTokens + elapsed.TotalSeconds * limit);

        needed = Math.Min(byteCount, limit);
        return _availableTokens >= needed ? 0 : (needed - _availableTokens) / limit;
    }
}
