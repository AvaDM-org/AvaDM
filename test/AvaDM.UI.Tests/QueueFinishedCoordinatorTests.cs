using AvaDM.Core;
using AvaDM.UI.Services;
using AvaDM.UI.ViewModels;
using Xunit;

namespace AvaDM.UI.Tests;

/// <summary>The host path of a finished queue: event -> countdown -> when-finished action, with a hand-driven clock
/// and a recording action instead of the OS.</summary>
public class QueueFinishedCoordinatorTests
{
    private sealed class Harness
    {
        public readonly List<QueueFinishedAction> Ran = [];
        public readonly List<CountdownViewModel?> Changes = [];
        public HashSet<Guid> Active = [];
        public List<DownloadRecord> Downloads = [];
        public int Seconds = 3;
        private Action? _tick;
        public int TickersStarted;
        public int TickersStopped;

        public QueueFinishedCoordinator Coordinator { get; }

        public Harness()
        {
            Coordinator = new QueueFinishedCoordinator(
                post: action => action(),
                getAllDownloads: () => Task.FromResult<IReadOnlyList<DownloadRecord>>(Downloads),
                activeTransferIds: () => Active,
                countdownSeconds: () => Seconds,
                countdownChanged: Changes.Add,
                runAction: Ran.Add,
                startTicker: tick =>
                {
                    _tick = tick;
                    TickersStarted++;
                    return new Stop(this);
                });
        }

        /// <summary>One second passes (a stopped countdown no longer ticks, like a stopped timer).</summary>
        public void Tick(int times = 1)
        {
            for (var i = 0; i < times; i++)
                if (TickersStopped < TickersStarted)
                    _tick?.Invoke();
        }

        private sealed class Stop(Harness owner) : IDisposable
        {
            public void Dispose() => owner.TickersStopped++;
        }
    }

    private static QueueRecord Queue(QueueFinishedAction action, string name = "Night queue") =>
        new(Guid.NewGuid(), name, true, false, QueueDays.None, null, null, null, action, 1);

    private static DownloadRecord Completed(Guid queueId, DateTime completedAtUtc) =>
        new(Guid.NewGuid(), "http://x/f", "/tmp/f", DownloadState.Completed, 1, 1, DateTime.UtcNow, null, 0, QueueId: queueId, CompletedAtUtc: completedAtUtc);

    [Theory]
    [InlineData(QueueFinishedAction.Shutdown)]
    [InlineData(QueueFinishedAction.Sleep)]
    [InlineData(QueueFinishedAction.QuitApp)]
    public void FinishedQueue_RunsItsActionOnceTheCountdownReachesZero(QueueFinishedAction action)
    {
        var h = new Harness { Seconds = 3 };

        h.Coordinator.OnQueueFinished(Queue(action));

        Assert.NotNull(h.Coordinator.Current);
        Assert.Equal(3, h.Coordinator.Current!.Remaining);
        h.Tick(2);
        Assert.Empty(h.Ran); // not yet
        Assert.NotNull(h.Coordinator.Current);

        h.Tick();
        Assert.Equal([action], h.Ran);
        Assert.Null(h.Coordinator.Current);
        Assert.Null(h.Changes[^1]); // window, chip and tray are told it ended

        h.Tick(5);
        Assert.Equal([action], h.Ran); // and it never runs twice
    }

    [Fact]
    public void FinishedQueue_WithDoNothing_ShowsNoCountdown()
    {
        var h = new Harness();

        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.DoNothing));
        h.Tick(10);

        Assert.Null(h.Coordinator.Current);
        Assert.Empty(h.Changes);
        Assert.Empty(h.Ran);
    }

    [Fact]
    public void Cancelling_RunsNothing_AndStopsTheTimer()
    {
        var h = new Harness { Seconds = 3 };
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Shutdown));

        h.Tick();
        h.Coordinator.Current!.Cancel();
        h.Tick(10);

        Assert.Empty(h.Ran);
        Assert.Null(h.Coordinator.Current);
        Assert.Equal(1, h.TickersStopped);
    }

    [Fact]
    public void RunNow_RunsTheActionAtOnce()
    {
        var h = new Harness { Seconds = 30 };
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Sleep));

        h.Coordinator.Current!.RunNow();

        Assert.Equal([QueueFinishedAction.Sleep], h.Ran);
        Assert.Null(h.Coordinator.Current);
    }

    [Fact]
    public void ADownloadStartingDuringTheCountdown_CancelsIt()
    {
        var h = new Harness { Seconds = 5 };
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Shutdown));
        h.Tick();

        h.Active = [Guid.NewGuid()]; // the user started something else
        h.Tick(10);

        Assert.Empty(h.Ran);
        Assert.Null(h.Coordinator.Current);
    }

    [Fact]
    public void ADownloadThatWasStillShownRunningWhenTheCountdownStarted_DoesNotCancelIt()
    {
        // The list's last row can lag a moment behind the core and still read Running when the queue finishes.
        var lingering = Guid.NewGuid();
        var h = new Harness { Seconds = 2, Active = [lingering] };
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Shutdown));

        h.Tick(2);

        Assert.Equal([QueueFinishedAction.Shutdown], h.Ran);
    }

    [Fact]
    public void WhileACountdownRuns_AnotherFinishedQueueIsIgnored_TheFirstActionWins()
    {
        var h = new Harness { Seconds = 2 };
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Sleep, "First"));
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Shutdown, "Second"));

        Assert.Equal(1, h.TickersStarted);
        h.Tick(2);

        Assert.Equal([QueueFinishedAction.Sleep], h.Ran);
    }

    [Fact]
    public void AfterACountdownWasCancelled_TheNextFinishStartsANewOne()
    {
        var h = new Harness { Seconds = 2 };
        var queue = Queue(QueueFinishedAction.Shutdown);
        h.Coordinator.OnQueueFinished(queue);
        h.Coordinator.Current!.Cancel();

        h.Coordinator.OnQueueFinished(queue);
        h.Tick(2);

        Assert.Equal([QueueFinishedAction.Shutdown], h.Ran);
        Assert.Equal(2, h.TickersStarted);
    }

    [Fact]
    public void Subtitle_CountsOnlyWhatThisQueueCompletedSinceItLastFinished()
    {
        var queue = Queue(QueueFinishedAction.Shutdown);
        var h = new Harness
        {
            Downloads =
            [
                Completed(queue.Id, DateTime.UtcNow.AddMinutes(1)),
                Completed(queue.Id, DateTime.UtcNow.AddMinutes(2)),
                Completed(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(1)),   // another queue's
                Completed(queue.Id, DateTime.UtcNow.AddDays(-1)),           // before the app started
            ],
        };

        h.Coordinator.OnQueueFinished(queue);

        Assert.Equal("Night queue finished · 2 downloads completed", h.Coordinator.Current!.Subtitle);
    }

    [Fact]
    public void ACountdownLengthOfZeroOrLess_StillCountsDownAtLeastOneSecond()
    {
        var h = new Harness { Seconds = 0 };
        h.Coordinator.OnQueueFinished(Queue(QueueFinishedAction.Shutdown));

        Assert.Empty(h.Ran);
        h.Tick();

        Assert.Equal([QueueFinishedAction.Shutdown], h.Ran);
    }

    [Fact]
    public void AFailingDownloadList_StillStartsTheCountdown()
    {
        var ran = new List<QueueFinishedAction>();
        var coordinator = new QueueFinishedCoordinator(
            action => action(), () => throw new InvalidOperationException("db is busy"), () => [], () => 1, _ => { }, ran.Add, tick => new Noop());

        coordinator.OnQueueFinished(Queue(QueueFinishedAction.Shutdown));

        Assert.NotNull(coordinator.Current); // the count is cosmetic; the action must not depend on it
    }

    private sealed class Noop : IDisposable
    {
        public void Dispose() { }
    }
}
