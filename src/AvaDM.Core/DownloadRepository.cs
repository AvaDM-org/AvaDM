using Dapper;
using Microsoft.Data.Sqlite;

namespace AvaDM.Core;

/// <summary>Simple/aggregate metadata for one download, as persisted in the SQLite index. Never
/// carries per-chunk progress - that lives only in the <c>.avadm</c> footer while a download is
/// incomplete (see <see cref="DownloadFooter"/>).</summary>
/// <summary><paramref name="QueueOrder"/> is the download's position in the queue: assigned once,
/// when the row is first inserted, as one past the current maximum - and left untouched
/// afterward except by an explicit user reorder (<see cref="DownloadRepository.UpdateQueueOrderAsync"/>).
/// It is not recomputed on resume/restart, so a download's place in the queue survives an app
/// restart exactly as it was.</summary>
public sealed record DownloadRecord(
    Guid Id,
    string Uri,
    string DestinationPath,
    DownloadState State,
    long TotalBytes,
    long BytesDownloaded,
    DateTime CreatedAt,
    DateTime? LastModifiedAt,
    int QueueOrder,
    long? SpeedLimitBytesPerSecond = null,
    Guid QueueId = default,
    DateTime? StartedAtUtc = null,
    DateTime? CompletedAtUtc = null,
    int? ConnectionCount = null,
    TimeSpan ActiveTime = default)
{
    /// <summary>The queue this download belongs to; a default-constructed value reads as the Main queue.</summary>
    public Guid QueueId { get; init; } = QueueId == default ? QueueRecord.MainQueueId : QueueId;

    /// <summary>Still owns its destination path: it is running, waiting, or has progress to resume.</summary>
    public bool IsUnfinished => State is not (DownloadState.Completed or DownloadState.Cancelled);

    /// <summary>Total time spent actually transferring, summed over every run (pauses, time queued
    /// and time between sessions excluded); <c>null</c> for a download that has no recorded finish
    /// time (unfinished, or completed by an older build). A run killed with the process is not counted.</summary>
    public TimeSpan? Took => CompletedAtUtc is null ? null : ActiveTime;

    /// <summary>Bytes per second over <see cref="Took"/>; <c>null</c> when that is unknown or zero.</summary>
    public double? AverageSpeedBytesPerSecond => Took is { } took && took > TimeSpan.Zero ? TotalBytes / took.TotalSeconds : null;
}

/// <summary>Why a download can't simply be added. By default the same (Uri, DestinationPath) is already in the
/// index as <paramref name="ExistingRecord"/>. With <paramref name="DestinationTaken"/> it is only the path that is
/// taken: by a download from another link (<paramref name="ExistingRecord"/>), or by a file AvaDM doesn't know
/// (<c>null</c>).</summary>
public sealed record ConflictCheckResult(bool HasConflict, DownloadRecord? ExistingRecord, bool DestinationTaken = false)
{
    /// <summary>Only the same link's own unfinished download can be resumed.</summary>
    public bool CanResume => !DestinationTaken;

    /// <summary>False while another download still needs the path: both would write the same working file.</summary>
    public bool CanOverwrite => !DestinationTaken || ExistingRecord is not { IsUnfinished: true };
}

/// <summary>
/// Dapper + <c>Microsoft.Data.Sqlite</c> data access for the download index: one row per known
/// download, keyed on the compound (Uri, DestinationPath) identity used for dedupe-on-add. Not
/// EF Core - the schema is tiny and hand-written SQL keeps the dependency footprint small.
/// Callers are expected to consistently pass <c>uri.AbsoluteUri</c> and
/// <c>Path.GetFullPath(destinationPath)</c> for the identity columns; this type does no
/// normalization itself.
/// </summary>
public sealed class DownloadRepository(string dbPath)
{
    private string ConnectionString { get; } = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Schema version this build writes (<c>PRAGMA user_version</c>). Version 1 = queues, 2 = run-once queues
    /// (the old <see cref="DownloadState.Scheduled"/> rows are folded into them), 3 = start/finish time,
    /// active time and connection count.
    /// The older per-column migrations stay idempotent and run every start; new schema steps
    /// are gated on this number instead.</summary>
    private const int CurrentSchemaVersion = 3;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        using var connection = OpenConnection();
        var schemaVersion = await connection.ExecuteScalarAsync<int>(new CommandDefinition("PRAGMA user_version", cancellationToken: ct));
        if (schemaVersion < CurrentSchemaVersion && await TableExistsAsync(connection, "Downloads", ct))
            await BackUpBeforeMigrationAsync(connection, schemaVersion, ct);

        var command = new CommandDefinition(
            """
            PRAGMA journal_mode=WAL;

            CREATE TABLE IF NOT EXISTS Downloads (
                Id TEXT PRIMARY KEY,
                Uri TEXT NOT NULL,
                DestinationPath TEXT NOT NULL,
                State INTEGER NOT NULL,
                TotalBytes INTEGER NOT NULL,
                BytesDownloaded INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                LastModifiedAt TEXT,
                UNIQUE(Uri, DestinationPath)
            );
            """,
            cancellationToken: ct);
        await connection.ExecuteAsync(command);
        await MigrateQueueOrderColumnAsync(connection, ct);
        await MigrateScheduledStartAtUtcColumnAsync(connection, ct);
        await MigrateSpeedLimitColumnAsync(connection, ct);
        await MigrateToQueuesAsync(connection, ct);
        await MigrateToRunOnceQueuesAsync(connection, ct);
        await MigrateToFinishTimesAsync(connection, ct);
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string table, CancellationToken ct) =>
        await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table", new { table }, cancellationToken: ct)) > 0;

    /// <summary>Makes a file readable by this user only: the database can hold the proxy password. On Windows the
    /// per-user data directory already does that.</summary>
    public static void RestrictToOwner(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>Writes a consistent copy of the database next to it (<c>&lt;db&gt;.bak-v&lt;old&gt;</c>)
    /// before the first migration past <paramref name="fromVersion"/>, so a bad migration can't cost
    /// a user their download history. <c>VACUUM INTO</c> is used rather than a file copy because the
    /// database is in WAL mode. An existing backup is kept: it is the older, more useful one.</summary>
    private async Task BackUpBeforeMigrationAsync(SqliteConnection connection, int fromVersion, CancellationToken ct)
    {
        var backupPath = $"{dbPath}.bak-v{fromVersion}";
        if (File.Exists(backupPath))
            return;
        await connection.ExecuteAsync(new CommandDefinition("VACUUM INTO @path", new { path = backupPath }, cancellationToken: ct));
        RestrictToOwner(backupPath);
    }

    /// <summary>Schema version 1: the <c>Queues</c> table, the well-known Main queue, and
    /// <c>Downloads.QueueId</c> (every existing row backfilled to Main). One transaction, so a
    /// failure leaves the database at its previous version rather than half migrated.</summary>
    private static async Task MigrateToQueuesAsync(SqliteConnection connection, CancellationToken ct)
    {
        var schemaVersion = await connection.ExecuteScalarAsync<int>(new CommandDefinition("PRAGMA user_version", cancellationToken: ct));
        if (schemaVersion >= 1)
            return;

        var main = QueueRecord.MainQueueId.ToString();
        using var transaction = connection.BeginTransaction();
        await connection.ExecuteAsync(new CommandDefinition(
            $"""
            CREATE TABLE IF NOT EXISTS Queues (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Enabled INTEGER NOT NULL DEFAULT 1,
                IsDefault INTEGER NOT NULL DEFAULT 0,
                Days INTEGER NOT NULL DEFAULT 0,
                StartTime TEXT,
                StopTime TEXT,
                MaxConcurrent INTEGER,
                WhenFinished INTEGER NOT NULL DEFAULT 0,
                SortOrder INTEGER NOT NULL DEFAULT 0
            );

            INSERT OR IGNORE INTO Queues (Id, Name, Enabled, IsDefault, Days, WhenFinished, SortOrder)
            VALUES ('{main}', 'Main queue', 1, 1, 0, 0, 0);
            """,
            transaction: transaction, cancellationToken: ct));

        var columns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('Downloads')", transaction: transaction, cancellationToken: ct));
        if (!columns.Contains("QueueId"))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                $"ALTER TABLE Downloads ADD COLUMN QueueId TEXT NOT NULL DEFAULT '{main}'",
                transaction: transaction, cancellationToken: ct));
        }

        // PRAGMA doesn't take parameters; the value is a compile-time constant.
        await connection.ExecuteAsync(new CommandDefinition(
            "PRAGMA user_version = 1", transaction: transaction, cancellationToken: ct));
        transaction.Commit();
    }

    /// <summary>Schema version 2: <c>Queues.RunOnceDate</c>, and every download still in the retired
    /// <see cref="DownloadState.Scheduled"/> state becomes a <see cref="DownloadState.Queued"/> one in
    /// its own run-once queue, at the local date and time it was scheduled for (a time already past
    /// starts it late, on the first schedule evaluation). One transaction, like version 1.</summary>
    private static async Task MigrateToRunOnceQueuesAsync(SqliteConnection connection, CancellationToken ct)
    {
        var schemaVersion = await connection.ExecuteScalarAsync<int>(new CommandDefinition("PRAGMA user_version", cancellationToken: ct));
        if (schemaVersion >= 2)
            return;

        using var transaction = connection.BeginTransaction();
        var queueColumns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('Queues')", transaction: transaction, cancellationToken: ct));
        if (!queueColumns.Contains("RunOnceDate"))
            await connection.ExecuteAsync(new CommandDefinition("ALTER TABLE Queues ADD COLUMN RunOnceDate TEXT", transaction: transaction, cancellationToken: ct));

        var scheduled = (await connection.QueryAsync<(string Id, string DestinationPath, string? ScheduledStartAtUtc)>(
            new CommandDefinition(
                "SELECT Id, DestinationPath, ScheduledStartAtUtc FROM Downloads WHERE State = @state ORDER BY ScheduledStartAtUtc",
                new { state = (int)DownloadState.Scheduled }, transaction, cancellationToken: ct))).ToList();

        foreach (var row in scheduled)
        {
            var due = row.ScheduledStartAtUtc is null ? DateTime.Now : DateTime.Parse(row.ScheduledStartAtUtc).ToUniversalTime().ToLocalTime();
            var queueId = Guid.NewGuid().ToString();
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO Queues (Id, Name, Enabled, IsDefault, Days, StartTime, StopTime, MaxConcurrent, WhenFinished, RunOnceDate, SortOrder)
                VALUES (@queueId, @name, 1, 0, 0, @start, NULL, NULL, 0, @date,
                    (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Queues));
                UPDATE Downloads SET State = @queued, QueueId = @queueId, QueueOrder = 1 WHERE Id = @id;
                """,
                new
                {
                    queueId,
                    name = "Scheduled: " + Path.GetFileName(row.DestinationPath),
                    start = due.ToString("HH:mm"),
                    date = due.ToString("yyyy-MM-dd"),
                    queued = (int)DownloadState.Queued,
                    id = row.Id,
                },
                transaction, cancellationToken: ct));
        }

        await connection.ExecuteAsync(new CommandDefinition("PRAGMA user_version = 2", transaction: transaction, cancellationToken: ct));
        transaction.Commit();
    }

    /// <summary>Schema version 3: <c>StartedAtUtc</c>, <c>CompletedAtUtc</c>, <c>ConnectionCount</c> and
    /// <c>ActiveMilliseconds</c> on <c>Downloads</c>. Existing rows keep NULL / 0 - nothing is backfilled,
    /// so finished downloads from older builds simply have no Took/speed/connections to show.</summary>
    private static async Task MigrateToFinishTimesAsync(SqliteConnection connection, CancellationToken ct)
    {
        var schemaVersion = await connection.ExecuteScalarAsync<int>(new CommandDefinition("PRAGMA user_version", cancellationToken: ct));
        if (schemaVersion >= 3)
            return;

        using var transaction = connection.BeginTransaction();
        var columns = (await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('Downloads')", transaction: transaction, cancellationToken: ct))).ToHashSet();
        foreach (var (name, definition) in new[]
        {
            ("StartedAtUtc", "TEXT"),
            ("CompletedAtUtc", "TEXT"),
            ("ConnectionCount", "INTEGER"),
            ("ActiveMilliseconds", "INTEGER NOT NULL DEFAULT 0"),
        })
        {
            if (!columns.Contains(name))
                await connection.ExecuteAsync(new CommandDefinition($"ALTER TABLE Downloads ADD COLUMN {name} {definition}", transaction: transaction, cancellationToken: ct));
        }

        await connection.ExecuteAsync(new CommandDefinition("PRAGMA user_version = 3", transaction: transaction, cancellationToken: ct));
        transaction.Commit();
    }

    /// <summary>Records that a run is starting or resuming: <c>StartedAtUtc</c> becomes now (the last
    /// start, not the first) and any earlier finish time is cleared.</summary>
    public async Task MarkStartedAsync(Guid id)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            "UPDATE Downloads SET StartedAtUtc = @Now, CompletedAtUtc = NULL WHERE Id = @Id",
            new { Id = id.ToString(), Now = DateTime.UtcNow.ToString("O") });
    }

    /// <summary>Records that a run ended: adds <paramref name="activeTime"/> to the row's total and, when
    /// it ended <see cref="DownloadState.Completed"/>, stamps <c>CompletedAtUtc</c> and the connection
    /// count used. Touches no state/progress column, so a late progress write can't clobber it.</summary>
    public async Task RecordRunEndedAsync(Guid id, TimeSpan activeTime, bool completed, int connectionCount)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            UPDATE Downloads SET
                ActiveMilliseconds = ActiveMilliseconds + @ActiveMilliseconds,
                CompletedAtUtc = CASE WHEN @Completed = 1 THEN @Now ELSE CompletedAtUtc END,
                ConnectionCount = CASE WHEN @Completed = 1 THEN @Connections ELSE ConnectionCount END
            WHERE Id = @Id
            """,
            new
            {
                Id = id.ToString(),
                ActiveMilliseconds = (long)activeTime.TotalMilliseconds,
                Completed = completed ? 1 : 0,
                Now = DateTime.UtcNow.ToString("O"),
                Connections = connectionCount,
            });
    }

    public async Task<IReadOnlyList<QueueRecord>> GetQueuesAsync()
    {
        using var connection = OpenConnection();
        var rows = await connection.QueryAsync<QueueRow>("SELECT * FROM Queues ORDER BY SortOrder, Name");
        return rows.Select(r => r.ToRecord()).ToList();
    }

    public async Task<QueueRecord?> GetQueueByIdAsync(Guid id)
    {
        using var connection = OpenConnection();
        var row = await connection.QuerySingleOrDefaultAsync<QueueRow>("SELECT * FROM Queues WHERE Id = @id", new { id = id.ToString() });
        return row?.ToRecord();
    }

    /// <summary>Adds a non-default queue at the end of the list (its <see cref="QueueRecord.SortOrder"/>
    /// and <see cref="QueueRecord.IsDefault"/> are ignored and assigned here).</summary>
    public async Task InsertQueueAsync(QueueRecord queue)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            INSERT INTO Queues (Id, Name, Enabled, IsDefault, Days, StartTime, StopTime, MaxConcurrent, WhenFinished, RunOnceDate, SortOrder)
            VALUES (@Id, @Name, @Enabled, 0, @Days, @StartTime, @StopTime, @MaxConcurrent, @WhenFinished, @RunOnceDate,
                (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Queues))
            """,
            QueueParameters(queue));
    }

    /// <summary>Saves every editable field of a queue. The default queue stays always-on with no
    /// schedule whatever is passed in - only its name, concurrency and when-finished action change.</summary>
    public async Task UpdateQueueAsync(QueueRecord queue)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            UPDATE Queues SET
                Name = @Name,
                Enabled = CASE WHEN IsDefault = 1 THEN 1 ELSE @Enabled END,
                Days = CASE WHEN IsDefault = 1 THEN 0 ELSE @Days END,
                StartTime = CASE WHEN IsDefault = 1 THEN NULL ELSE @StartTime END,
                StopTime = CASE WHEN IsDefault = 1 THEN NULL ELSE @StopTime END,
                RunOnceDate = CASE WHEN IsDefault = 1 THEN NULL ELSE @RunOnceDate END,
                MaxConcurrent = @MaxConcurrent,
                WhenFinished = @WhenFinished
            WHERE Id = @Id
            """,
            QueueParameters(queue));
    }

    /// <summary>Deletes a queue and moves its downloads to Main, atomically. Returns <c>false</c>
    /// (changing nothing) for the default queue or an unknown id.</summary>
    public async Task<bool> DeleteQueueAsync(Guid id)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var deleted = await connection.ExecuteAsync(
            "DELETE FROM Queues WHERE Id = @id AND IsDefault = 0", new { id = id.ToString() }, transaction);
        if (deleted == 0)
            return false;

        await connection.ExecuteAsync(
            "UPDATE Downloads SET QueueId = @main WHERE QueueId = @id",
            new { id = id.ToString(), main = QueueRecord.MainQueueId.ToString() }, transaction);
        transaction.Commit();
        return true;
    }

    private static object QueueParameters(QueueRecord queue) => new
    {
        Id = queue.Id.ToString(),
        queue.Name,
        Enabled = queue.Enabled ? 1 : 0,
        Days = (int)queue.Days,
        StartTime = queue.StartTime?.ToString("HH:mm"),
        StopTime = queue.StopTime?.ToString("HH:mm"),
        queue.MaxConcurrent,
        WhenFinished = (int)queue.WhenFinished,
        RunOnceDate = queue.RunOnceDate?.ToString("yyyy-MM-dd"),
    };

    /// <summary>Adds the <c>SpeedLimitBytesPerSecond</c> column to a database created before
    /// per-download limits were persisted, following <see cref="MigrateScheduledStartAtUtcColumnAsync"/>'s
    /// pattern. Nullable, <c>NULL</c> (= no own limit) for every existing row.</summary>
    private static async Task MigrateSpeedLimitColumnAsync(SqliteConnection connection, CancellationToken ct)
    {
        var columns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('Downloads')", cancellationToken: ct));
        if (columns.Contains("SpeedLimitBytesPerSecond"))
            return;

        await connection.ExecuteAsync(new CommandDefinition(
            "ALTER TABLE Downloads ADD COLUMN SpeedLimitBytesPerSecond INTEGER",
            cancellationToken: ct));
    }

    /// <summary>Sets (or clears, with <c>null</c>) only the per-download limit column. Touches no
    /// other column, so it can't clobber - or be clobbered by - the state/progress writes.</summary>
    public async Task UpdateSpeedLimitAsync(Guid id, long? bytesPerSecond)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            "UPDATE Downloads SET SpeedLimitBytesPerSecond = @Limit WHERE Id = @Id",
            new { Id = id.ToString(), Limit = bytesPerSecond });
    }

    /// <summary>Adds the <c>QueueOrder</c> column to a database created before the download queue
    /// feature existed. Existing rows are backfilled in <c>CreatedAt</c> order so pre-existing
    /// downloads get a stable, sensible starting position rather than all defaulting to 0.</summary>
    private static async Task MigrateQueueOrderColumnAsync(SqliteConnection connection, CancellationToken ct)
    {
        var columns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('Downloads')", cancellationToken: ct));
        if (columns.Contains("QueueOrder"))
            return;

        await connection.ExecuteAsync(new CommandDefinition(
            """
            ALTER TABLE Downloads ADD COLUMN QueueOrder INTEGER NOT NULL DEFAULT 0;

            UPDATE Downloads SET QueueOrder = (
                SELECT COUNT(*) FROM Downloads AS earlier WHERE earlier.CreatedAt <= Downloads.CreatedAt
            );
            """,
            cancellationToken: ct));
    }

    /// <summary>Adds the legacy <c>ScheduledStartAtUtc</c> column, following
    /// <see cref="MigrateQueueOrderColumnAsync"/>'s exact pattern, so the version 2 migration can read
    /// it. Nothing writes it any more (see <see cref="DownloadState.Scheduled"/>).</summary>
    private static async Task MigrateScheduledStartAtUtcColumnAsync(SqliteConnection connection, CancellationToken ct)
    {
        var columns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('Downloads')", cancellationToken: ct));
        if (columns.Contains("ScheduledStartAtUtc"))
            return;

        await connection.ExecuteAsync(new CommandDefinition(
            "ALTER TABLE Downloads ADD COLUMN ScheduledStartAtUtc TEXT",
            cancellationToken: ct));
    }

    public async Task<ConflictCheckResult> CheckConflictAsync(string uri, string destinationPath)
    {
        using var connection = OpenConnection();
        var existing = await connection.QuerySingleOrDefaultAsync<DownloadRow>(
            "SELECT * FROM Downloads WHERE Uri = @uri AND DestinationPath = @destinationPath",
            new { uri, destinationPath });

        return existing is null
            ? new ConflictCheckResult(false, null)
            : new ConflictCheckResult(true, existing.ToRecord());
    }

    /// <summary>Every download saved to <paramref name="destinationPath"/>, whatever its link. Ignores
    /// (ASCII) case on Windows and macOS, where two spellings are normally the same file.</summary>
    public async Task<IReadOnlyList<DownloadRecord>> GetByDestinationAsync(string destinationPath)
    {
        var collation = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? "NOCASE" : "BINARY";
        using var connection = OpenConnection();
        var rows = await connection.QueryAsync<DownloadRow>(
            $"SELECT * FROM Downloads WHERE DestinationPath = @destinationPath COLLATE {collation} ORDER BY CreatedAt",
            new { destinationPath });
        return rows.Select(r => r.ToRecord()).ToList();
    }

    /// <summary>Inserts a new row, assigning it the next <c>QueueOrder</c> (one past the current
    /// maximum) in the same statement as the insert itself - so two inserts on the same
    /// connection can never race each other into computing the same "next" value.</summary>
    public async Task<DownloadRecord> InsertAsync(Guid id, string uri, string destinationPath, DownloadState state, long totalBytes, long? speedLimitBytesPerSecond = null, Guid? queueId = null)
    {
        var createdAt = DateTime.UtcNow;
        var owningQueue = queueId ?? QueueRecord.MainQueueId;
        using var connection = OpenConnection();
        var queueOrder = await connection.QuerySingleAsync<int>(
            """
            INSERT INTO Downloads (Id, Uri, DestinationPath, State, TotalBytes, BytesDownloaded, CreatedAt, LastModifiedAt, QueueOrder, SpeedLimitBytesPerSecond, QueueId)
            VALUES (@Id, @Uri, @DestinationPath, @State, @TotalBytes, 0, @CreatedAt, NULL,
                (SELECT COALESCE(MAX(QueueOrder), 0) + 1 FROM Downloads WHERE QueueId = @QueueId), @SpeedLimit, @QueueId)
            RETURNING QueueOrder
            """,
            new
            {
                Id = id.ToString(),
                Uri = uri,
                DestinationPath = destinationPath,
                State = (int)state,
                TotalBytes = totalBytes,
                CreatedAt = createdAt.ToString("O"),
                SpeedLimit = speedLimitBytesPerSecond,
                QueueId = owningQueue.ToString(),
            });

        return new DownloadRecord(id, uri, destinationPath, state, totalBytes, 0, createdAt, null, queueOrder, speedLimitBytesPerSecond, owningQueue);
    }

    /// <summary>Re-arms an existing row for a resume/overwrite restart: same <paramref name="id"/>,
    /// <c>CreatedAt</c>, and <c>QueueOrder</c> as before (the row's identity, history, and queue
    /// position don't change just because the process restarted), but state/size/progress reset
    /// to reflect the fresh attempt. Used instead of <see cref="InsertAsync"/> when
    /// <see cref="DownloadManager.AddDownloadAsync"/> resolves a conflict via Resume or Overwrite,
    /// since the conflicting row (same Uri + DestinationPath) is still present and a second
    /// INSERT would trip the UNIQUE constraint - and would also hand back a new Id, orphaning any
    /// UI row already keyed on the old one. The per-download limit is
    /// replaced by <paramref name="speedLimitBytesPerSecond"/> (callers pass the effective value,
    /// which is the existing one unless the caller chose a new one). Start/finish times and the
    /// connection count are cleared; the accumulated active time too, unless
    /// <paramref name="keepActiveTime"/> (a resume continues the same transfer, an overwrite doesn't).</summary>
    public async Task<DownloadRecord> ResetForRestartAsync(Guid id, DownloadState state, long totalBytes, long? speedLimitBytesPerSecond, bool keepActiveTime = false)
    {
        using var connection = OpenConnection();
        var lastModifiedAt = DateTime.UtcNow;
        await connection.ExecuteAsync(
            "UPDATE Downloads SET State = @State, TotalBytes = @TotalBytes, BytesDownloaded = 0, LastModifiedAt = @LastModifiedAt, SpeedLimitBytesPerSecond = @SpeedLimit, StartedAtUtc = NULL, CompletedAtUtc = NULL, ConnectionCount = NULL, ActiveMilliseconds = CASE WHEN @KeepActiveTime = 1 THEN ActiveMilliseconds ELSE 0 END WHERE Id = @Id",
            new
            {
                Id = id.ToString(),
                State = (int)state,
                TotalBytes = totalBytes,
                KeepActiveTime = keepActiveTime ? 1 : 0,
                LastModifiedAt = lastModifiedAt.ToString("O"),
                SpeedLimit = speedLimitBytesPerSecond,
            });

        var row = await GetByIdAsync(id)
            ?? throw new InvalidOperationException($"ResetForRestartAsync: no row found for id {id} - caller must pass the id of an existing record.");
        return row;
    }

    /// <summary>Best-effort progress checkpoint. Callers driving this from a fire-and-forget
    /// event handler are expected to catch/log any exception themselves - this method lets
    /// failures propagate rather than swallowing them, so a caller that does want to observe
    /// them still can. <paramref name="totalBytes"/> is included because it's 0/unknown at
    /// <see cref="InsertAsync"/> time (the HEAD request hasn't completed yet when the row is
    /// first written) and only becomes accurate once the first progress report arrives.</summary>
    public async Task UpdateProgressAsync(Guid id, DownloadState state, long bytesDownloaded, long totalBytes)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            "UPDATE Downloads SET State = @State, BytesDownloaded = @BytesDownloaded, TotalBytes = @TotalBytes, LastModifiedAt = @LastModifiedAt WHERE Id = @Id",
            new
            {
                Id = id.ToString(),
                State = (int)state,
                BytesDownloaded = bytesDownloaded,
                TotalBytes = totalBytes,
                LastModifiedAt = DateTime.UtcNow.ToString("O"),
            });
    }

    /// <summary>Updates only <c>State</c> - unlike <see cref="ResetForRestartAsync"/>, leaves
    /// <c>TotalBytes</c>/<c>BytesDownloaded</c>/<c>QueueOrder</c> untouched. Used to move a row
    /// between <see cref="DownloadState.Queued"/> and back without disturbing progress already
    /// recorded for it (e.g. re-queuing an interrupted download that was previously
    /// <see cref="DownloadState.Running"/>, which should resume from its <c>.avadm</c> footer
    /// rather than from 0) or its place in line.</summary>
    public async Task UpdateStateAsync(Guid id, DownloadState state)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            "UPDATE Downloads SET State = @State, LastModifiedAt = @LastModifiedAt WHERE Id = @Id",
            new
            {
                Id = id.ToString(),
                State = (int)state,
                LastModifiedAt = DateTime.UtcNow.ToString("O"),
            });
    }

    /// <summary>Explicit user reorder - the only thing, besides <see cref="InsertAsync"/> assigning
    /// the initial value, that ever changes a row's <c>QueueOrder</c>.</summary>
    public async Task UpdateQueueOrderAsync(Guid id, int queueOrder)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            "UPDATE Downloads SET QueueOrder = @QueueOrder WHERE Id = @Id",
            new { Id = id.ToString(), QueueOrder = queueOrder });
    }

    /// <summary>Swaps two downloads' <c>QueueOrder</c> in one transaction, so a reader (or a crash)
    /// can never see them both holding the same value or only one of them moved.</summary>
    public async Task SwapQueueOrderAsync(Guid firstId, Guid secondId)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        // Read both values first, then write them: a single CASE/UPDATE with sub-selects would read
        // rows the same statement has already updated.
        var first = await connection.QuerySingleAsync<int>("SELECT QueueOrder FROM Downloads WHERE Id = @id", new { id = firstId.ToString() }, transaction);
        var second = await connection.QuerySingleAsync<int>("SELECT QueueOrder FROM Downloads WHERE Id = @id", new { id = secondId.ToString() }, transaction);
        await connection.ExecuteAsync("UPDATE Downloads SET QueueOrder = @order WHERE Id = @id", new { id = firstId.ToString(), order = second }, transaction);
        await connection.ExecuteAsync("UPDATE Downloads SET QueueOrder = @order WHERE Id = @id", new { id = secondId.ToString(), order = first }, transaction);
        transaction.Commit();
    }

    /// <summary>Moves a download to <paramref name="queueId"/>, placing it at the end of that
    /// queue (one past its current maximum <c>QueueOrder</c>), in a single statement.</summary>
    public async Task MoveDownloadToQueueAsync(Guid id, Guid queueId)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            UPDATE Downloads SET QueueId = @QueueId,
                QueueOrder = (SELECT COALESCE(MAX(QueueOrder), 0) + 1 FROM Downloads WHERE QueueId = @QueueId)
            WHERE Id = @Id
            """,
            new { Id = id.ToString(), QueueId = queueId.ToString() });
    }

    /// <summary>Puts a download at the front of its own queue (one before that queue's minimum
    /// <c>QueueOrder</c>).</summary>
    public async Task MoveDownloadToFrontAsync(Guid id)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            UPDATE Downloads SET QueueOrder = (
                SELECT COALESCE(MIN(other.QueueOrder), 1) - 1 FROM Downloads AS other WHERE other.QueueId = Downloads.QueueId)
            WHERE Id = @Id
            """,
            new { Id = id.ToString() });
    }

    public async Task<IReadOnlyList<DownloadRecord>> GetAllAsync()
    {
        using var connection = OpenConnection();
        var rows = await connection.QueryAsync<DownloadRow>("SELECT * FROM Downloads ORDER BY CreatedAt");
        return rows.Select(r => r.ToRecord()).ToList();
    }

    public async Task<DownloadRecord?> GetByIdAsync(Guid id)
    {
        using var connection = OpenConnection();
        var row = await connection.QuerySingleOrDefaultAsync<DownloadRow>(
            "SELECT * FROM Downloads WHERE Id = @id",
            new { id = id.ToString() });
        return row?.ToRecord();
    }

    public async Task DeleteAsync(Guid id)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync("DELETE FROM Downloads WHERE Id = @id", new { id = id.ToString() });
    }

    // Dapper-friendly flat shape matching the table's column types exactly (Id/State as their
    // SQLite storage types, dates as ISO-8601 text); mapped to the public DownloadRecord after
    // the query so callers never see the storage representation.
    private sealed class DownloadRow
    {
        public string Id { get; init; } = "";
        public string Uri { get; init; } = "";
        public string DestinationPath { get; init; } = "";
        public int State { get; init; }
        public long TotalBytes { get; init; }
        public long BytesDownloaded { get; init; }
        public string CreatedAt { get; init; } = "";
        public string? LastModifiedAt { get; init; }
        public int QueueOrder { get; init; }
        public long? SpeedLimitBytesPerSecond { get; init; }
        public string QueueId { get; init; } = "";
        public string? StartedAtUtc { get; init; }
        public string? CompletedAtUtc { get; init; }
        public int? ConnectionCount { get; init; }
        public long ActiveMilliseconds { get; init; }

        public DownloadRecord ToRecord() => new(
            Guid.Parse(Id),
            Uri,
            DestinationPath,
            (DownloadState)State,
            TotalBytes,
            BytesDownloaded,
            DateTime.Parse(CreatedAt).ToUniversalTime(),
            LastModifiedAt is null ? null : DateTime.Parse(LastModifiedAt).ToUniversalTime(),
            QueueOrder,
            SpeedLimitBytesPerSecond,
            Guid.Parse(QueueId),
            StartedAtUtc is null ? null : DateTime.Parse(StartedAtUtc).ToUniversalTime(),
            CompletedAtUtc is null ? null : DateTime.Parse(CompletedAtUtc).ToUniversalTime(),
            ConnectionCount,
            TimeSpan.FromMilliseconds(ActiveMilliseconds));
    }

    private sealed class QueueRow
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public int Enabled { get; init; }
        public int IsDefault { get; init; }
        public int Days { get; init; }
        public string? StartTime { get; init; }
        public string? StopTime { get; init; }
        public int? MaxConcurrent { get; init; }
        public int WhenFinished { get; init; }
        public int SortOrder { get; init; }
        public string? RunOnceDate { get; init; }

        public QueueRecord ToRecord() => new(
            Guid.Parse(Id),
            Name,
            Enabled != 0,
            IsDefault != 0,
            (QueueDays)Days,
            StartTime is null ? null : TimeOnly.ParseExact(StartTime, "HH:mm"),
            StopTime is null ? null : TimeOnly.ParseExact(StopTime, "HH:mm"),
            MaxConcurrent,
            (QueueFinishedAction)WhenFinished,
            SortOrder,
            RunOnceDate is null ? null : DateOnly.ParseExact(RunOnceDate, "yyyy-MM-dd"));
    }
}
