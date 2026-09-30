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
    DateTime? ScheduledStartAtUtc,
    long? SpeedLimitBytesPerSecond = null,
    Guid QueueId = default)
{
    /// <summary>The queue this download belongs to; a default-constructed value reads as the Main queue.</summary>
    public Guid QueueId { get; init; } = QueueId == default ? QueueRecord.MainQueueId : QueueId;
}

public sealed record ConflictCheckResult(bool HasConflict, DownloadRecord? ExistingRecord);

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

    /// <summary>Schema version this build writes (<c>PRAGMA user_version</c>). Version 1 = queues.
    /// The older per-column migrations stay idempotent and run every start; new schema steps
    /// are gated on this number instead.</summary>
    private const int CurrentSchemaVersion = 1;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        using var connection = OpenConnection();
        var schemaVersion = await connection.ExecuteScalarAsync<int>(new CommandDefinition("PRAGMA user_version", cancellationToken: ct));
        if (schemaVersion < 1 && await TableExistsAsync(connection, "Downloads", ct))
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
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string table, CancellationToken ct) =>
        await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table", new { table }, cancellationToken: ct)) > 0;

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
            $"PRAGMA user_version = {CurrentSchemaVersion}", transaction: transaction, cancellationToken: ct));
        transaction.Commit();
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
            INSERT INTO Queues (Id, Name, Enabled, IsDefault, Days, StartTime, StopTime, MaxConcurrent, WhenFinished, SortOrder)
            VALUES (@Id, @Name, @Enabled, 0, @Days, @StartTime, @StopTime, @MaxConcurrent, @WhenFinished,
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

    /// <summary>Adds the <c>ScheduledStartAtUtc</c> column to a database created before the
    /// scheduled-downloads feature existed, following <see cref="MigrateQueueOrderColumnAsync"/>'s
    /// exact pattern. Nullable and left <c>NULL</c> for every existing row - only a
    /// <see cref="DownloadState.Scheduled"/> row ever has a value.</summary>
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

        return new DownloadRecord(id, uri, destinationPath, state, totalBytes, 0, createdAt, null, queueOrder, null, speedLimitBytesPerSecond, owningQueue);
    }

    /// <summary>Inserts a new <see cref="DownloadState.Scheduled"/> row. Unlike
    /// <see cref="InsertAsync"/>, <c>QueueOrder</c> is left at its column default (0) rather than
    /// assigned the next position - a scheduled item shouldn't occupy or compete for a queue slot
    /// until it's actually due (see <see cref="PromoteScheduledToQueuedAsync"/>, which assigns the
    /// real position at that point instead).</summary>
    public async Task<DownloadRecord> InsertScheduledAsync(Guid id, string uri, string destinationPath, DateTime scheduledStartAtUtc, long? speedLimitBytesPerSecond = null)
    {
        var createdAt = DateTime.UtcNow;
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            INSERT INTO Downloads (Id, Uri, DestinationPath, State, TotalBytes, BytesDownloaded, CreatedAt, LastModifiedAt, QueueOrder, ScheduledStartAtUtc, SpeedLimitBytesPerSecond)
            VALUES (@Id, @Uri, @DestinationPath, @State, 0, 0, @CreatedAt, NULL, 0, @ScheduledStartAtUtc, @SpeedLimit)
            """,
            new
            {
                Id = id.ToString(),
                Uri = uri,
                DestinationPath = destinationPath,
                State = (int)DownloadState.Scheduled,
                CreatedAt = createdAt.ToString("O"),
                ScheduledStartAtUtc = scheduledStartAtUtc.ToString("O"),
                SpeedLimit = speedLimitBytesPerSecond,
            });

        return new DownloadRecord(id, uri, destinationPath, DownloadState.Scheduled, 0, 0, createdAt, null, 0, scheduledStartAtUtc, speedLimitBytesPerSecond);
    }

    /// <summary>The due-time transition for a <see cref="DownloadState.Scheduled"/> row: flips it
    /// to <see cref="DownloadState.Queued"/> and, in the same statement, assigns it a fresh
    /// <c>QueueOrder</c> (one past the current maximum, same subquery <see cref="InsertAsync"/>
    /// uses) - so a schedule created long ago doesn't jump the line just because it was left at
    /// <c>QueueOrder</c> 0 the whole time it waited; it joins the back of the queue at the moment
    /// it actually becomes due, exactly like a brand-new add would. <c>ScheduledStartAtUtc</c> is
    /// left in place (harmless once the row is no longer <see cref="DownloadState.Scheduled"/>,
    /// and lets a caller still see when it was originally due).</summary>
    public async Task PromoteScheduledToQueuedAsync(Guid id)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            UPDATE Downloads SET State = @State,
                QueueOrder = (SELECT COALESCE(MAX(other.QueueOrder), 0) + 1 FROM Downloads AS other WHERE other.QueueId = Downloads.QueueId),
                LastModifiedAt = @LastModifiedAt
            WHERE Id = @Id
            """,
            new
            {
                Id = id.ToString(),
                State = (int)DownloadState.Queued,
                LastModifiedAt = DateTime.UtcNow.ToString("O"),
            });
    }

    /// <summary>Re-arms an existing row as a fresh <see cref="DownloadState.Scheduled"/> row -
    /// the schedule counterpart to <see cref="ResetForRestartAsync"/>, used when
    /// <see cref="DownloadManager.ScheduleDownloadAsync"/> resolves a conflict via Resume or
    /// Overwrite against an existing (Uri, DestinationPath) row. Same <paramref name="id"/> and
    /// <c>CreatedAt</c> as before; size/progress reset to 0 and <c>QueueOrder</c> left untouched
    /// (unused while <see cref="DownloadState.Scheduled"/>, and reassigned by
    /// <see cref="PromoteScheduledToQueuedAsync"/> once due regardless of its current value).</summary>
    public async Task<DownloadRecord> ResetForScheduleAsync(Guid id, DateTime scheduledStartAtUtc, long? speedLimitBytesPerSecond)
    {
        using var connection = OpenConnection();
        var lastModifiedAt = DateTime.UtcNow;
        await connection.ExecuteAsync(
            "UPDATE Downloads SET State = @State, TotalBytes = 0, BytesDownloaded = 0, LastModifiedAt = @LastModifiedAt, ScheduledStartAtUtc = @ScheduledStartAtUtc, SpeedLimitBytesPerSecond = @SpeedLimit WHERE Id = @Id",
            new
            {
                Id = id.ToString(),
                State = (int)DownloadState.Scheduled,
                LastModifiedAt = lastModifiedAt.ToString("O"),
                ScheduledStartAtUtc = scheduledStartAtUtc.ToString("O"),
                SpeedLimit = speedLimitBytesPerSecond,
            });

        var row = await GetByIdAsync(id)
            ?? throw new InvalidOperationException($"ResetForScheduleAsync: no row found for id {id} - caller must pass the id of an existing record.");
        return row;
    }

    /// <summary>Re-arms an existing row for a resume/overwrite restart: same <paramref name="id"/>,
    /// <c>CreatedAt</c>, and <c>QueueOrder</c> as before (the row's identity, history, and queue
    /// position don't change just because the process restarted), but state/size/progress reset
    /// to reflect the fresh attempt. Used instead of <see cref="InsertAsync"/> when
    /// <see cref="DownloadManager.AddDownloadAsync"/> resolves a conflict via Resume or Overwrite,
    /// since the conflicting row (same Uri + DestinationPath) is still present and a second
    /// INSERT would trip the UNIQUE constraint - and would also hand back a new Id, orphaning any
    /// UI row already keyed on the old one. Also clears <c>ScheduledStartAtUtc</c> back to
    /// <c>NULL</c>: a row reaching this method is moving to <see cref="DownloadState.Running"/> or
    /// <see cref="DownloadState.Queued"/>, never back to <see cref="DownloadState.Scheduled"/>, so
    /// a stale schedule timestamp left over from a previous <see cref="DownloadState.Scheduled"/>
    /// row at this same identity would be misleading if ever surfaced. The per-download limit is
    /// replaced by <paramref name="speedLimitBytesPerSecond"/> (callers pass the effective value,
    /// which is the existing one unless the caller chose a new one).</summary>
    public async Task<DownloadRecord> ResetForRestartAsync(Guid id, DownloadState state, long totalBytes, long? speedLimitBytesPerSecond)
    {
        using var connection = OpenConnection();
        var lastModifiedAt = DateTime.UtcNow;
        await connection.ExecuteAsync(
            "UPDATE Downloads SET State = @State, TotalBytes = @TotalBytes, BytesDownloaded = 0, LastModifiedAt = @LastModifiedAt, ScheduledStartAtUtc = NULL, SpeedLimitBytesPerSecond = @SpeedLimit WHERE Id = @Id",
            new
            {
                Id = id.ToString(),
                State = (int)state,
                TotalBytes = totalBytes,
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
        public string? ScheduledStartAtUtc { get; init; }
        public long? SpeedLimitBytesPerSecond { get; init; }
        public string QueueId { get; init; } = "";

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
            ScheduledStartAtUtc is null ? null : DateTime.Parse(ScheduledStartAtUtc).ToUniversalTime(),
            SpeedLimitBytesPerSecond,
            Guid.Parse(QueueId));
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
            SortOrder);
    }
}
