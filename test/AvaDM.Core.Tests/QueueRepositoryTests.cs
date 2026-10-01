using AvaDM.Core;
using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AvaDM.Core.Tests;

public sealed class QueueRepositoryTests : IDisposable
{
    private readonly string _tempDirectory = Directory.CreateTempSubdirectory("avadm-queue-tests-").FullName;
    private string DatabasePath => Path.Combine(_tempDirectory, "avadm.db");

    [Fact]
    public async Task Initialize_FreshDatabase_SeedsMainQueue()
    {
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();

        var queues = await repository.GetQueuesAsync();

        var main = Assert.Single(queues);
        Assert.Equal(QueueRecord.MainQueueId, main.Id);
        Assert.True(main.IsDefault);
        Assert.True(main.Enabled);
        Assert.Equal(QueueDays.None, main.Days);
        Assert.Null(main.StartTime);
        Assert.Null(main.StopTime);
        Assert.Equal(3, await UserVersionAsync());
    }

    [Fact]
    public async Task Initialize_CalledTwice_KeepsSingleMainQueue()
    {
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InitializeAsync();

        Assert.Single(await repository.GetQueuesAsync());
        Assert.Equal(3, await UserVersionAsync());
    }

    [Fact]
    public async Task Initialize_LegacyDatabase_BackfillsMainQueueAndKeepsRowsAndWritesBackup()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        await CreateLegacyDatabaseAsync(firstId, secondId);

        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();

        var rows = await repository.GetAllAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(QueueRecord.MainQueueId, r.QueueId));
        Assert.Equal("http://x/a", rows.Single(r => r.Id == firstId).Uri);
        Assert.Equal(3, await UserVersionAsync());

        var backup = Directory.GetFiles(_tempDirectory, "avadm.db.bak-v0*").Single();
        using var connection = new SqliteConnection($"Data Source={backup}");
        Assert.Equal(2, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Downloads"));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM pragma_table_info('Downloads') WHERE name = 'QueueId'"));
    }

    [Fact]
    public async Task Initialize_SchemaV1Database_FoldsScheduledRowsIntoRunOnceQueuesAndWritesBackup()
    {
        var scheduledId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var dueUtc = new DateTime(2026, 10, 5, 3, 30, 45, DateTimeKind.Utc);
        await using (var connection = new SqliteConnection($"Data Source={DatabasePath}"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await connection.ExecuteAsync(
                $"""
                CREATE TABLE Downloads (Id TEXT PRIMARY KEY, Uri TEXT NOT NULL, DestinationPath TEXT NOT NULL,
                    State INTEGER NOT NULL, TotalBytes INTEGER NOT NULL, BytesDownloaded INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL, LastModifiedAt TEXT, QueueOrder INTEGER NOT NULL DEFAULT 0,
                    ScheduledStartAtUtc TEXT, SpeedLimitBytesPerSecond INTEGER,
                    QueueId TEXT NOT NULL DEFAULT '{QueueRecord.MainQueueId}', UNIQUE(Uri, DestinationPath));
                CREATE TABLE Queues (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Enabled INTEGER NOT NULL DEFAULT 1,
                    IsDefault INTEGER NOT NULL DEFAULT 0, Days INTEGER NOT NULL DEFAULT 0, StartTime TEXT, StopTime TEXT,
                    MaxConcurrent INTEGER, WhenFinished INTEGER NOT NULL DEFAULT 0, SortOrder INTEGER NOT NULL DEFAULT 0);
                INSERT INTO Queues (Id, Name, IsDefault) VALUES ('{QueueRecord.MainQueueId}', 'Main queue', 1);
                INSERT INTO Downloads (Id, Uri, DestinationPath, State, TotalBytes, CreatedAt, ScheduledStartAtUtc)
                VALUES ('{scheduledId}', 'http://x/s', '/tmp/dir/movie.iso', 8, 0, '2026-01-01T00:00:00.0000000Z', '{dueUtc:O}');
                INSERT INTO Downloads (Id, Uri, DestinationPath, State, TotalBytes, CreatedAt)
                VALUES ('{otherId}', 'http://x/o', '/tmp/dir/other.bin', 3, 10, '2026-01-01T00:00:00.0000000Z');
                PRAGMA user_version = 1;
                """);
        }

        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();

        var scheduled = (await repository.GetByIdAsync(scheduledId))!;
        Assert.Equal(DownloadState.Queued, scheduled.State);
        Assert.NotEqual(QueueRecord.MainQueueId, scheduled.QueueId);
        var queue = (await repository.GetQueueByIdAsync(scheduled.QueueId))!;
        var due = dueUtc.ToLocalTime();
        Assert.Equal("Scheduled: movie.iso", queue.Name);
        Assert.Equal(DateOnly.FromDateTime(due), queue.RunOnceDate);
        Assert.Equal(new TimeOnly(due.Hour, due.Minute), queue.StartTime);
        Assert.Equal(QueueDays.None, queue.Days);
        Assert.Equal(QueueRecord.MainQueueId, (await repository.GetByIdAsync(otherId))!.QueueId);
        Assert.Equal(3, await UserVersionAsync());
        Assert.Single(Directory.GetFiles(_tempDirectory, "avadm.db.bak-v1*"));
    }

    [Fact]
    public async Task Initialize_SchemaV2Database_AddsFinishColumnsAndLeavesOldRowsEmpty()
    {
        var id = Guid.NewGuid();
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id, "http://x/a", "/tmp/a", DownloadState.Completed, 100);
        await using (var connection = new SqliteConnection($"Data Source={DatabasePath}"))
        {
            // Pose as a build that predates the finish-time columns.
            await connection.ExecuteAsync(
                "ALTER TABLE Downloads DROP COLUMN StartedAtUtc; ALTER TABLE Downloads DROP COLUMN CompletedAtUtc; " +
                "ALTER TABLE Downloads DROP COLUMN ConnectionCount; ALTER TABLE Downloads DROP COLUMN ActiveMilliseconds; PRAGMA user_version = 2;");
        }

        await new DownloadRepository(DatabasePath).InitializeAsync();

        var record = (await repository.GetByIdAsync(id))!;
        Assert.Equal(3, await UserVersionAsync());
        Assert.Null(record.StartedAtUtc);
        Assert.Null(record.CompletedAtUtc);
        Assert.Null(record.ConnectionCount);
        Assert.Null(record.Took);
        Assert.Null(record.AverageSpeedBytesPerSecond);
        Assert.Single(Directory.GetFiles(_tempDirectory, "avadm.db.bak-v2*"));
    }

    [Fact]
    public async Task RecordRunEnded_Completed_StoresFinishTimeConnectionsAndSumsActiveTimeAcrossRuns()
    {
        var id = Guid.NewGuid();
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id, "http://x/a", "/tmp/a", DownloadState.Running, 1000);

        await repository.MarkStartedAsync(id);
        await repository.RecordRunEndedAsync(id, TimeSpan.FromSeconds(2), completed: false, connectionCount: 3);
        Assert.Null((await repository.GetByIdAsync(id))!.CompletedAtUtc);

        await repository.MarkStartedAsync(id);
        await repository.RecordRunEndedAsync(id, TimeSpan.FromSeconds(3), completed: true, connectionCount: 5);

        var record = (await repository.GetByIdAsync(id))!;
        Assert.NotNull(record.StartedAtUtc);
        Assert.NotNull(record.CompletedAtUtc);
        Assert.Equal(5, record.ConnectionCount);
        Assert.Equal(TimeSpan.FromSeconds(5), record.Took);
        Assert.Equal(200, record.AverageSpeedBytesPerSecond);
    }

    [Fact]
    public async Task ResetForRestart_ClearsFinishDataAndActiveTimeUnlessResuming()
    {
        var id = Guid.NewGuid();
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id, "http://x/a", "/tmp/a", DownloadState.Running, 1000);
        await repository.RecordRunEndedAsync(id, TimeSpan.FromSeconds(4), completed: false, connectionCount: 2);

        await repository.ResetForRestartAsync(id, DownloadState.Running, 0, null, keepActiveTime: true);
        Assert.Equal(TimeSpan.FromSeconds(4), (await repository.GetByIdAsync(id))!.ActiveTime);

        await repository.ResetForRestartAsync(id, DownloadState.Running, 0, null);
        var record = (await repository.GetByIdAsync(id))!;
        Assert.Equal(TimeSpan.Zero, record.ActiveTime);
        Assert.Null(record.CompletedAtUtc);
    }

    [Fact]
    public async Task InsertQueue_RoundTripsRunOnceDate()
    {
        var repository = await InitializedAsync();
        var queue = NewQueue("Once", start: new TimeOnly(4, 15)) with { RunOnceDate = new DateOnly(2026, 12, 24) };

        await repository.InsertQueueAsync(queue);

        var loaded = (await repository.GetQueueByIdAsync(queue.Id))!;
        Assert.Equal(new DateOnly(2026, 12, 24), loaded.RunOnceDate);
        Assert.True(loaded.IsRunOnce);
    }

    [Fact]
    public async Task Initialize_FreshDatabase_WritesNoBackup()
    {
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();

        Assert.Empty(Directory.GetFiles(_tempDirectory, "*.bak-*"));
    }

    [Fact]
    public async Task InsertQueue_RoundTripsScheduleAndAppendsSortOrder()
    {
        var repository = await InitializedAsync();
        var night = NewQueue("Night", QueueDays.Weekdays, new TimeOnly(1, 0), new TimeOnly(7, 30), maxConcurrent: 2, QueueFinishedAction.Shutdown);

        await repository.InsertQueueAsync(night);
        await repository.InsertQueueAsync(NewQueue("Other"));

        var loaded = await repository.GetQueueByIdAsync(night.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Night", loaded.Name);
        Assert.Equal(QueueDays.Weekdays, loaded.Days);
        Assert.Equal(new TimeOnly(1, 0), loaded.StartTime);
        Assert.Equal(new TimeOnly(7, 30), loaded.StopTime);
        Assert.Equal(2, loaded.MaxConcurrent);
        Assert.Equal(QueueFinishedAction.Shutdown, loaded.WhenFinished);
        Assert.False(loaded.IsDefault);

        var all = await repository.GetQueuesAsync();
        Assert.Equal(["Main queue", "Night", "Other"], all.Select(q => q.Name).ToArray());
        Assert.True(all[1].SortOrder < all[2].SortOrder);
    }

    [Fact]
    public async Task UpdateQueue_ChangesFieldsOfNonDefaultQueue()
    {
        var repository = await InitializedAsync();
        var queue = NewQueue("Night", QueueDays.Weekends, new TimeOnly(2, 0), new TimeOnly(6, 0));
        await repository.InsertQueueAsync(queue);

        await repository.UpdateQueueAsync(queue with { Name = "Late", Enabled = false, Days = QueueDays.Everyday, MaxConcurrent = 4 });

        var loaded = await repository.GetQueueByIdAsync(queue.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Late", loaded.Name);
        Assert.False(loaded.Enabled);
        Assert.Equal(QueueDays.Everyday, loaded.Days);
        Assert.Equal(4, loaded.MaxConcurrent);
    }

    [Fact]
    public async Task UpdateQueue_MainQueue_KeepsItAlwaysOnWithoutSchedule()
    {
        var repository = await InitializedAsync();
        var main = (await repository.GetQueueByIdAsync(QueueRecord.MainQueueId))!;

        await repository.UpdateQueueAsync(main with
        {
            Name = "Everything",
            Enabled = false,
            Days = QueueDays.Weekends,
            StartTime = new TimeOnly(1, 0),
            StopTime = new TimeOnly(2, 0),
            MaxConcurrent = 3,
            WhenFinished = QueueFinishedAction.Sleep,
        });

        var loaded = (await repository.GetQueueByIdAsync(QueueRecord.MainQueueId))!;
        Assert.Equal("Everything", loaded.Name);
        Assert.True(loaded.Enabled);
        Assert.Equal(QueueDays.None, loaded.Days);
        Assert.Null(loaded.StartTime);
        Assert.Null(loaded.StopTime);
        Assert.Equal(3, loaded.MaxConcurrent);
        Assert.Equal(QueueFinishedAction.Sleep, loaded.WhenFinished);
        Assert.True(loaded.IsDefault);
    }

    [Fact]
    public async Task DeleteQueue_MainQueue_IsRefused()
    {
        var repository = await InitializedAsync();

        Assert.False(await repository.DeleteQueueAsync(QueueRecord.MainQueueId));
        Assert.NotNull(await repository.GetQueueByIdAsync(QueueRecord.MainQueueId));
    }

    [Fact]
    public async Task DeleteQueue_MovesItsDownloadsToMain()
    {
        var repository = await InitializedAsync();
        var queue = NewQueue("Night");
        await repository.InsertQueueAsync(queue);
        var downloadId = Guid.NewGuid();
        await repository.InsertAsync(downloadId, "http://x/a", Path.Combine(_tempDirectory, "a"), DownloadState.Queued, 0, queueId: queue.Id);
        Assert.Equal(queue.Id, (await repository.GetByIdAsync(downloadId))!.QueueId);

        Assert.True(await repository.DeleteQueueAsync(queue.Id));

        Assert.Null(await repository.GetQueueByIdAsync(queue.Id));
        Assert.Equal(QueueRecord.MainQueueId, (await repository.GetByIdAsync(downloadId))!.QueueId);
    }

    [Fact]
    public async Task DeleteQueue_Unknown_ReturnsFalse()
    {
        var repository = await InitializedAsync();

        Assert.False(await repository.DeleteQueueAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Insert_WithoutQueue_GoesToMain()
    {
        var repository = await InitializedAsync();
        var id = Guid.NewGuid();

        var record = await repository.InsertAsync(id, "http://x/a", Path.Combine(_tempDirectory, "a"), DownloadState.Queued, 0);

        Assert.Equal(QueueRecord.MainQueueId, record.QueueId);
        Assert.Equal(QueueRecord.MainQueueId, (await repository.GetByIdAsync(id))!.QueueId);
    }

    [Fact]
    public async Task Insert_AssignsQueueOrderPerQueue()
    {
        var repository = await InitializedAsync();
        var queue = NewQueue("Night");
        await repository.InsertQueueAsync(queue);

        var main1 = await repository.InsertAsync(Guid.NewGuid(), "http://x/1", Path.Combine(_tempDirectory, "1"), DownloadState.Queued, 0);
        var night1 = await repository.InsertAsync(Guid.NewGuid(), "http://x/2", Path.Combine(_tempDirectory, "2"), DownloadState.Queued, 0, queueId: queue.Id);
        var main2 = await repository.InsertAsync(Guid.NewGuid(), "http://x/3", Path.Combine(_tempDirectory, "3"), DownloadState.Queued, 0);

        Assert.Equal(1, main1.QueueOrder);
        Assert.Equal(1, night1.QueueOrder);
        Assert.Equal(2, main2.QueueOrder);
    }

    [Fact]
    public async Task MoveDownloadToQueue_AppendsToTheDestinationQueue()
    {
        var repository = await InitializedAsync();
        var queue = NewQueue("Night");
        await repository.InsertQueueAsync(queue);
        await repository.InsertAsync(Guid.NewGuid(), "http://x/1", Path.Combine(_tempDirectory, "1"), DownloadState.Queued, 0, queueId: queue.Id);
        var mover = Guid.NewGuid();
        await repository.InsertAsync(mover, "http://x/2", Path.Combine(_tempDirectory, "2"), DownloadState.Queued, 0);

        await repository.MoveDownloadToQueueAsync(mover, queue.Id);

        var moved = (await repository.GetByIdAsync(mover))!;
        Assert.Equal(queue.Id, moved.QueueId);
        Assert.Equal(2, moved.QueueOrder);
    }

    [Fact]
    public async Task SwapQueueOrder_ExchangesBothValues_AndMoveToFrontGoesBeforeTheFirst()
    {
        var repository = await InitializedAsync();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await repository.InsertAsync(first, "http://x/1", Path.Combine(_tempDirectory, "1"), DownloadState.Queued, 0);
        await repository.InsertAsync(second, "http://x/2", Path.Combine(_tempDirectory, "2"), DownloadState.Queued, 0);

        await repository.SwapQueueOrderAsync(first, second);
        Assert.Equal(2, (await repository.GetByIdAsync(first))!.QueueOrder);
        Assert.Equal(1, (await repository.GetByIdAsync(second))!.QueueOrder);

        await repository.MoveDownloadToFrontAsync(first);
        Assert.True((await repository.GetByIdAsync(first))!.QueueOrder < (await repository.GetByIdAsync(second))!.QueueOrder);
    }

    private async Task<DownloadRepository> InitializedAsync()
    {
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        return repository;
    }

    private static QueueRecord NewQueue(
        string name,
        QueueDays days = QueueDays.None,
        TimeOnly? start = null,
        TimeOnly? stop = null,
        int? maxConcurrent = null,
        QueueFinishedAction whenFinished = QueueFinishedAction.DoNothing) =>
        new(Guid.NewGuid(), name, true, false, days, start, stop, maxConcurrent, whenFinished, 0);

    private async Task<int> UserVersionAsync()
    {
        using var connection = new SqliteConnection($"Data Source={DatabasePath}");
        return await connection.ExecuteScalarAsync<int>("PRAGMA user_version");
    }

    // The schema as it was before queues existed (oldest columns only; the column migrations add the rest).
    private async Task CreateLegacyDatabaseAsync(Guid firstId, Guid secondId)
    {
        using var connection = new SqliteConnection($"Data Source={DatabasePath}");
        await connection.ExecuteAsync(
            """
            CREATE TABLE Downloads (
                Id TEXT PRIMARY KEY, Uri TEXT NOT NULL, DestinationPath TEXT NOT NULL, State INTEGER NOT NULL,
                TotalBytes INTEGER NOT NULL, BytesDownloaded INTEGER NOT NULL DEFAULT 0, CreatedAt TEXT NOT NULL,
                LastModifiedAt TEXT, UNIQUE(Uri, DestinationPath));
            INSERT INTO Downloads (Id, Uri, DestinationPath, State, TotalBytes, CreatedAt)
            VALUES (@first, 'http://x/a', '/tmp/a', 3, 10, '2026-01-01T00:00:00.0000000Z'),
                   (@second, 'http://x/b', '/tmp/b', 6, 20, '2026-01-02T00:00:00.0000000Z');
            """,
            new { first = firstId.ToString(), second = secondId.ToString() });
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDirectory, recursive: true); } catch { /* best effort */ }
    }
}
