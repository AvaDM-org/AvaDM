namespace AvaDM.Core;

/// <summary>
/// Pure recurrence maths for a queue's schedule, in the user's local time zone (passed in, so tests
/// and DST are deterministic). A queue is <em>recurring</em> when it has repeat days and a start
/// time, and <em>run-once</em> when it has a date and a start time (one window, same stop-time rules);
/// otherwise it has no schedule of its own and is simply open whenever it is enabled.
/// A window opens at the start time on each repeat day and, if there is a stop time, closes at it
/// (the next day when the stop time is not after the start time, e.g. 22:00-06:00). A window with
/// no stop time never closes by the clock; the manager ends it once the queue runs out of work.
/// Windows are shorter than 24 hours, so at most one is open at any moment.
/// </summary>
public static class QueueSchedule
{
    /// <summary>How far back/forward to look for a repeat day; a weekly pattern repeats within 7.</summary>
    private const int SearchDays = 8;

    public static bool IsRecurring(QueueRecord queue) => queue.RunOnceDate is null && queue.Days != QueueDays.None && queue.StartTime is not null;

    /// <summary>A queue with a single dated run: a date and a start time (see <see cref="QueueRecord.RunOnceDate"/>).</summary>
    public static bool IsRunOnce(QueueRecord queue) => queue.RunOnceDate is not null && queue.StartTime is not null;

    /// <summary>Whether the clock decides when the queue is open at all: recurring or run-once.</summary>
    public static bool HasSchedule(QueueRecord queue) => IsRecurring(queue) || IsRunOnce(queue);

    /// <summary>True once a run-once queue's single window is over: its start has passed and, if it
    /// has a stop time, so has that. Always <c>false</c> for any other queue.</summary>
    public static bool IsRunOncePassed(QueueRecord queue, DateTimeOffset nowUtc, TimeZoneInfo zone)
    {
        if (!IsRunOnce(queue) || ToUtc(queue.RunOnceDate!.Value, queue.StartTime!.Value, zone) > nowUtc)
            return false;
        return queue.StopTime is null || nowUtc >= WindowEnd(queue, queue.RunOnceDate.Value, zone);
    }

    /// <summary>The latest window start at or before <paramref name="nowUtc"/>, or <c>null</c> if the
    /// queue isn't recurring.</summary>
    public static DateTimeOffset? PreviousStart(QueueRecord queue, DateTimeOffset nowUtc, TimeZoneInfo zone) =>
        PreviousOccurrence(queue, nowUtc, zone)?.StartUtc;

    /// <summary>The first window start strictly after <paramref name="nowUtc"/>, or <c>null</c> if the
    /// queue isn't recurring.</summary>
    public static DateTimeOffset? NextStart(QueueRecord queue, DateTimeOffset nowUtc, TimeZoneInfo zone)
    {
        if (IsRunOnce(queue))
        {
            var runStart = ToUtc(queue.RunOnceDate!.Value, queue.StartTime!.Value, zone);
            return runStart > nowUtc ? runStart : null;
        }

        if (!IsRecurring(queue))
            return null;

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, zone).DateTime);
        for (var offset = 0; offset <= SearchDays; offset++)
        {
            var day = today.AddDays(offset);
            if (!RunsOn(queue, day))
                continue;

            var start = ToUtc(day, queue.StartTime!.Value, zone);
            if (start > nowUtc)
                return start;
        }

        return null;
    }

    /// <summary>True while <paramref name="nowUtc"/> is inside a window that has a stop time. A
    /// recurring queue without a stop time is never "inside" a clock window (see the type summary).</summary>
    public static bool IsInsideTimedWindow(QueueRecord queue, DateTimeOffset nowUtc, TimeZoneInfo zone) =>
        queue.StopTime is not null
        && PreviousOccurrence(queue, nowUtc, zone) is { } occurrence
        && nowUtc < WindowEnd(queue, occurrence.Day, zone);

    /// <summary>The next moment the queue's clock state can change: the next window start, or the
    /// current window's end if inside one. <c>null</c> if the queue isn't recurring.</summary>
    public static DateTimeOffset? NextTransition(QueueRecord queue, DateTimeOffset nowUtc, TimeZoneInfo zone)
    {
        var next = NextStart(queue, nowUtc, zone);
        if (queue.StopTime is not null && PreviousOccurrence(queue, nowUtc, zone) is { } occurrence)
        {
            var end = WindowEnd(queue, occurrence.Day, zone);
            if (end > nowUtc && (next is null || end < next))
                return end;
        }

        return next;
    }

    private static (DateOnly Day, DateTimeOffset StartUtc)? PreviousOccurrence(QueueRecord queue, DateTimeOffset nowUtc, TimeZoneInfo zone)
    {
        if (IsRunOnce(queue))
        {
            var runStart = ToUtc(queue.RunOnceDate!.Value, queue.StartTime!.Value, zone);
            return runStart <= nowUtc ? (queue.RunOnceDate.Value, runStart) : null;
        }

        if (!IsRecurring(queue))
            return null;

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, zone).DateTime);
        for (var offset = 0; offset <= SearchDays; offset++)
        {
            var day = today.AddDays(-offset);
            if (!RunsOn(queue, day))
                continue;

            var start = ToUtc(day, queue.StartTime!.Value, zone);
            if (start <= nowUtc)
                return (day, start);
        }

        return null;
    }

    private static DateTimeOffset WindowEnd(QueueRecord queue, DateOnly startDay, TimeZoneInfo zone)
    {
        var stop = queue.StopTime!.Value;
        var endDay = stop > queue.StartTime!.Value ? startDay : startDay.AddDays(1);
        return ToUtc(endDay, stop, zone);
    }

    private static bool RunsOn(QueueRecord queue, DateOnly day)
    {
        // DayOfWeek: Sunday = 0, Monday = 1 ...; QueueDays: Monday = 1, ... Sunday = 64.
        var flag = (QueueDays)(1 << (((int)day.DayOfWeek + 6) % 7));
        return queue.Days.HasFlag(flag);
    }

    /// <summary>A local date and time as an instant. A time that doesn't exist (spring-forward gap)
    /// is read with the pre-gap offset, i.e. it lands the length of the gap later; a time that
    /// occurs twice (fall-back) takes its first occurrence.</summary>
    private static DateTimeOffset ToUtc(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        TimeSpan offset;
        if (zone.IsInvalidTime(local))
            offset = zone.GetUtcOffset(local.AddDays(-1));
        else if (zone.IsAmbiguousTime(local))
            offset = zone.GetAmbiguousTimeOffsets(local).Max();
        else
            offset = zone.GetUtcOffset(local);

        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
