namespace AvaDM.Core;

/// <summary>
/// User-configurable default settings for downloads. Plain data - no I/O, no download logic -
/// so it's cheap to bind to a settings UI and easy to serialize for persistence later. Holds no
/// state tied to any specific download; these are shared defaults that apply to downloads
/// started after a change. A console app or UI mutates this object directly; <see cref="Downloader"/>
/// only reads from it.
/// </summary>
public sealed class DownloadSettings
{
    /// <summary>
    /// Directory used to build a destination path when a download is started with no explicit
    /// path, or with a path that resolves to an existing directory. Defaults to the user's
    /// Downloads folder.
    /// </summary>
    public string DefaultDownloadDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>
    /// Number of concurrent Range-request chunks to split a file into when the server supports
    /// it and the caller didn't specify <see cref="DownloadOptions.ChunkCount"/> explicitly.
    /// </summary>
    public int DefaultChunkCount { get; set; } = 5;

    /// <summary>
    /// Global speed limit (bytes per second) shared by all downloads combined; <c>null</c> means
    /// no limit. Applies on top of any per-download limit (the tighter one wins). Read once when
    /// a <see cref="DownloadManager"/> is created; change it while running through
    /// <see cref="DownloadManager.SetGlobalSpeedLimit"/>. (Name kept from when this was a
    /// per-download default.)
    /// </summary>
    public long? DefaultSpeedLimitBytesPerSecond { get; set; }

    /// <summary>
    /// Path to the SQLite download index. <c>null</c>/empty means use the platform default
    /// (under <see cref="Environment.SpecialFolder.LocalApplicationData"/>) - see
    /// <see cref="GetResolvedRepositoryPath"/>.
    /// </summary>
    public string? RepositoryPath { get; set; }

    /// <summary>
    /// Number of times a failed chunk (or whole-file) download attempt is retried before the
    /// chunk is marked <see cref="ChunkStatus.Failed"/>. Covers transient connection errors,
    /// I/O errors, inactivity timeouts, and HTTP 408/429/5xx responses - see
    /// <see cref="ChunkResiliencePipelineFactory"/>.
    /// </summary>
    public int DefaultMaxRetryAttempts { get; set; } = 5;

    /// <summary>
    /// Delay before the first retry of a failed attempt; later retries back off exponentially
    /// from this with jitter.
    /// </summary>
    public TimeSpan DefaultRetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a single attempt (an initial response, or any subsequent read) can go without
    /// receiving anything at all before it's treated as stalled and retried - not a cap on the
    /// attempt's total duration. Reset on every byte received (see <c>Downloader</c>'s stall
    /// watchdog), so a transfer that's merely slow-but-steady runs for as long as it takes; only
    /// genuine silence counts against this. A flat attempt-duration timeout would otherwise be
    /// fatal to a non-resumable whole-file download (no <c>Content-Length</c>, or no Range
    /// support) whose real transfer time exceeds it: every retry there restarts from byte 0, so
    /// it would hit the same wall at the same point forever instead of ever finishing.
    /// </summary>
    public TimeSpan DefaultInactivityTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Number of times <see cref="DownloadManager"/> automatically resumes a download that ended
    /// in <see cref="DownloadState.Failed"/> - e.g. once <see cref="DefaultMaxRetryAttempts"/> is
    /// exhausted on a chunk because a stall outlasted the whole retry budget. For a resumable
    /// (ranged) download, each automatic resume continues from the <c>.avadm</c> footer, so no
    /// progress is lost between attempts. A non-resumable whole-file download (no
    /// <c>Content-Length</c>, or no Range support) has no such footer, so each automatic resume
    /// there restarts from byte 0 like any other retry of that download - genuinely repeated
    /// failures still cost a full re-download per attempt. Not addressed here; see the
    /// unknown-size fallback's known limitations.
    /// <c>0</c> disables automatic retries; a manual resume always resets the counter, so it
    /// never runs out for a user who keeps retrying by hand.
    /// </summary>
    public int DefaultAutoRetryAttempts { get; set; } = 10;

    /// <summary>
    /// Wait before the first automatic retry of a failed download. It doubles with every further
    /// attempt, up to five minutes, so the default budget outlasts a dropped connection of about
    /// 25 minutes instead of being used up at once.
    /// </summary>
    public TimeSpan DefaultAutoRetryBaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Maximum number of downloads <see cref="DownloadManager"/> runs at once. A download added
    /// (or resumed) beyond this limit is persisted as <see cref="DownloadState.Queued"/> instead
    /// of starting immediately, and starts automatically once a slot frees - see
    /// <see cref="DownloadManager"/>'s queue admission logic. A running download that is paused
    /// also frees its slot for the next queued download; a paused download only resumes into a
    /// slot itself once one is available again.
    /// </summary>
    public int DefaultMaxConcurrentDownloads { get; set; } = 10;

    /// <summary>
    /// Whether <see cref="DownloadManager"/> automatically resumes every download left
    /// <see cref="DownloadState.Pending"/>, <see cref="DownloadState.Running"/>,
    /// <see cref="DownloadState.Paused"/>, or <see cref="DownloadState.Queued"/> by a previous
    /// process - i.e. every row that would otherwise show as the UI's derived "Interrupted"
    /// status - the next time a <see cref="DownloadManager"/> is constructed over the same
    /// repository. Defaults to <c>false</c>: resuming network/disk activity on launch without
    /// asking is not something to do silently, so this is opt-in. Whether on or off, the user can
    /// always resume everything at once via <see cref="DownloadManager.ResumeAllInterruptedAsync"/>
    /// (the manual "Resume downloads" action), which this setting simply also triggers
    /// automatically at startup.
    /// </summary>
    public bool AutoResumeDownloadsOnStartup { get; set; }

    /// <summary>
    /// Seconds the host counts down, with a Cancel, before it runs a queue's Quit / Sleep / Shut down
    /// when-finished action. The core never reads it (it only raises <see cref="DownloadManager.QueueFinished"/>);
    /// it lives here so it is stored and loaded with the other download settings.
    /// </summary>
    public int QueueFinishedCountdownSeconds { get; set; } = 30;

    /// <summary>Resolves <see cref="RepositoryPath"/> to a concrete file path, creating the
    /// containing directory if it doesn't exist yet. Called by <see cref="DownloadManager"/>
    /// when it opens the repository.</summary>
    public string GetResolvedRepositoryPath()
    {
        if (!string.IsNullOrWhiteSpace(RepositoryPath))
            return RepositoryPath;

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AvaDM");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "avadm.db");
    }
}
