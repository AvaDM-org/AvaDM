using AvaDM.Core;
using Xunit;

namespace AvaDM.Core.Tests;

public sealed class QueueScheduleTests
{
    // Fixed offsets keep most tests independent of the machine's tz database; the DST tests use a real zone.
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    private static QueueRecord Queue(QueueDays days, string? start, string? stop) =>
        new(Guid.NewGuid(), "q", true, false, days,
            start is null ? null : TimeOnly.Parse(start), stop is null ? null : TimeOnly.Parse(stop), null, QueueFinishedAction.DoNothing, 1);

    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso);

    [Fact]
    public void NoDaysOrNoStart_IsNotRecurring()
    {
        Assert.False(QueueSchedule.IsRecurring(Queue(QueueDays.None, "01:00", "07:00")));
        Assert.False(QueueSchedule.IsRecurring(Queue(QueueDays.Everyday, null, null)));
        Assert.Null(QueueSchedule.NextStart(Queue(QueueDays.None, "01:00", null), At("2026-09-30T00:00:00Z"), Utc));
        Assert.Null(QueueSchedule.NextTransition(Queue(QueueDays.None, "01:00", null), At("2026-09-30T00:00:00Z"), Utc));
    }

    [Theory]
    [InlineData("2026-09-30T00:59:00Z", false)] // Wed, before the window
    [InlineData("2026-09-30T01:00:00Z", true)]  // opens exactly at start
    [InlineData("2026-09-30T06:59:59Z", true)]
    [InlineData("2026-09-30T07:00:00Z", false)] // closes exactly at stop
    public void SameDayWindow_IsOpenBetweenStartAndStop(string now, bool open) =>
        Assert.Equal(open, QueueSchedule.IsInsideTimedWindow(Queue(QueueDays.Weekdays, "01:00", "07:00"), At(now), Utc));

    [Fact]
    public void WeekendDay_OfAWeekdaysQueue_IsClosed() =>
        Assert.False(QueueSchedule.IsInsideTimedWindow(Queue(QueueDays.Weekdays, "01:00", "07:00"), At("2026-10-03T03:00:00Z"), Utc)); // Saturday

    [Theory]
    [InlineData("2026-09-30T21:59:00Z", false)] // Wed evening, before
    [InlineData("2026-09-30T23:30:00Z", true)]  // Wed, after start
    [InlineData("2026-10-01T05:59:00Z", true)]  // Thu early morning: still Wednesday's window
    [InlineData("2026-10-01T06:00:00Z", false)]
    public void OvernightWindow_SpansMidnight(string now, bool open) =>
        Assert.Equal(open, QueueSchedule.IsInsideTimedWindow(Queue(QueueDays.Wednesday, "22:00", "06:00"), At(now), Utc));

    [Fact]
    public void OvernightWindow_StartingFridayRunsIntoSaturdayEvenIfSaturdayIsNotARepeatDay() =>
        Assert.True(QueueSchedule.IsInsideTimedWindow(Queue(QueueDays.Friday, "22:00", "06:00"), At("2026-10-03T02:00:00Z"), Utc));

    [Fact]
    public void NoStopTime_IsNeverInsideATimedWindow() =>
        Assert.False(QueueSchedule.IsInsideTimedWindow(Queue(QueueDays.Everyday, "01:00", null), At("2026-09-30T03:00:00Z"), Utc));

    [Fact]
    public void NextStart_SkipsToTheNextRepeatDay()
    {
        var queue = Queue(QueueDays.Monday | QueueDays.Friday, "01:00", "07:00");

        // Wed 30 Sep 2026 -> next Friday 2 Oct 01:00.
        Assert.Equal(At("2026-10-02T01:00:00Z"), QueueSchedule.NextStart(queue, At("2026-09-30T12:00:00Z"), Utc));
        // Exactly at a start the *next* one is returned (strictly after now).
        Assert.Equal(At("2026-10-05T01:00:00Z"), QueueSchedule.NextStart(queue, At("2026-10-02T01:00:00Z"), Utc));
    }

    [Fact]
    public void PreviousStart_IsTheLatestStartAtOrBeforeNow()
    {
        var queue = Queue(QueueDays.Monday | QueueDays.Friday, "01:00", null);

        Assert.Equal(At("2026-09-28T01:00:00Z"), QueueSchedule.PreviousStart(queue, At("2026-09-30T12:00:00Z"), Utc));
        Assert.Equal(At("2026-10-02T01:00:00Z"), QueueSchedule.PreviousStart(queue, At("2026-10-02T01:00:00Z"), Utc));
    }

    [Fact]
    public void NextTransition_InsideWindowIsTheStop_OutsideIsTheNextStart()
    {
        var queue = Queue(QueueDays.Everyday, "01:00", "07:00");

        Assert.Equal(At("2026-09-30T07:00:00Z"), QueueSchedule.NextTransition(queue, At("2026-09-30T03:00:00Z"), Utc));
        Assert.Equal(At("2026-10-01T01:00:00Z"), QueueSchedule.NextTransition(queue, At("2026-09-30T08:00:00Z"), Utc));
        Assert.Equal(At("2026-09-30T01:00:00Z"), QueueSchedule.NextTransition(queue, At("2026-09-30T00:30:00Z"), Utc));
    }

    [Fact]
    public void LocalTime_UsesTheZoneOffset()
    {
        // New York is UTC-4 in September (EDT): 01:00 local = 05:00Z.
        var queue = Queue(QueueDays.Everyday, "01:00", "07:00");

        Assert.Equal(At("2026-09-30T05:00:00Z"), QueueSchedule.NextStart(queue, At("2026-09-30T04:00:00Z"), NewYork));
        Assert.True(QueueSchedule.IsInsideTimedWindow(queue, At("2026-09-30T05:30:00Z"), NewYork));
        Assert.False(QueueSchedule.IsInsideTimedWindow(queue, At("2026-09-30T04:30:00Z"), NewYork));
    }

    [Fact]
    public void SpringForwardGap_StartInTheGapRunsTheLengthOfTheGapLater()
    {
        // 8 Mar 2026: 02:00 EST jumps to 03:00 EDT, so 02:30 local does not exist.
        var queue = Queue(QueueDays.Sunday, "02:30", "05:00");

        var start = QueueSchedule.NextStart(queue, At("2026-03-08T00:00:00Z"), NewYork);

        Assert.Equal(At("2026-03-08T07:30:00Z"), start); // 03:30 EDT
    }

    [Fact]
    public void FallBackOverlap_StartInTheRepeatedHourUsesTheFirstOccurrence()
    {
        // 1 Nov 2026: 02:00 EDT falls back to 01:00 EST, so 01:30 local happens twice.
        var queue = Queue(QueueDays.Sunday, "01:30", "05:00");

        var start = QueueSchedule.NextStart(queue, At("2026-11-01T00:00:00Z"), NewYork);

        Assert.Equal(At("2026-11-01T05:30:00Z"), start); // 01:30 EDT, the first one
    }

    [Fact]
    public void WindowAcrossTheFallBackNight_EndsAtItsStopInLocalTime()
    {
        var queue = Queue(QueueDays.Saturday, "22:00", "06:00");

        // Sat 31 Oct 22:00 EDT = 02:00Z on 1 Nov; ends Sun 1 Nov 06:00 EST = 11:00Z (an hour longer than usual).
        Assert.Equal(At("2026-11-01T11:00:00Z"), QueueSchedule.NextTransition(queue, At("2026-11-01T03:00:00Z"), NewYork));
    }

    private static QueueRecord RunOnce(string date, string start, string? stop = null) =>
        Queue(QueueDays.None, start, stop) with { RunOnceDate = DateOnly.Parse(date) };

    [Fact]
    public void RunOnce_HasAScheduleButIsNotRecurring()
    {
        var queue = RunOnce("2026-10-05", "03:30");

        Assert.True(QueueSchedule.IsRunOnce(queue));
        Assert.True(QueueSchedule.HasSchedule(queue));
        Assert.False(QueueSchedule.IsRecurring(queue));
        Assert.False(QueueSchedule.HasSchedule(Queue(QueueDays.None, "03:30", null)));
    }

    [Fact]
    public void RunOnce_NextStartIsItsOnlyStart_AndNullOnceItHasPassed()
    {
        var queue = RunOnce("2026-10-05", "03:30");

        Assert.Equal(At("2026-10-05T03:30:00Z"), QueueSchedule.NextStart(queue, At("2026-09-30T00:00:00Z"), Utc));
        Assert.Equal(At("2026-10-05T03:30:00Z"), QueueSchedule.NextTransition(queue, At("2026-10-05T03:29:00Z"), Utc));
        Assert.Null(QueueSchedule.NextStart(queue, At("2026-10-05T03:30:00Z"), Utc));
        Assert.Equal(At("2026-10-05T03:30:00Z"), QueueSchedule.PreviousStart(queue, At("2026-12-01T00:00:00Z"), Utc));
    }

    [Theory]
    [InlineData("2026-10-05T03:29:00Z", false)]
    [InlineData("2026-10-05T03:30:00Z", true)]
    [InlineData("2026-10-05T04:59:59Z", true)]
    [InlineData("2026-10-05T05:00:00Z", false)] // closed for good at the stop time
    [InlineData("2026-10-06T03:45:00Z", false)] // a run-once queue doesn't repeat
    public void RunOnce_WithAStopTime_IsOpenOnlyInItsOneWindow(string now, bool open) =>
        Assert.Equal(open, QueueSchedule.IsInsideTimedWindow(RunOnce("2026-10-05", "03:30", "05:00"), At(now), Utc));

    [Theory]
    [InlineData("2026-10-05T03:29:00Z", false)]
    [InlineData("2026-10-05T03:30:00Z", true)]  // no stop time: over as soon as it has started
    public void RunOnce_WithoutAStopTime_IsPassedOnceStarted(string now, bool passed) =>
        Assert.Equal(passed, QueueSchedule.IsRunOncePassed(RunOnce("2026-10-05", "03:30"), At(now), Utc));

    [Theory]
    [InlineData("2026-10-05T04:59:00Z", false)]
    [InlineData("2026-10-05T05:00:00Z", true)]
    public void RunOnce_WithAStopTime_IsPassedAtTheStopTime(string now, bool passed) =>
        Assert.Equal(passed, QueueSchedule.IsRunOncePassed(RunOnce("2026-10-05", "03:30", "05:00"), At(now), Utc));

    [Fact]
    public void RunOnce_IsPassedNeverForOtherQueues() =>
        Assert.False(QueueSchedule.IsRunOncePassed(Queue(QueueDays.Everyday, "01:00", "02:00"), At("2030-01-01T00:00:00Z"), Utc));
}
