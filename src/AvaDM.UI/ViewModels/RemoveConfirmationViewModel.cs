using AvaDM.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>Result of removing one or more downloads: which were actually removed, and how many (and why) weren't.</summary>
public sealed record RemoveOutcome(IReadOnlyList<Guid> RemovedIds, int FailureCount, string? FirstError);

/// <summary>
/// Confirmation for taking downloads out of the list (docs/DESIGN.md section 4, "Menus and confirmations").
/// Two modes with the same shell: <b>Remove</b> keeps the files on disk; <b>Delete files</b> is its own,
/// danger-styled dialog that also deletes them. One or many rows; with several, the names are listed. Both
/// loop <see cref="DownloadManager.RemoveDownloadAsync"/> (an in-progress download is cancelled first).
/// </summary>
public sealed partial class RemoveConfirmationViewModel : ViewModelBase
{
    private readonly DownloadManager _downloadManager;
    private readonly IReadOnlyList<DownloadRowViewModel> _rows;
    private readonly Action<RemoveOutcome> _onOutcome;
    private readonly Action _onDismissed;

    public bool DeleteFiles { get; }

    public IReadOnlyList<string> FileNames { get; }

    public int Count => _rows.Count;

    public bool ShowNames => Count > 1;

    public bool AnyActive { get; }

    public string Title => DeleteFiles
        ? Count == 1 ? "Delete file?" : $"Delete {Count} files?"
        : Count == 1 ? "Remove from list?" : $"Remove {Count} downloads?";

    public string Message => DeleteFiles
        ? (Count == 1
            ? $"Delete \"{_rows[0].FileName}\" from disk? This can't be undone."
            : $"Delete {Count} files from disk? This can't be undone.")
        : (Count == 1
            ? $"\"{_rows[0].FileName}\" is taken out of the list. Files already on disk are kept."
            : "These downloads are taken out of the list. Files already on disk are kept.");

    public string ActiveNote => AnyActive ? "Downloads still in progress are cancelled first." : string.Empty;

    public bool HasActiveNote => AnyActive;

    public string ConfirmText => DeleteFiles ? "Delete files" : "Remove";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public RemoveConfirmationViewModel(
        DownloadManager downloadManager,
        IReadOnlyList<DownloadRowViewModel> rows,
        bool deleteFiles,
        Action<RemoveOutcome> onOutcome,
        Action onDismissed)
    {
        _downloadManager = downloadManager;
        _rows = rows;
        DeleteFiles = deleteFiles;
        _onOutcome = onOutcome;
        _onDismissed = onDismissed;
        FileNames = rows.Select(r => r.FileName).ToList();
        AnyActive = rows.Any(r => r.IsActive);
    }

    [RelayCommand]
    private async Task Confirm()
    {
        IsBusy = true;
        ErrorMessage = null;

        var removed = new List<Guid>();
        var failures = 0;
        string? firstError = null;

        foreach (var row in _rows)
        {
            var (success, error) = await _downloadManager.RemoveDownloadAsync(row.Id, DeleteFiles);
            if (success)
            {
                removed.Add(row.Id);
            }
            else
            {
                failures++;
                firstError ??= error;
            }
        }

        _onOutcome(new RemoveOutcome(removed, failures, firstError));

        if (failures > 0)
        {
            ErrorMessage = $"{failures} download{(failures == 1 ? string.Empty : "s")} could not be removed" +
                           (firstError is null ? "." : $": {firstError}");
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Dismiss() => _onDismissed();
}
