using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace AvaDM.UI.ViewModels;

/// <summary>An <see cref="ObservableCollection{T}"/> that can swap its whole content in one notification. Adding N items
/// one by one raises N change events, and every listener (the list's selection sync, the detail panel) re-runs
/// per event; <see cref="ReplaceAll"/> raises a single Reset instead. Used for the selection and for the visible rows.</summary>
public sealed class SelectionCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
