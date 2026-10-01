using AvaDM.Core;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>The "Shutting down in 30 s" countdown a finished queue starts when its when-finished action is
/// Quit, Sleep or Shut down. It can be cancelled until it reaches zero.</summary>
public sealed partial class CountdownViewModel : ViewModelBase
{
    public const int Seconds = 30;

    private readonly QueueFinishedAction _action;
    private readonly Action<CountdownViewModel> _onEnded;
    private readonly Action<QueueFinishedAction> _onElapsed;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private int _remaining = Seconds;

    public string QueueName { get; }

    public string Message => $"The queue \"{QueueName}\" has finished.";

    public string Title => $"{PowerActions.Describe(_action)} in {Remaining} s";

    public CountdownViewModel(QueueRecord queue, Action<CountdownViewModel> onEnded, Action<QueueFinishedAction> onElapsed)
    {
        _action = queue.WhenFinished;
        QueueName = queue.Name;
        _onEnded = onEnded;
        _onElapsed = onElapsed;
        _timer.Tick += (_, _) =>
        {
            if (--Remaining > 0)
                return;

            _timer.Stop();
            _onEnded(this);
            _onElapsed(_action);
        };
        _timer.Start();
    }

    [RelayCommand]
    private void Cancel()
    {
        _timer.Stop();
        _onEnded(this);
    }
}
