using System.Collections.ObjectModel;
using System.Globalization;
using AvaDM.Core;
using AvaDM.UI.Converters;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>What a row of the queue picker stands for.</summary>
public enum QueueChoiceKind
{
    /// <summary>An existing named queue (Main queue or a user queue).</summary>
    Queue,

    /// <summary>A run-once preset: creates a one-time queue for this download (ScheduleDownloadAsync).</summary>
    RunOnce,

    /// <summary>"Pick date and time…".</summary>
    Custom,
}

/// <summary>One entry of the queue picker: a named queue, or a Run once preset with its date and time.</summary>
public sealed partial class QueueChoiceViewModel : ObservableObject
{
    /// <summary>Called when the row is picked; set by the dialog that owns the picker.</summary>
    public Action<QueueChoiceViewModel>? OnChosen { get; init; }

    [RelayCommand]
    private void Select() => OnChosen?.Invoke(this);

    public QueueChoiceKind Kind { get; init; }
    public Guid? QueueId { get; init; }
    public required string Name { get; init; }

    /// <summary>The grey text after the name: the schedule of a queue, or the date and time of a preset.</summary>
    public string Detail { get; init; } = string.Empty;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>Local start time of a Run once preset.</summary>
    public DateTime? StartLocal { get; init; }

    /// <summary>The queue record, for the "Next run" line.</summary>
    public QueueRecord? Queue { get; init; }

    /// <summary>Label of the closed picker: "Night queue · Mon–Fri, 01:00".</summary>
    public string Summary => HasDetail ? $"{Name} · {Detail}" : Name;
}

/// <summary>
/// The "Start" block shared by Add download and Import downloads (docs/DESIGN.md section 5): Start now / Add to queue,
/// the queue picker (named queues, Run once presets, "Pick date and time…") and the next-run line. The owning dialog reads
/// <see cref="QueueId"/> / <see cref="RunOnceStartLocal"/> at submit time and watches <see cref="IsQueueMode"/> for its
/// button text.
/// </summary>
public sealed partial class StartOptionsViewModel : ObservableObject
{
    private readonly DownloadManager _downloadManager;
    private readonly Action? _onManageQueues;

    public StartOptionsViewModel(DownloadManager downloadManager, Action? onManageQueues = null)
    {
        _downloadManager = downloadManager;
        _onManageQueues = onManageQueues;
        BuildPresets();
        _ = LoadQueuesAsync();
    }

    /// <summary>0 = Start now, 1 = Add to queue (the segmented control's selected index).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQueueMode))]
    [NotifyPropertyChangedFor(nameof(NextRunText))]
    private int _startModeIndex;

    public bool IsQueueMode => StartModeIndex == 1;

    public ObservableCollection<QueueChoiceViewModel> Queues { get; } = new();

    public ObservableCollection<QueueChoiceViewModel> RunOncePresets { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextRunText))]
    [NotifyPropertyChangedFor(nameof(PickerSummary))]
    private QueueChoiceViewModel? _selectedChoice;

    public string PickerSummary => SelectedChoice?.Summary ?? "Main queue";

    /// <summary>Local date picked with "Pick date and time…" (the popover's calendar).</summary>
    [ObservableProperty]
    private DateTimeOffset? _pickedDate = DateTimeOffset.Now.AddHours(1);

    /// <summary>Hours and minutes of the picked time, edited with steppers.</summary>
    [ObservableProperty]
    private double _pickedHour = DateTime.Now.AddHours(1).Hour;

    [ObservableProperty]
    private double _pickedMinute = 0;

    /// <summary>The queue picker flyout is showing its date and time page ("Pick date and time…").</summary>
    [ObservableProperty]
    private bool _isPickingDate;

    /// <summary>The existing queue to add to, or null for "Start now" and for a Run once choice.</summary>
    public Guid? QueueId => IsQueueMode ? SelectedChoice?.QueueId : null;

    /// <summary>The local start time of a Run once choice, or null when starting now / adding to a named queue.</summary>
    public DateTime? RunOnceStartLocal =>
        IsQueueMode && SelectedChoice is { Kind: not QueueChoiceKind.Queue, StartLocal: { } start } ? start : null;

    /// <summary>The error to show when a Run once time has already passed, else null.</summary>
    public string? ValidateRunOnceTime() =>
        RunOnceStartLocal is { } start && start <= DateTime.Now ? "That time has already passed. Pick a later time." : null;

    /// <summary>"Next run: Wed, Sep 30 at 01:00 · AvaDM has to be running", or when it starts.</summary>
    public string NextRunText
    {
        get
        {
            if (!IsQueueMode || SelectedChoice is not { } choice)
                return string.Empty;

            const string Running = "AvaDM has to be running";
            if (choice.Kind != QueueChoiceKind.Queue)
                return choice.StartLocal is { } start ? $"Starts {FormatWhen(start)} · {Running}" : string.Empty;

            if (choice.Queue is { IsDefault: true } or null)
                return "Starts as soon as a download slot is free";

            if (choice.Queue is { } q && QueueSchedule.HasSchedule(q) && QueueSchedule.NextStart(q, DateTimeOffset.UtcNow, TimeZoneInfo.Local) is { } next)
                return $"Next run: {FormatWhen(next.LocalDateTime)} · {Running}";

            return "This queue has no schedule yet. Downloads wait until it is set up.";
        }
    }

    private static string FormatWhen(DateTime local)
    {
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.Date == DateTime.Today ? $"today at {time}"
            : local.Date == DateTime.Today.AddDays(1) ? $"tomorrow at {time}"
            : $"{local.ToString("ddd, MMM d", CultureInfo.InvariantCulture)} at {time}";
    }

    [RelayCommand]
    private void StartPickingDate() => IsPickingDate = true;

    [RelayCommand]
    private void BackToQueues() => IsPickingDate = false;

    private async Task LoadQueuesAsync()
    {
        try
        {
            var queues = await _downloadManager.GetQueuesAsync();
            Dispatcher.UIThread.Post(() =>
            {
                Queues.Clear();
                foreach (var q in queues.Where(q => !q.IsRunOnce).OrderByDescending(q => q.IsDefault).ThenBy(q => q.SortOrder))
                {
                    Queues.Add(new QueueChoiceViewModel
                    {
                        Kind = QueueChoiceKind.Queue,
                        QueueId = q.Id,
                        Name = q.Name,
                        Detail = QueueText.Describe(q),
                        Queue = q,
                        OnChosen = ChooseQueue,
                    });
                }

                // Adding to a queue defaults to the first user queue (the Main queue starts straight away anyway).
                SelectedChoice ??= Queues.FirstOrDefault(c => c.Queue is { IsDefault: false }) ?? Queues.FirstOrDefault();
            });
        }
        catch (Exception)
        {
            // No queue list: the picker just offers the presets.
        }
    }

    private void BuildPresets()
    {
        var now = DateTime.Now;
        var inOneHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddHours(1);
        var tonight = now.Date.AddHours(1);
        if (tonight <= now) tonight = tonight.AddDays(1);
        var morning = now.Date.AddDays(1).AddHours(8);

        RunOncePresets.Add(Preset("In 1 hour", inOneHour));
        RunOncePresets.Add(Preset("Tonight", tonight));
        RunOncePresets.Add(Preset("Tomorrow morning", morning));

        QueueChoiceViewModel Preset(string name, DateTime start) => new()
        {
            Kind = QueueChoiceKind.RunOnce,
            Name = name,
            Detail = start.Date == DateTime.Today
                ? $"Today, {start:HH:mm}"
                : $"{start.ToString("ddd", CultureInfo.InvariantCulture)}, {start:HH:mm}",
            StartLocal = start,
            OnChosen = ChooseQueue,
        };
    }

    private void ChooseQueue(QueueChoiceViewModel choice)
    {
        SelectedChoice = choice;
        StartModeIndex = 1;
    }

    /// <summary>"Pick date and time…" confirmed in its popover.</summary>
    [RelayCommand]
    private void ApplyPickedDateTime()
    {
        if (PickedDate is not { } date)
            return;

        var start = new DateTime(date.Year, date.Month, date.Day, (int)PickedHour, (int)PickedMinute, 0, DateTimeKind.Local);
        IsPickingDate = false;
        SelectedChoice = new QueueChoiceViewModel
        {
            Kind = QueueChoiceKind.Custom,
            Name = "Run once",
            Detail = FormatHelpers.FormatRelativeDate(start),
            StartLocal = start,
        };
        StartModeIndex = 1;
    }

    [RelayCommand]
    private void ManageQueues() => _onManageQueues?.Invoke();

    partial void OnStartModeIndexChanged(int value)
    {
        if (value == 1)
            SelectedChoice ??= Queues.FirstOrDefault(c => c.Queue is { IsDefault: false }) ?? Queues.FirstOrDefault() ?? RunOncePresets.FirstOrDefault();
    }
}
