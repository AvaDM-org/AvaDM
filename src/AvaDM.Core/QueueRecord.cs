namespace AvaDM.Core;

/// <summary>Weekdays a queue opens on. Persisted as this raw bitmask - append only.</summary>
[Flags]
public enum QueueDays
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    Weekends = Saturday | Sunday,
    Everyday = Weekdays | Weekends,
}

/// <summary>What happens once every item in a queue has completed or failed. Persisted as a raw
/// int - append only. Core only raises the event; the host runs the OS action.</summary>
public enum QueueFinishedAction
{
    DoNothing,
    QuitApp,
    Shutdown,
    Sleep,
}

/// <summary>
/// A named download queue. The recurrence (<see cref="Days"/>, <see cref="StartTime"/>,
/// <see cref="StopTime"/>) is in the user's local time; core stores it as written and the
/// recurrence engine interprets it. A queue with no <see cref="Days"/> never opens on its own.
/// The default queue (<see cref="MainQueueId"/>) is always enabled, has no schedule and can't be
/// deleted; <see cref="DownloadRepository"/> enforces that.
/// </summary>
/// <param name="MaxConcurrent">Simultaneous downloads for this queue; <c>null</c> = bounded only by the global cap.</param>
/// <param name="SortOrder">Position in the queue list; assigned on insert.</param>
/// <param name="RunOnceDate">Local date of a run-once queue's single run (together with <see cref="StartTime"/>
/// and the optional <see cref="StopTime"/>); <c>null</c> for ordinary queues. Mutually exclusive with
/// <see cref="Days"/>. Run-once queues back "Schedule for later" and are removed by the manager once
/// their run has passed and nothing in them is unfinished.</param>
public sealed record QueueRecord(
    Guid Id,
    string Name,
    bool Enabled,
    bool IsDefault,
    QueueDays Days,
    TimeOnly? StartTime,
    TimeOnly? StopTime,
    int? MaxConcurrent,
    QueueFinishedAction WhenFinished,
    int SortOrder,
    DateOnly? RunOnceDate = null)
{
    public bool IsRunOnce => RunOnceDate is not null;

    /// <summary>Well-known id of the default "Main queue", so existing rows can be backfilled to it
    /// without a lookup.</summary>
    public static readonly Guid MainQueueId = new("00000000-0000-0000-0000-000000000001");
}

/// <summary>What happens to a queue's downloads when the queue is deleted.</summary>
public enum QueueDeleteMode
{
    /// <summary>Keep the downloads and move them to the Main queue (the safe default).</summary>
    MoveToMain,

    /// <summary>Remove them from the list, cancelling any that are running. Files on disk are left alone.</summary>
    RemoveFromList,

    /// <summary>Remove them from the list and delete their files (the finished file, or the partial <c>.avadm</c> one).</summary>
    RemoveAndDeleteFiles,
}
