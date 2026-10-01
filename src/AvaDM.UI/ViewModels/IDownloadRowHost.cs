namespace AvaDM.UI.ViewModels;

/// <summary>What a download row needs from the list that owns it: confirmations (which may act on the
/// whole selection), toasts, and the double-click preference. Implemented by <see cref="DownloadListViewModel"/>.</summary>
public interface IDownloadRowHost
{
    DownloadDoubleClickAction DoubleClickAction { get; }

    void ShowToast(string message);

    /// <summary>Remove from the list, keeping files. Acts on the whole selection when the row is part of it.</summary>
    void RequestRemove(DownloadRowViewModel row);

    /// <summary>Delete files from disk (separate, confirmed). Acts on the whole selection when the row is part of it.</summary>
    void RequestDeleteFiles(DownloadRowViewModel row);

    void RequestCancel(DownloadRowViewModel row);
}
