namespace AvaDM.UI.ViewModels;

/// <summary>What double-clicking a completed row in the downloads list does, per Settings > General
/// "Double-click a finished download". The row's separate folder button always opens the containing
/// folder regardless of this setting.</summary>
public enum DownloadDoubleClickAction
{
    OpenFile,
    OpenContainingFolder,
}

/// <summary>
/// Display status of a row (docs/DESIGN.md section 4, status cell): the real
/// <see cref="AvaDM.Core.DownloadState"/> plus the UI-only distinctions. <see cref="Interrupted"/> is derived
/// (a persisted Pending/Running/Paused/Queued record with no live handle in this process);
/// <see cref="Starting"/> is Pending; <see cref="OnHold"/> is QueuedPaused.
/// </summary>
public enum DownloadDisplayStatus
{
    Starting,
    Queued,
    Running,
    Paused,
    OnHold,
    Completed,
    Failed,
    Cancelled,
    Interrupted,
}

/// <summary>The groups of the Status filter and the status-bar summary. A UI concept, not a core query.</summary>
public enum StatusGroup
{
    All,
    Running,
    Paused,
    Queued,
    Failed,
    Completed,
    Interrupted,
    Cancelled,
}

/// <summary>Coarse file categories for the Type filter, derived from the extension (the core has none).</summary>
public enum TypeCategory
{
    All,
    Video,
    Audio,
    Archive,
    DiskImage,
    Document,
    Other,
}

public static class DownloadStatusMap
{
    public static StatusGroup GroupOf(DownloadDisplayStatus status) => status switch
    {
        DownloadDisplayStatus.Starting or DownloadDisplayStatus.Running => StatusGroup.Running,
        DownloadDisplayStatus.Paused or DownloadDisplayStatus.OnHold => StatusGroup.Paused,
        DownloadDisplayStatus.Queued => StatusGroup.Queued,
        DownloadDisplayStatus.Failed => StatusGroup.Failed,
        DownloadDisplayStatus.Completed => StatusGroup.Completed,
        DownloadDisplayStatus.Interrupted => StatusGroup.Interrupted,
        _ => StatusGroup.Cancelled,
    };

    /// <summary>Sort rank for "sort by status": Running, Paused, Queued, Failed, Completed (section 4);
    /// the derived/rare ones slot in between.</summary>
    public static int RankOf(DownloadDisplayStatus status) => GroupOf(status) switch
    {
        StatusGroup.Running => 0,
        StatusGroup.Paused => 1,
        StatusGroup.Interrupted => 2,
        StatusGroup.Queued => 3,
        StatusGroup.Failed => 4,
        StatusGroup.Cancelled => 5,
        _ => 6,
    };

    public static string LabelOf(StatusGroup group) => group switch
    {
        StatusGroup.All => "All",
        _ => group.ToString(),
    };

    public static TypeCategory CategoryOf(string extension)
    {
        switch (extension.ToLowerInvariant())
        {
            case "mp4" or "mkv" or "avi" or "mov" or "webm" or "wmv" or "flv" or "m4v" or "mpg" or "mpeg" or "ts":
                return TypeCategory.Video;
            case "mp3" or "flac" or "wav" or "aac" or "ogg" or "opus" or "m4a" or "wma":
                return TypeCategory.Audio;
            case "zip" or "rar" or "7z" or "tar" or "gz" or "xz" or "bz2" or "zst" or "tgz" or "tbz2" or "cab" or "rpm" or "deb":
                return TypeCategory.Archive;
            case "iso" or "img" or "dmg" or "vhd" or "vhdx" or "vmdk" or "qcow2":
                return TypeCategory.DiskImage;
            case "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "txt" or "epub" or "odt" or "ods" or "csv" or "md":
                return TypeCategory.Document;
            default:
                return TypeCategory.Other;
        }
    }

    public static string LabelOf(TypeCategory category) => category switch
    {
        TypeCategory.DiskImage => "Disk image",
        _ => category.ToString(),
    };
}
