using System.Collections.ObjectModel;
using System.Globalization;
using AvaDM.Core;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>One entry of the Scheduler's queue list (a named queue, or a one-time queue).</summary>
public sealed partial class QueueItemViewModel : ObservableObject
{
    public QueueItemViewModel(QueueRecord record, int downloadCount, Action<QueueItemViewModel> onToggled)
    {
        Record = record;
        _onToggled = onToggled;
        _isEnabled = record.Enabled;
        DownloadCount = downloadCount;
    }

    private readonly Action<QueueItemViewModel> _onToggled;

    public QueueRecord Record { get; private set; }

    /// <summary>Takes the saved record (after an edit) and refreshes the list line.</summary>
    public void Update(QueueRecord record)
    {
        Record = record;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(SubText));
    }

    public Guid Id => Record.Id;
    public string Name => Record.Name;
    public bool IsDefault => Record.IsDefault;
    public bool CanToggle => !Record.IsDefault;
    public int DownloadCount { get; }

    /// <summary>The queue's on/off switch (not shown for the Main queue, which is always on).</summary>
    [ObservableProperty]
    private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        if (value != Record.Enabled)
            _onToggled(this);
    }

    /// <summary>"Always on", "Mon–Fri · 01:00 to 07:00", "Fri, Oct 2 · 01:00 · 1 download".</summary>
    public string SubText
    {
        get
        {
            if (Record.IsDefault)
                return "Always on";

            var plural = DownloadCount == 1 ? "download" : "downloads";
            if (Record.RunOnceDate is { } date && Record.StartTime is { } once)
                return $"{date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)} · {QueueText.TimeText(once)} · {DownloadCount} {plural}";

            if (Record.StartTime is not { } start || Record.Days == QueueDays.None)
                return "No schedule";

            var time = Record.StopTime is { } stop ? $"{QueueText.TimeText(start)} to {QueueText.TimeText(stop)}" : QueueText.TimeText(start);
            return $"{QueueText.DaysText(Record.Days)} · {time}";
        }
    }
}

/// <summary>A day toggle of the weekly recurrence.</summary>
public sealed partial class DayChipViewModel : ObservableObject
{
    public DayChipViewModel(string name, QueueDays flag, Action changed)
    {
        Name = name;
        Flag = flag;
        _changed = changed;
    }

    private readonly Action _changed;

    public string Name { get; }
    public QueueDays Flag { get; }

    [ObservableProperty]
    private bool _isChecked;

    partial void OnIsCheckedChanged(bool value)
    {
        _ = value;
        _changed();
    }
}

/// <summary>What happens to a deleted queue's downloads.</summary>
public sealed record DeleteQueueOption(string Label, string Description, QueueDeleteMode Mode);

/// <summary>
/// The Scheduler window (docs/DESIGN.md section 9): the queue list (named queues, then the "One-time" group of run-once
/// queues) on the left and the editor for the selected queue on the right - name, Weekly / Once, day chips, start and
/// stop time, cap, what happens when the queue finishes, and when it next runs. Changes apply immediately (the editor
/// has no Save button): each edit is written back through <see cref="DownloadManager.UpdateQueueAsync"/> a moment
/// after the last keystroke, and an invalid value is shown inline and not saved.
/// </summary>
public sealed partial class SchedulerViewModel : ViewModelBase
{
    private static readonly TimeSpan PersistDelay = TimeSpan.FromMilliseconds(350);

    /// <summary>Display order of the When finished segmented control.</summary>
    private static readonly QueueFinishedAction[] FinishedOrder =
        [QueueFinishedAction.DoNothing, QueueFinishedAction.QuitApp, QueueFinishedAction.Sleep, QueueFinishedAction.Shutdown];

    private readonly DownloadManager _downloadManager;
    private readonly DownloadSettings _settings;
    private readonly Action _close;
    private readonly DispatcherTimer _persistTimer;
    private bool _loading;
    private QueueRecord? _editing;

    public ObservableCollection<QueueItemViewModel> Queues { get; } = new();

    public ObservableCollection<QueueItemViewModel> OneTime { get; } = new();

    public ObservableCollection<DayChipViewModel> Days { get; }

    public IReadOnlyList<DeleteQueueOption> DeleteOptions { get; } =
    [
        new("Move to Main queue", "Keep the downloads and move them to the Main queue.", QueueDeleteMode.MoveToMain),
        new("Remove from list", "Remove them from the list. Files on disk are kept.", QueueDeleteMode.RemoveFromList),
        new("Remove and delete files", "Remove them and delete their files from disk.", QueueDeleteMode.RemoveAndDeleteFiles),
    ];

    [ObservableProperty]
    private DeleteQueueOption _selectedDeleteOption;

    [ObservableProperty]
    private bool _isDeleteDialogOpen;

    [ObservableProperty]
    private QueueItemViewModel? _selected;

    // ----- editor state -----

    [ObservableProperty] private string _editName = string.Empty;

    /// <summary>0 = Weekly, 1 = Once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeekly))]
    [NotifyPropertyChangedFor(nameof(IsOnce))]
    private int _editRunsIndex;

    [ObservableProperty] private DateTimeOffset? _editDate;
    [ObservableProperty] private string _editStartText = "01:00";
    [ObservableProperty] private bool _editStopEnabled;
    [ObservableProperty] private string _editStopText = "07:00";
    [ObservableProperty] private bool _editCapEnabled;
    [ObservableProperty] private double _editCap = 2;
    [ObservableProperty] private int _editFinishedIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty] private string _nextRunText = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool IsWeekly => EditRunsIndex == 0;
    public bool IsOnce => EditRunsIndex == 1;
    public bool HasSelection => Selected is not null;
    public bool IsMain => Selected?.IsDefault == true;
    public bool ShowSchedule => HasSelection && !IsMain;
    public bool CanDelete => ShowSchedule;
    public string StopHint => $"With a stop time, running downloads go back to the queue at {(TryParseTime(EditStopText, out var t) ? QueueText.TimeText(t) : "that time")} and carry on at the next run. Overnight windows work.";
    public string GlobalCapText => $"The global limit of {_settings.DefaultMaxConcurrentDownloads} still applies";

    public SchedulerViewModel(DownloadManager downloadManager, DownloadSettings settings, Action close)
    {
        _downloadManager = downloadManager;
        _settings = settings;
        _close = close;
        _selectedDeleteOption = DeleteOptions[0];

        Days = new ObservableCollection<DayChipViewModel>(
        [
            new("Mon", QueueDays.Monday, SchedulePersist), new("Tue", QueueDays.Tuesday, SchedulePersist),
            new("Wed", QueueDays.Wednesday, SchedulePersist), new("Thu", QueueDays.Thursday, SchedulePersist),
            new("Fri", QueueDays.Friday, SchedulePersist), new("Sat", QueueDays.Saturday, SchedulePersist),
            new("Sun", QueueDays.Sunday, SchedulePersist),
        ]);

        _persistTimer = new DispatcherTimer { Interval = PersistDelay };
        _persistTimer.Tick += async (_, _) =>
        {
            _persistTimer.Stop();
            await PersistAsync();
        };

        _ = ReloadAsync(selectId: null);
    }

    // ----- loading -----

    public async Task ReloadAsync(Guid? selectId)
    {
        var queues = await _downloadManager.GetQueuesAsync();
        var downloads = await _downloadManager.GetAllDownloadsAsync();
        var counts = downloads.GroupBy(d => d.QueueId).ToDictionary(g => g.Key, g => g.Count());

        Dispatcher.UIThread.Post(() =>
        {
            var keep = selectId ?? Selected?.Id;
            Queues.Clear();
            OneTime.Clear();
            foreach (var q in queues.OrderByDescending(q => q.IsDefault).ThenBy(q => q.SortOrder))
            {
                var item = new QueueItemViewModel(q, counts.GetValueOrDefault(q.Id), OnToggled);
                (q.IsRunOnce ? OneTime : Queues).Add(item);
            }

            Select(Queues.Concat(OneTime).FirstOrDefault(i => i.Id == keep) ?? Queues.FirstOrDefault());
        });
    }

    public void Select(QueueItemViewModel? item)
    {
        if (ReferenceEquals(item, Selected) && item is not null)
            return;

        Selected = item;
    }

    partial void OnSelectedChanged(QueueItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsMain));
        OnPropertyChanged(nameof(ShowSchedule));
        OnPropertyChanged(nameof(CanDelete));
        LoadEditor(value?.Record);
    }

    private void LoadEditor(QueueRecord? q)
    {
        _persistTimer.Stop();
        _loading = true;
        try
        {
            _editing = q;
            ErrorMessage = null;
            if (q is null)
                return;

            EditName = q.Name;
            EditRunsIndex = q.IsRunOnce ? 1 : 0;
            EditDate = q.RunOnceDate is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), DateTimeOffset.Now.Offset) : DateTimeOffset.Now.AddDays(1);
            foreach (var chip in Days)
                chip.IsChecked = q.Days.HasFlag(chip.Flag);
            EditStartText = QueueText.TimeText(q.StartTime ?? new TimeOnly(1, 0));
            EditStopEnabled = q.StopTime is not null;
            EditStopText = QueueText.TimeText(q.StopTime ?? new TimeOnly(7, 0));
            EditCapEnabled = q.MaxConcurrent is not null;
            EditCap = q.MaxConcurrent ?? 2;
            EditFinishedIndex = Math.Max(0, Array.IndexOf(FinishedOrder, q.WhenFinished));
        }
        finally
        {
            _loading = false;
        }

        UpdateNextRun(q);
        OnPropertyChanged(nameof(StopHint));
    }

    // ----- editing -----

    partial void OnEditNameChanged(string value) { _ = value; SchedulePersist(); }
    partial void OnEditRunsIndexChanged(int value) { _ = value; SchedulePersist(); }
    partial void OnEditDateChanged(DateTimeOffset? value) { _ = value; SchedulePersist(); }
    partial void OnEditStartTextChanged(string value) { _ = value; SchedulePersist(); }
    partial void OnEditStopEnabledChanged(bool value) { _ = value; SchedulePersist(); }
    partial void OnEditStopTextChanged(string value) { _ = value; OnPropertyChanged(nameof(StopHint)); SchedulePersist(); }
    partial void OnEditCapEnabledChanged(bool value) { _ = value; SchedulePersist(); }
    partial void OnEditCapChanged(double value) { _ = value; SchedulePersist(); }
    partial void OnEditFinishedIndexChanged(int value) { _ = value; SchedulePersist(); }

    private void SchedulePersist()
    {
        if (_loading || _editing is null)
            return;

        _persistTimer.Stop();
        _persistTimer.Start();
    }

    [RelayCommand]
    private void SetDays(string which)
    {
        var set = which switch
        {
            "weekdays" => QueueDays.Weekdays,
            "weekends" => QueueDays.Weekends,
            _ => QueueDays.Everyday,
        };

        _loading = true;
        foreach (var chip in Days)
            chip.IsChecked = set.HasFlag(chip.Flag);
        _loading = false;
        SchedulePersist();
    }

    private static bool TryParseTime(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>Builds the record from the editor, validates it, and saves it. An invalid value is shown inline and not saved.</summary>
    private async Task PersistAsync()
    {
        if (_editing is not { } q || Selected is not { } item)
            return;

        ErrorMessage = null;
        var updated = q with
        {
            Name = EditName,
            Enabled = item.IsDefault || item.IsEnabled,
            MaxConcurrent = EditCapEnabled ? (int)EditCap : null,
            WhenFinished = FinishedOrder[Math.Clamp(EditFinishedIndex, 0, FinishedOrder.Length - 1)],
        };

        if (!q.IsDefault)
        {
            if (string.IsNullOrWhiteSpace(EditName))
            {
                ErrorMessage = "Give the queue a name.";
                return;
            }

            if (!TryParseTime(EditStartText, out var start))
            {
                ErrorMessage = "Enter the start time as 24-hour HH:mm, for example 01:00.";
                return;
            }

            TimeOnly? stop = null;
            if (EditStopEnabled)
            {
                if (!TryParseTime(EditStopText, out var s))
                {
                    ErrorMessage = "Enter the stop time as 24-hour HH:mm, for example 07:00.";
                    return;
                }

                if (s == start)
                {
                    ErrorMessage = "Start and stop time can't be the same.";
                    return;
                }

                stop = s;
            }

            if (IsOnce)
            {
                if (EditDate is not { } date)
                {
                    ErrorMessage = "Pick the date of the run.";
                    return;
                }

                updated = updated with { RunOnceDate = DateOnly.FromDateTime(date.Date), Days = QueueDays.None, StartTime = start, StopTime = stop };
            }
            else
            {
                var days = Days.Where(d => d.IsChecked).Aggregate(QueueDays.None, (acc, d) => acc | d.Flag);
                updated = updated with { RunOnceDate = null, Days = days, StartTime = start, StopTime = stop };
            }
        }

        try
        {
            if (!await _downloadManager.UpdateQueueAsync(updated))
            {
                ErrorMessage = "This queue no longer exists.";
                return;
            }
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = ex.Message.Split('\n')[0].Replace(" (Parameter 'queue')", string.Empty);
            return;
        }

        _editing = updated;
        UpdateNextRun(updated);
        item.Update(updated);
    }

    private async void OnToggled(QueueItemViewModel item)
    {
        if (_loading)
            return;

        try
        {
            await _downloadManager.UpdateQueueAsync(item.Record with { Enabled = item.IsEnabled });
            await ReloadAsync(Selected?.Id);
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private async void UpdateNextRun(QueueRecord? q)
    {
        if (q is null)
        {
            NextRunText = string.Empty;
            return;
        }

        var waiting = (await _downloadManager.GetAllDownloadsAsync())
            .Count(d => d.QueueId == q.Id && d.State is DownloadState.Queued or DownloadState.QueuedPaused);
        var wait = waiting == 0 ? "nothing waiting" : $"{waiting} download{(waiting == 1 ? string.Empty : "s")} waiting";

        Dispatcher.UIThread.Post(() =>
        {
            if (q.IsDefault)
            {
                NextRunText = $"Always on · {wait}";
                return;
            }

            if (!q.Enabled)
            {
                NextRunText = $"This queue is off · {wait}";
                return;
            }

            if (QueueSchedule.HasSchedule(q) && QueueSchedule.NextStart(q, DateTimeOffset.UtcNow, TimeZoneInfo.Local) is { } next)
            {
                var local = next.LocalDateTime;
                NextRunText = $"{local.ToString("ddd, MMM d", CultureInfo.InvariantCulture)} at {local.ToString("HH:mm", CultureInfo.InvariantCulture)} · {wait} · AvaDM has to be running";
                return;
            }

            NextRunText = q.IsRunOnce ? $"This run has passed · {wait}" : $"No schedule yet. Pick days and a start time · {wait}";
        });
    }

    // ----- commands -----

    [RelayCommand]
    private async Task NewQueue()
    {
        var queue = await _downloadManager.CreateQueueAsync("New queue");
        await ReloadAsync(queue.Id);
    }

    [RelayCommand]
    private void AskDelete()
    {
        if (CanDelete)
            IsDeleteDialogOpen = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteDialogOpen = false;

    [RelayCommand]
    private async Task ConfirmDelete()
    {
        if (Selected is not { IsDefault: false } item)
            return;

        var (success, error) = await _downloadManager.DeleteQueueAsync(item.Id, SelectedDeleteOption.Mode);
        IsDeleteDialogOpen = false;
        ErrorMessage = success ? error : error ?? "Could not delete the queue.";
        await ReloadAsync(QueueRecord.MainQueueId);
    }

    [RelayCommand]
    private void Done() => _close();
}
