using System.Globalization;
using AvaDM.Core;

namespace AvaDM.UI.Services;

/// <summary>Plain-language descriptions of queues and their schedules, shared by the Add download queue picker, the status
/// cell and the Scheduler.</summary>
public static class QueueText
{
    private static readonly (QueueDays Day, string Short)[] Days =
    [
        (QueueDays.Monday, "Mon"), (QueueDays.Tuesday, "Tue"), (QueueDays.Wednesday, "Wed"), (QueueDays.Thursday, "Thu"),
        (QueueDays.Friday, "Fri"), (QueueDays.Saturday, "Sat"), (QueueDays.Sunday, "Sun"),
    ];

    /// <summary>"Mon–Fri", "Sat, Sun", "Every day", "Mon, Wed, Fri"; empty for no days.</summary>
    public static string DaysText(QueueDays days)
    {
        if (days == QueueDays.None) return string.Empty;
        if (days == QueueDays.Everyday) return "Every day";
        if (days == QueueDays.Weekdays) return "Mon–Fri";
        if (days == QueueDays.Weekends) return "Sat, Sun";

        var names = Days.Where(d => days.HasFlag(d.Day)).Select(d => d.Short).ToList();
        return string.Join(", ", names);
    }

    public static string TimeText(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"always on" (Main), "Mon–Fri, 01:00", "Mon–Fri, 01:00–06:00", "Fri, Oct 2 · 01:00", "no schedule", "off".</summary>
    public static string Describe(QueueRecord queue)
    {
        if (queue.IsDefault) return "always on";
        if (!queue.Enabled) return "off";

        if (queue.RunOnceDate is { } date && queue.StartTime is { } once)
            return $"{date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)} · {TimeText(once)}";

        if (queue.StartTime is not { } start || queue.Days == QueueDays.None)
            return "no schedule";

        var time = queue.StopTime is { } stop ? $"{TimeText(start)}–{TimeText(stop)}" : TimeText(start);
        return $"{DaysText(queue.Days)}, {time}";
    }
}
