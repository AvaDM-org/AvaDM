using AvaDM.Core;
using AvaDM.UI.ViewModels;
using Serilog;

namespace AvaDM.UI.Services;

/// <summary>The host side of <see cref="DownloadManager.QueueFinished"/>: turns the event into the cancellable
/// countdown and, when it elapses, into the queue's when-finished action. Everything it touches (the UI thread,
/// the list of downloads, the countdown length, the action itself) comes in through the constructor, so the whole
/// path from "a queue finished" to "the action ran" can be tested without a window or an OS.</summary>
public sealed class QueueFinishedCoordinator
{
    private readonly Action<Action> _post;
    private readonly Func<Task<IReadOnlyList<DownloadRecord>>> _getAllDownloads;
    private readonly Func<HashSet<Guid>> _activeTransferIds;
    private readonly Func<int> _countdownSeconds;
    private readonly Action<CountdownViewModel?> _countdownChanged;
    private readonly Action<QueueFinishedAction> _runAction;
    private readonly Func<Action, IDisposable>? _startTicker;

    /// <summary>When each queue last finished (or the launch time), so "N downloads completed" counts only this run.</summary>
    private readonly Dictionary<Guid, DateTime> _lastFinishedUtc = new();
    private readonly object _lastFinishedLock = new();
    private readonly DateTime _launchedUtc = DateTime.UtcNow;

    /// <param name="post">Runs an action on the UI thread.</param>
    /// <param name="getAllDownloads">Every download, to count what the queue completed.</param>
    /// <param name="activeTransferIds">Downloads transferring right now; one that appears during the countdown cancels it.</param>
    /// <param name="countdownSeconds">The configured countdown length.</param>
    /// <param name="countdownChanged">Told when a countdown starts (non-null) and when it ends (null), for the window, chip and tray.</param>
    /// <param name="runAction">Runs the when-finished action once a countdown elapses (zero reached or Run now).</param>
    /// <param name="startTicker">Passed to <see cref="CountdownViewModel"/>; null is a one-second dispatcher timer.</param>
    public QueueFinishedCoordinator(
        Action<Action> post,
        Func<Task<IReadOnlyList<DownloadRecord>>> getAllDownloads,
        Func<HashSet<Guid>> activeTransferIds,
        Func<int> countdownSeconds,
        Action<CountdownViewModel?> countdownChanged,
        Action<QueueFinishedAction> runAction,
        Func<Action, IDisposable>? startTicker = null)
    {
        _post = post;
        _getAllDownloads = getAllDownloads;
        _activeTransferIds = activeTransferIds;
        _countdownSeconds = countdownSeconds;
        _countdownChanged = countdownChanged;
        _runAction = runAction;
        _startTicker = startTicker;
    }

    /// <summary>The countdown that is running, or null.</summary>
    public CountdownViewModel? Current { get; private set; }

    /// <summary>Handles <see cref="DownloadManager.QueueFinished"/>. Safe to call from any thread.</summary>
    public void OnQueueFinished(QueueRecord queue)
    {
        DateTime since;
        lock (_lastFinishedLock)
        {
            since = _lastFinishedUtc.GetValueOrDefault(queue.Id, _launchedUtc);
            _lastFinishedUtc[queue.Id] = DateTime.UtcNow;
        }

        // "Do nothing" never shows a countdown.
        if (queue.WhenFinished == QueueFinishedAction.DoNothing)
            return;

        _post(() => _ = StartCountdownAsync(queue, since));
    }

    /// <summary>The countdown for a queue; public so the tests (and the debug harness) can start one without an event.</summary>
    public async Task StartCountdownAsync(QueueRecord queue, DateTime sinceUtc)
    {
        // One countdown at a time; the first finished queue's action wins.
        if (Current is not null)
            return;

        var completed = 0;
        try
        {
            completed = (await _getAllDownloads())
                .Count(r => r.QueueId == queue.Id && r.State == DownloadState.Completed && r.CompletedAtUtc >= sinceUtc);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not count the downloads a queue completed");
        }

        if (Current is not null)
            return;

        // A download that starts or resumes while the countdown runs means the user is not done: cancel, do nothing.
        var running = _activeTransferIds();
        Current = new CountdownViewModel(
            queue, completed, Math.Max(1, _countdownSeconds()),
            () => _activeTransferIds().Any(id => !running.Contains(id)),
            _ => Set(null), _runAction, _startTicker);
        _countdownChanged(Current);
    }

    private void Set(CountdownViewModel? countdown)
    {
        Current = countdown;
        _countdownChanged(countdown);
    }
}
