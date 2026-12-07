using AvaDM.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>The countdown a finished queue starts when its when-finished action is Quit, Sleep or Shut down
/// (docs/DESIGN.md section 9). One instance is the single source of truth for the countdown window, the status-bar
/// chip and the tray item, so cancelling in any of them ends all three. It ends exactly once: by <see cref="Cancel"/>
/// (nothing runs), by <see cref="RunNow"/> or by reaching zero (the action runs).</summary>
public sealed partial class CountdownViewModel : ViewModelBase
{
    private readonly QueueFinishedAction _action;
    private readonly Func<bool> _shouldAbort;
    private readonly Action<CountdownViewModel> _onEnded;
    private readonly Action<QueueFinishedAction> _onElapsed;
    private readonly IDisposable _ticker;
    private bool _ended;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(ChipText))]
    [NotifyPropertyChangedFor(nameof(TrayText))]
    [NotifyPropertyChangedFor(nameof(Fraction))]
    private int _remaining;

    public int TotalSeconds { get; }

    /// <summary>The share of the time left, 1 → 0: the draining ring.</summary>
    public double Fraction => TotalSeconds <= 0 ? 0 : Math.Clamp((double)Remaining / TotalSeconds, 0, 1);

    public string Title => TitleText(_action, Remaining);

    /// <summary>"Shutting down in 0:28": the status-bar chip, without its Cancel segment.</summary>
    public string ChipText => ChipLabel(_action, Remaining);

    /// <summary>The tray menu's first item and the tray tooltip.</summary>
    public string TrayText => $"{ChipText} · Cancel";

    public string Subtitle { get; }

    /// <summary>"Shut down now" / "Sleep now" / "Quit now".</summary>
    public string RunNowLabel => RunNowText(_action);

    /// <param name="shouldAbort">Polled once a second; true cancels the countdown (a download started or resumed).</param>
    /// <param name="onEnded">Always called once, when the countdown ends for any reason.</param>
    /// <param name="onElapsed">Called after <paramref name="onEnded"/> when the action should run (zero reached or Run now).</param>
    /// <param name="startTicker">Starts calling the given action once a second and returns what stops it; null is a
    /// <see cref="DispatcherTimer"/>. Tests pass their own so they can tick by hand.</param>
    public CountdownViewModel(
        QueueRecord queue,
        int completedDownloads,
        int seconds,
        Func<bool> shouldAbort,
        Action<CountdownViewModel> onEnded,
        Action<QueueFinishedAction> onElapsed,
        Func<Action, IDisposable>? startTicker = null)
    {
        _action = queue.WhenFinished;
        _shouldAbort = shouldAbort;
        _onEnded = onEnded;
        _onElapsed = onElapsed;
        TotalSeconds = Math.Max(1, seconds);
        _remaining = TotalSeconds;
        Subtitle = SubtitleText(queue.Name, completedDownloads);

        _ticker = (startTicker ?? StartDispatcherTicker)(Tick);
    }

    private static IDisposable StartDispatcherTicker(Action tick)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => tick();
        timer.Start();
        return new TimerStop(timer);
    }

    private sealed class TimerStop(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }

    /// <summary>One second passed: cancels if something started meanwhile, otherwise counts down and runs the action at zero.</summary>
    public void Tick()
    {
        if (_ended)
            return;

        if (_shouldAbort())
        {
            Cancel();
            return;
        }

        if (--Remaining > 0)
            return;

        End(runAction: true);
    }

    [RelayCommand]
    public void Cancel() => End(runAction: false);

    [RelayCommand]
    public void RunNow() => End(runAction: true);

    private void End(bool runAction)
    {
        if (_ended)
            return;

        _ended = true;
        _ticker.Dispose();
        _onEnded(this);
        if (runAction)
            _onElapsed(_action);
    }

    // ----- text (static so the wording is testable without a dispatcher) -----

    public static string TitleText(QueueFinishedAction action, int seconds) => action switch
    {
        QueueFinishedAction.Shutdown => $"Shutting down in {seconds} s",
        QueueFinishedAction.Sleep => $"Going to sleep in {seconds} s",
        _ => $"Quitting AvaDM in {seconds} s",
    };

    public static string ChipLabel(QueueFinishedAction action, int seconds)
    {
        var clock = $"{seconds / 60}:{seconds % 60:00}";
        return action switch
        {
            QueueFinishedAction.Shutdown => $"Shutting down in {clock}",
            QueueFinishedAction.Sleep => $"Going to sleep in {clock}",
            _ => $"Quitting in {clock}",
        };
    }

    public static string RunNowText(QueueFinishedAction action) => action switch
    {
        QueueFinishedAction.Shutdown => "Shut down now",
        QueueFinishedAction.Sleep => "Sleep now",
        _ => "Quit now",
    };

    public static string SubtitleText(string queueName, int completedDownloads) => completedDownloads <= 0
        ? $"{queueName} finished"
        : $"{queueName} finished · {completedDownloads} download{(completedDownloads == 1 ? string.Empty : "s")} completed";
}
