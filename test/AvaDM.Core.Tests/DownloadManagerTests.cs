using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AvaDM.Core;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace AvaDM.Core.Tests;

public sealed class DownloadManagerTests : IDisposable
{
    private readonly string _tempDirectory = Directory.CreateTempSubdirectory("avadm-tests-").FullName;
    private string DatabasePath => Path.Combine(_tempDirectory, "avadm.db");

    [Fact]
    public async Task RemoveDownloadAsync_UnknownId_ReturnsNotFoundError()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var result = await manager.RemoveDownloadAsync(Guid.NewGuid(), deleteFile: false);

        Assert.False(result.Success);
        Assert.Equal("No download found with that id.", result.Error);
    }

    [Fact]
    public async Task RemoveDownloadAsync_DeleteFileFalse_RemovesIndexAndKeepsDestination()
    {
        var destination = Path.Combine(_tempDirectory, "keep.bin");
        await File.WriteAllTextAsync(destination, "keep this file");
        var id = Guid.NewGuid();
        var repository = await SeedRecordAsync(id, "http://127.0.0.1/keep.bin", destination, DownloadState.Completed);

        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var result = await manager.RemoveDownloadAsync(id, deleteFile: false);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Null(await repository.GetByIdAsync(id));
        Assert.True(File.Exists(destination));
        Assert.Equal("keep this file", await File.ReadAllTextAsync(destination));
    }

    [Fact]
    public async Task RemoveDownloadAsync_DeleteFileTrue_DeletesFinalDestinationAndSidecar()
    {
        var destination = Path.Combine(_tempDirectory, "delete.bin");
        var sidecar = destination + ".avadm";
        await File.WriteAllTextAsync(destination, "final");
        await File.WriteAllTextAsync(sidecar, "working");
        var id = Guid.NewGuid();
        var repository = await SeedRecordAsync(id, "http://127.0.0.1/delete.bin", destination, DownloadState.Completed);

        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var result = await manager.RemoveDownloadAsync(id, deleteFile: true);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Null(await repository.GetByIdAsync(id));
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(sidecar));
    }

    [Fact]
    public async Task RemoveDownloadAsync_DeleteFileTrue_DeletesWorkingSidecarWhenFinalIsMissing()
    {
        var destination = Path.Combine(_tempDirectory, "in-progress.bin");
        var sidecar = destination + ".avadm";
        await File.WriteAllTextAsync(sidecar, "partial working data");
        var id = Guid.NewGuid();
        var repository = await SeedRecordAsync(id, "http://127.0.0.1/in-progress.bin", destination, DownloadState.Paused);

        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var result = await manager.RemoveDownloadAsync(id, deleteFile: true);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Null(await repository.GetByIdAsync(id));
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(sidecar));
    }

    [Fact]
    public async Task Repository_DatabaseWithoutSpeedLimitColumn_MigratesWithNullLimit()
    {
        var id = Guid.NewGuid();
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DatabasePath}"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var create = connection.CreateCommand();
            create.CommandText =
                """
                CREATE TABLE Downloads (Id TEXT PRIMARY KEY, Uri TEXT NOT NULL, DestinationPath TEXT NOT NULL,
                    State INTEGER NOT NULL, TotalBytes INTEGER NOT NULL, BytesDownloaded INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL, LastModifiedAt TEXT, QueueOrder INTEGER NOT NULL DEFAULT 0,
                    ScheduledStartAtUtc TEXT, UNIQUE(Uri, DestinationPath));
                INSERT INTO Downloads (Id, Uri, DestinationPath, State, TotalBytes, CreatedAt)
                VALUES ($id, 'http://x.test/a', '/tmp/a', 4, 10, '2026-01-01T00:00:00.0000000Z');
                """;
            create.Parameters.AddWithValue("$id", id.ToString());
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Null((await repository.GetByIdAsync(id))!.SpeedLimitBytesPerSecond);
        await repository.UpdateSpeedLimitAsync(id, 777);
        Assert.Equal(777, (await repository.GetByIdAsync(id))!.SpeedLimitBytesPerSecond);
    }

    [Fact]
    public async Task AddDownloadAsync_PersistsPerDownloadLimitInTheRecord()
    {
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(512 * 1024), holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(
            server.Uri, Path.Combine(_tempDirectory, "limited.bin"),
            new DownloadOptions { InitialSpeedLimitBytesPerSecond = 54_321 });

        Assert.Equal(54_321, (await manager.GetDownloadAsync(added.Id!.Value))!.SpeedLimitBytesPerSecond);
        Assert.Equal(54_321, added.Handle!.SpeedLimitBytesPerSecond);
        await manager.CancelDownloadAsync(added.Id.Value);
    }

    [Fact]
    public async Task QueuedDownload_StartsWithItsPersistedLimit()
    {
        await using var server1 = await LocalHttpServer.StartAsync(CreatePayload(512 * 1024), holdBody: true);
        await using var server2 = await LocalHttpServer.StartAsync(CreatePayload(512 * 1024), holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var first = await manager.AddDownloadAsync(server1.Uri, Path.Combine(_tempDirectory, "q1.bin"));
        var second = await manager.AddDownloadAsync(
            server2.Uri, Path.Combine(_tempDirectory, "q2.bin"),
            new DownloadOptions { InitialSpeedLimitBytesPerSecond = 12_345 });
        Assert.Null(second.Handle); // queued: no live handle yet

        // Changing it while still queued (no handle) must stick too.
        Assert.True(await manager.SetDownloadSpeedLimitAsync(second.Id!.Value, 23_456));

        await manager.CancelDownloadAsync(first.Id!.Value); // frees the slot
        var deadline = DateTime.UtcNow.AddSeconds(5);
        DownloadHandle? handle;
        while ((handle = manager.GetActiveHandle(second.Id.Value)) is null && DateTime.UtcNow < deadline)
            await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.NotNull(handle);
        Assert.Equal(23_456, handle!.SpeedLimitBytesPerSecond);
        await manager.CancelDownloadAsync(second.Id.Value);
    }

    [Fact]
    public async Task Resume_WithoutOptions_KeepsLimit_ButOverwriteWithOptionsReplacesIt()
    {
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(512 * 1024), holdBody: true);
        var destination = Path.Combine(_tempDirectory, "resumed.bin");
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(
            server.Uri, destination, new DownloadOptions { InitialSpeedLimitBytesPerSecond = 11_111 });
        var id = added.Id!.Value;
        await manager.CancelDownloadAsync(id);

        var resumed = await manager.ResumeDownloadAsync(id);
        Assert.True(resumed.Success);
        Assert.Equal(11_111, resumed.Handle!.SpeedLimitBytesPerSecond);
        Assert.Equal(11_111, (await manager.GetDownloadAsync(id))!.SpeedLimitBytesPerSecond);
        await manager.CancelDownloadAsync(id);

        var overwritten = await manager.AddDownloadAsync(
            server.Uri, destination, new DownloadOptions(), new ConflictResolution.Overwrite());
        Assert.True(overwritten.Success);
        Assert.Null(overwritten.Handle!.SpeedLimitBytesPerSecond);
        Assert.Null((await manager.GetDownloadAsync(id))!.SpeedLimitBytesPerSecond);
        await manager.CancelDownloadAsync(id);
    }

    [Fact]
    public async Task SetDownloadSpeedLimitAsync_AppliesToLiveHandle_PersistsAndRejectsUnknownOrInvalid()
    {
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(512 * 1024), holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "live.bin"));
        var id = added.Id!.Value;

        Assert.True(await manager.SetDownloadSpeedLimitAsync(id, 99_000));
        Assert.Equal(99_000, added.Handle!.SpeedLimitBytesPerSecond);
        Assert.Equal(99_000, (await manager.GetDownloadAsync(id))!.SpeedLimitBytesPerSecond);

        Assert.True(await manager.SetDownloadSpeedLimitAsync(id, null));
        Assert.Null(added.Handle.SpeedLimitBytesPerSecond);
        Assert.Null((await manager.GetDownloadAsync(id))!.SpeedLimitBytesPerSecond);

        Assert.False(await manager.SetDownloadSpeedLimitAsync(Guid.NewGuid(), 1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.SetDownloadSpeedLimitAsync(id, 0));
        await manager.CancelDownloadAsync(id);
    }

    [Fact]
    public void SetGlobalSpeedLimit_UpdatesGetterSettingsAndRaisesEvent()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        long? raised = -1;
        manager.GlobalSpeedLimitChanged += (_, limit) => raised = limit;

        manager.SetGlobalSpeedLimit(123_456);
        Assert.Equal(123_456, manager.GlobalSpeedLimitBytesPerSecond);
        Assert.Equal(123_456, raised);

        manager.SetGlobalSpeedLimit(null);
        Assert.Null(manager.GlobalSpeedLimitBytesPerSecond);
        Assert.Null(raised);

        Assert.Throws<ArgumentOutOfRangeException>(() => manager.SetGlobalSpeedLimit(0));
    }

    /// <summary>The global limit throttles a real transfer and, unlike the old per-download
    /// default, doesn't show up as the download's own limit.</summary>
    [Fact]
    public async Task GlobalSpeedLimit_ThrottlesADownload_WithoutBecomingItsPerDownloadLimit()
    {
        var payload = CreatePayload(40_000);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var destination = Path.Combine(_tempDirectory, "throttled.bin");
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        manager.SetGlobalSpeedLimit(20_000);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var added = await manager.AddDownloadAsync(server.Uri, destination);
        Assert.True(added.Success);
        Assert.Null(added.Handle!.SpeedLimitBytesPerSecond);
        await added.Handle.Completion.WaitAsync(TimeSpan.FromSeconds(30));

        // 40_000 bytes at 20_000 B/s, less the one-second burst the bucket may allow.
        Assert.True(sw.Elapsed > TimeSpan.FromSeconds(0.8), $"finished too fast: {sw.Elapsed}");
        Assert.Equal(payload, await File.ReadAllBytesAsync(destination));
    }

    [Fact]
    public async Task RemoveDownloadAsync_ActiveHandle_CancelsDownloadAndRemovesIndex()
    {
        var payload = CreatePayload(512 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: true);
        var destination = Path.Combine(_tempDirectory, "cancelled.bin");
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(server.Uri, destination);
        Assert.True(added.Success);
        Assert.NotNull(added.Id);
        Assert.NotNull(added.Handle);
        var id = added.Id!.Value;
        var handle = added.Handle!;

        var result = await manager.RemoveDownloadAsync(id, deleteFile: true);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.True(handle.Completion.IsCompleted);
        Assert.True(handle.Completion.IsCanceled || handle.Completion.IsFaulted);
        var completionException = await Record.ExceptionAsync(async () => await handle.Completion);
        Assert.NotNull(completionException);
        Assert.IsAssignableFrom<OperationCanceledException>(completionException);
        Assert.Null(await manager.GetDownloadAsync(id));
    }

    /// <summary>Guards against two handles ending up simultaneously active for the same download
    /// id - which could otherwise happen when, say, DownloadManager's internal auto-retry has
    /// already replaced a failed handle in the background (the UI never learns about that
    /// replacement directly) and a user, seeing a seemingly-stuck row, clicks Resume themselves.
    /// Without the stale-handle guard, both handles would hold their own open file handle on the
    /// same .avadm file and race each other to write/checkpoint/finalize it.</summary>
    [Fact]
    public async Task AddDownloadAsync_ResumeWhileHandleStillActive_CancelsStaleHandleBeforeStartingNew()
    {
        var payload = CreatePayload(512 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: true);
        var destination = Path.Combine(_tempDirectory, "still-active.bin");
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var first = await manager.AddDownloadAsync(server.Uri, destination);
        Assert.True(first.Success);
        var id = first.Id!.Value;
        var staleHandle = first.Handle!;

        // Make sure the first download is genuinely in flight (its GET held open by the server)
        // before racing a second AddDownloadAsync against it.
        await server.GetHeadersSent;

        var second = await manager.AddDownloadAsync(server.Uri, destination, null, new ConflictResolution.Resume());

        Assert.True(second.Success);
        Assert.Equal(id, second.Id);
        Assert.NotSame(staleHandle, second.Handle);

        Assert.True(staleHandle.Completion.IsCompleted);
        var staleException = await Record.ExceptionAsync(async () => await staleHandle.Completion);
        Assert.IsAssignableFrom<OperationCanceledException>(staleException);

        // Must point at the new handle - not left null, and not clobbered back by the stale
        // handle's own finally-block cleanup running after the new one had already registered.
        Assert.Same(second.Handle, manager.GetActiveHandle(id));
    }

    [Fact]
    public async Task ResumeDownloadAsync_UnknownId_ReturnsNotFoundError()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var result = await manager.ResumeDownloadAsync(Guid.NewGuid());

        Assert.False(result.Success);
        Assert.Equal("No download found with that id.", result.Error);
        Assert.Null(result.Id);
        Assert.Null(result.Handle);
    }

    [Fact]
    public async Task ResumeDownloadAsync_CompletedRecord_DelegatesToAddAndReportsCompletedConflict()
    {
        var uri = new Uri("http://127.0.0.1/completed.bin");
        var destination = Path.Combine(_tempDirectory, "completed.bin");
        var id = Guid.NewGuid();
        var repository = await SeedRecordAsync(id, uri.AbsoluteUri, destination, DownloadState.Completed, 25);

        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var result = await manager.ResumeDownloadAsync(id);

        Assert.False(result.Success);
        Assert.Null(result.Id);
        Assert.Null(result.Handle);
        Assert.Equal("Download already completed.", result.Error);
        Assert.NotNull(result.Conflict);
        Assert.True(result.Conflict!.HasConflict);
        Assert.Equal(id, result.Conflict.ExistingRecord!.Id);
        Assert.Equal(uri.AbsoluteUri, result.Conflict.ExistingRecord.Uri);
        Assert.Equal(Path.GetFullPath(destination), result.Conflict.ExistingRecord.DestinationPath);
        Assert.NotNull(await repository.GetByIdAsync(id));
    }

    /// <summary>Regression test for #14: a HEAD response with no Content-Length used to throw
    /// (an unobserved-task-exception crash, #7) instead of falling back to a single,
    /// non-resumable stream. TotalBytes/the chunk's end byte should start unknown (0 / -1, see
    /// <see cref="DownloadHandle.FinalizeUnknownSizeDownload"/>) and be backfilled with the real
    /// size once the download finishes.</summary>
    [Fact]
    public async Task CompletedDownload_RecordsFinishTimeConnectionsAndActiveTime()
    {
        var payload = CreatePayload(64 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var destination = Path.Combine(_tempDirectory, "finish-time.bin");
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(server.Uri, destination);
        Assert.True(added.Success);
        await added.Handle!.Completion;
        await Task.Delay(300); // the terminal DB write runs from a Completion continuation

        var record = (await manager.GetDownloadAsync(added.Id!.Value))!;
        Assert.Equal(DownloadState.Completed, record.State);
        Assert.NotNull(record.StartedAtUtc);
        Assert.NotNull(record.CompletedAtUtc);
        Assert.Equal(added.Handle.Chunks.Count, record.ConnectionCount);
        Assert.True(record.Took > TimeSpan.Zero);
        Assert.NotNull(record.AverageSpeedBytesPerSecond);
    }

    [Fact]
    public async Task AddDownloadAsync_NoContentLength_FallsBackToSingleChunkAndBackfillsSizeOnCompletion()
    {
        var payload = CreatePayload(256 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false, omitContentLength: true);
        var destination = Path.Combine(_tempDirectory, "unknown-size.bin");
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(server.Uri, destination);
        Assert.True(added.Success);
        var handle = added.Handle!;

        // Wait until the GET response headers have gone out - by then HEAD has definitely
        // completed (chunks initialized) and the body write is only just starting, so the
        // still-unknown state below is guaranteed rather than racing HEAD's own completion.
        await server.GetHeadersSent;

        // TotalBytes and the chunk's end byte are still unknown while the HEAD response carried
        // no size - this is the "???" state the UI shows.
        Assert.Equal(0, handle.TotalBytes);
        var chunk = Assert.Single(handle.Chunks);
        Assert.True(chunk.EndByte < chunk.StartByte);

        await handle.Completion;

        Assert.Equal(DownloadState.Completed, handle.State);
        Assert.Equal(payload.Length, handle.TotalBytes);
        var finishedChunk = Assert.Single(handle.Chunks);
        Assert.Equal(0, finishedChunk.StartByte);
        Assert.Equal(payload.Length - 1, finishedChunk.EndByte);
        Assert.Equal(payload.Length, handle.BytesDownloaded);

        Assert.True(File.Exists(destination));
        Assert.Equal(payload, await File.ReadAllBytesAsync(destination));
        Assert.False(File.Exists(destination + ".avadm"));

        // SyncToRepository's terminal-state DB write fires from a Completion continuation rather
        // than being awaited by AddDownloadAsync - give it a moment to land, same as
        // FailedDownload_AutoRetries_UpToConfiguredLimitThenStops below.
        await Task.Delay(200);
        var record = await manager.GetDownloadAsync(added.Id!.Value);
        Assert.NotNull(record);
        Assert.Equal(payload.Length, record!.TotalBytes);
    }

    /// <summary>Regression test for the inactivity-vs-attempt-duration timeout fix: a transfer
    /// that keeps making progress must never be retried just for taking longer overall than
    /// <see cref="DownloadSettings.DefaultInactivityTimeout"/> - only real silence should count.
    /// LocalHttpServer drips the payload in 8 KB chunks with a fixed 10ms gap between them
    /// (regardless of holdBody), so a big enough payload takes comfortably longer in total than
    /// the timeout configured here while no single gap does. Before the fix, this download (which
    /// - like every LocalHttpServer response - has no Accept-Ranges, so it runs through the
    /// non-resumable whole-file path) would have restarted from byte 0 on every timeout and never
    /// finished.</summary>
    [Fact]
    public async Task Download_SlowButSteadyTransfer_CompletesInOneAttemptDespitePassingInactivityTimeout()
    {
        var payload = CreatePayload(300 * 1024); // ~38 x 8KB writes x 10ms gap =~ 380ms total
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var destination = Path.Combine(_tempDirectory, "slow-steady.bin");
        using var client = CreateHttpClient();
        var manager = new DownloadManager(client, new DownloadSettings
        {
            RepositoryPath = DatabasePath,
            DefaultDownloadDirectory = _tempDirectory,
            DefaultMaxRetryAttempts = 1,
            DefaultRetryBaseDelay = TimeSpan.Zero,
            // Shorter than the ~380ms total transfer time, but far longer than the ~10ms gap
            // between any two writes - a flat attempt-duration timeout of this length would have
            // fired partway through; a stall/inactivity timeout should not.
            DefaultInactivityTimeout = TimeSpan.FromMilliseconds(150),
        });

        var added = await manager.AddDownloadAsync(server.Uri, destination);
        Assert.True(added.Success);
        var handle = added.Handle!;

        var start = DateTime.UtcNow;
        await handle.Completion;
        var elapsed = DateTime.UtcNow - start;

        Assert.Equal(DownloadState.Completed, handle.State);
        Assert.True(elapsed > TimeSpan.FromMilliseconds(150),
            $"Expected the transfer to genuinely take longer than the inactivity timeout, took {elapsed}.");
        Assert.Equal(payload, await File.ReadAllBytesAsync(destination));

        // 1 HEAD + 1 GET - a retry (from an inactivity timeout misfiring) would show up as a
        // second GET connection.
        Assert.Equal(2, server.ConnectionCount);
    }

    [Fact]
    public async Task FailedDownload_AutoRetries_UpToConfiguredLimitThenStops()
    {
        var handler = new AlwaysFailingHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var manager = new DownloadManager(client, new DownloadSettings
        {
            RepositoryPath = DatabasePath,
            DefaultDownloadDirectory = _tempDirectory,
            DefaultMaxRetryAttempts = 1,
            DefaultAutoRetryAttempts = 3,
            DefaultAutoRetryBaseDelay = TimeSpan.Zero,
        });

        var destination = Path.Combine(_tempDirectory, "always-fails.bin");
        var added = await manager.AddDownloadAsync(new Uri("http://127.0.0.1/always-fails.bin"), destination);
        Assert.True(added.Success);
        var id = added.Id!.Value;

        // Each attempt fails on the HEAD request with no delay, so the initial attempt plus all
        // automatic retries settle almost immediately; poll rather than sleep a fixed amount.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (handler.RequestCount < 4 && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        // Give a wrongly-unbounded retry loop a chance to prove itself before asserting it stopped.
        await Task.Delay(200);

        Assert.Equal(4, handler.RequestCount); // 1 initial attempt + 3 automatic retries.
        var record = await manager.GetDownloadAsync(id);
        Assert.Equal(DownloadState.Failed, record!.State);
    }

    [Fact]
    public async Task ResumeDownloadAsync_ManualCall_ResetsAutoRetryCounter()
    {
        var handler = new AlwaysFailingHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var manager = new DownloadManager(client, new DownloadSettings
        {
            RepositoryPath = DatabasePath,
            DefaultDownloadDirectory = _tempDirectory,
            DefaultMaxRetryAttempts = 1,
            DefaultAutoRetryAttempts = 1,
            DefaultAutoRetryBaseDelay = TimeSpan.Zero,
        });

        var destination = Path.Combine(_tempDirectory, "always-fails-2.bin");
        var added = await manager.AddDownloadAsync(new Uri("http://127.0.0.1/always-fails-2.bin"), destination);
        Assert.True(added.Success);
        var id = added.Id!.Value;

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (handler.RequestCount < 2 && DateTime.UtcNow < deadline) // 1 initial + 1 auto-retry.
            await Task.Delay(25);
        await Task.Delay(200);
        Assert.Equal(2, handler.RequestCount);

        // Auto-retry budget (1) is now exhausted; a manual resume must still work and restart it.
        var resumed = await manager.ResumeDownloadAsync(id);
        Assert.True(resumed.Success);

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (handler.RequestCount < 4 && DateTime.UtcNow < deadline) // +1 manual + 1 more auto-retry.
            await Task.Delay(25);
        await Task.Delay(200);

        Assert.Equal(4, handler.RequestCount);
    }

    [Fact]
    public async Task AddDownloadAsync_AtConcurrencyLimit_QueuesInsteadOfStarting()
    {
        var payload = CreatePayload(64 * 1024);
        await using var server1 = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var server2 = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var first = await manager.AddDownloadAsync(server1.Uri, Path.Combine(_tempDirectory, "first.bin"));
        Assert.True(first.Success);
        Assert.NotNull(first.Handle);
        await server1.GetHeadersSent; // confirm it's genuinely occupying the one slot

        var second = await manager.AddDownloadAsync(server2.Uri, Path.Combine(_tempDirectory, "second.bin"));
        Assert.True(second.Success);
        Assert.Null(second.Handle);
        Assert.Null(manager.GetActiveHandle(second.Id!.Value));

        var record = await manager.GetDownloadAsync(second.Id!.Value);
        Assert.Equal(DownloadState.Queued, record!.State);
    }

    [Fact]
    public async Task QueuedDownload_StartsAutomatically_WhenRunningDownloadCompletes()
    {
        // Large enough that the drip (8 KB per 10ms, see LocalHttpServer) leaves a comfortable
        // window to add and assert the second download before the first finishes on its own.
        var slowPayload = CreatePayload(400 * 1024);
        var fastPayload = CreatePayload(4 * 1024);
        await using var server1 = await LocalHttpServer.StartAsync(slowPayload, holdBody: false);
        await using var server2 = await LocalHttpServer.StartAsync(fastPayload, holdBody: false);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var first = await manager.AddDownloadAsync(server1.Uri, Path.Combine(_tempDirectory, "first.bin"));
        await server1.GetHeadersSent;

        var second = await manager.AddDownloadAsync(server2.Uri, Path.Combine(_tempDirectory, "second.bin"));
        Assert.Null(second.Handle);

        await first.Handle!.Completion;
        Assert.Equal(DownloadState.Completed, first.Handle.State);

        // Poll durable repository state, not the transient _activeHandles entry: second's payload
        // is tiny enough that it can start and finish (removing itself from _activeHandles again)
        // between two polls, so a handle-presence check can race straight past it.
        var record = await PollUntilStateAsync(manager, second.Id!.Value, DownloadState.Completed);
        Assert.Equal(DownloadState.Completed, record.State);
        Assert.True(File.Exists(Path.Combine(_tempDirectory, "second.bin")));
    }

    [Fact]
    public async Task PausingRunningDownload_FreesSlot_ForQueuedDownloadToStart()
    {
        var heldPayload = CreatePayload(64 * 1024);
        var fastPayload = CreatePayload(4 * 1024);
        await using var server1 = await LocalHttpServer.StartAsync(heldPayload, holdBody: true);
        await using var server2 = await LocalHttpServer.StartAsync(fastPayload, holdBody: false);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var first = await manager.AddDownloadAsync(server1.Uri, Path.Combine(_tempDirectory, "first.bin"));
        await server1.GetHeadersSent;

        var second = await manager.AddDownloadAsync(server2.Uri, Path.Combine(_tempDirectory, "second.bin"));
        Assert.Null(second.Handle);

        first.Handle!.Pause();

        var record = await PollUntilStateAsync(manager, second.Id!.Value, DownloadState.Completed);
        Assert.Equal(DownloadState.Completed, record.State);
        Assert.True(File.Exists(Path.Combine(_tempDirectory, "second.bin")));

        // Clean up the still-paused, held-open first download rather than leaving it dangling.
        var cleanup = await manager.CancelDownloadAsync(first.Id!.Value);
        Assert.True(cleanup.Success);
    }

    /// <summary>Regression test for a bug found in manual UI testing of #25: pausing A frees its
    /// slot, B is added and takes it, then the user resumes A from the UI - which used to call
    /// DownloadHandle.Resume() directly on A's still-live (merely paused) handle, bypassing
    /// DownloadManager's admission check entirely and leaving both A and B running at once over a
    /// concurrency limit of 1. DownloadRowViewModel.Resume() no longer has that direct-resume fast
    /// path - every resume, paused or not, now goes through DownloadManager.ResumeDownloadAsync,
    /// which is admission-gated exactly like a fresh add.</summary>
    [Fact]
    public async Task ResumeDownloadAsync_PausedHandleWhoseSlotWasTakenByAnother_QueuesInsteadOfRunningBoth()
    {
        var payload = CreatePayload(64 * 1024);
        await using var serverA = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverB = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var a = await manager.AddDownloadAsync(serverA.Uri, Path.Combine(_tempDirectory, "a.bin"));
        await serverA.GetHeadersSent;
        a.Handle!.Pause();

        var b = await manager.AddDownloadAsync(serverB.Uri, Path.Combine(_tempDirectory, "b.bin"));
        Assert.NotNull(b.Handle); // admitted immediately - A's pause freed the only slot
        await serverB.GetHeadersSent;

        var resumed = await manager.ResumeDownloadAsync(a.Id!.Value);

        Assert.True(resumed.Success);
        Assert.Null(resumed.Handle); // queued, not resumed - the slot is still taken by B
        Assert.Null(manager.GetActiveHandle(a.Id!.Value));
        Assert.NotNull(manager.GetActiveHandle(b.Id!.Value)); // B is unaffected, still the only one running

        var recordA = await manager.GetDownloadAsync(a.Id!.Value);
        Assert.Equal(DownloadState.Queued, recordA!.State);

        var cleanupA = await manager.CancelDownloadAsync(a.Id!.Value);
        Assert.True(cleanupA.Success);
        var cleanupB = await manager.CancelDownloadAsync(b.Id!.Value);
        Assert.True(cleanupB.Success);
    }

    [Fact]
    public async Task EnforceConcurrencyLimitAsync_LimitLoweredBelowRunningCount_PausesExcess()
    {
        var payload = CreatePayload(64 * 1024);
        await using var serverA = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverB = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var settings = new DownloadSettings
        {
            RepositoryPath = DatabasePath,
            DefaultDownloadDirectory = _tempDirectory,
            DefaultMaxRetryAttempts = 1,
            DefaultRetryBaseDelay = TimeSpan.Zero,
            DefaultInactivityTimeout = TimeSpan.FromSeconds(5),
            DefaultMaxConcurrentDownloads = 2,
        };
        var manager = new DownloadManager(client, settings);

        var a = await manager.AddDownloadAsync(serverA.Uri, Path.Combine(_tempDirectory, "a.bin"));
        var b = await manager.AddDownloadAsync(serverB.Uri, Path.Combine(_tempDirectory, "b.bin"));
        Assert.NotNull(a.Handle);
        Assert.NotNull(b.Handle);
        await serverA.GetHeadersSent;
        await serverB.GetHeadersSent;

        settings.DefaultMaxConcurrentDownloads = 1;
        await manager.EnforceConcurrencyLimitAsync();

        // B has the higher QueueOrder (added after A), so it's the one bumped first - re-queued
        // (not merely paused), so it picks back up on its own once room exists again rather than
        // needing a manual resume.
        Assert.NotNull(manager.GetActiveHandle(a.Id!.Value));
        Assert.Equal(DownloadState.Running, manager.GetActiveHandle(a.Id!.Value)!.State);
        Assert.Null(manager.GetActiveHandle(b.Id!.Value));

        var bRecord = await manager.GetDownloadAsync(b.Id!.Value);
        Assert.Equal(DownloadState.Queued, bRecord!.State);

        var cleanupA = await manager.CancelDownloadAsync(a.Id!.Value);
        Assert.True(cleanupA.Success);
        var cleanupB = await manager.CancelDownloadAsync(b.Id!.Value);
        Assert.True(cleanupB.Success);
    }

    /// <summary>Regression test for a data-corruption bug found in manual testing of #25: two
    /// live handles ending up registered for the same download id, both writing the same .avadm
    /// file, eventually leaving the record marked Completed while its actual bytes on disk were
    /// incomplete/corrupted (and un-resumable, since a Completed record can't be resumed).
    /// AdmitQueuedDownloadsAsync used to trust the repository's Queued/not-Queued state blindly;
    /// it now skips any record that already has a live handle in _activeHandles regardless of
    /// what the (necessarily lagging) repository currently says - see TryStartHandleAsync's doc
    /// comment for the exact timing race this simulates directly instead of trying to induce.</summary>
    [Fact]
    public async Task AdmitQueuedDownloadsAsync_RecordAlreadyHasLiveHandle_DoesNotStartASecondOne()
    {
        var payload = CreatePayload(64 * 1024);
        await using var serverA = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverB = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 2);

        var a = await manager.AddDownloadAsync(serverA.Uri, Path.Combine(_tempDirectory, "a.bin"));
        var b = await manager.AddDownloadAsync(serverB.Uri, Path.Combine(_tempDirectory, "b.bin"));
        Assert.NotNull(a.Handle);
        Assert.NotNull(b.Handle);
        await serverA.GetHeadersSent;
        await serverB.GetHeadersSent;

        b.Handle!.Pause(); // frees B's slot in RunningHandleCount, but its live handle still exists

        // Simulate the repository still (or again) saying Queued for a download that already has
        // a live handle - exactly the state TryStartHandleAsync's widened lock now prevents from
        // being observed mid-registration, reproduced directly here instead of via timing.
        var repository = new DownloadRepository(DatabasePath);
        await repository.UpdateStateAsync(b.Id!.Value, DownloadState.Queued);

        await manager.AdmitQueuedDownloadsAsync();

        Assert.Same(b.Handle, manager.GetActiveHandle(b.Id!.Value)); // no duplicate handle started
        Assert.Equal(DownloadState.Paused, manager.GetActiveHandle(b.Id!.Value)!.State); // untouched

        var cleanupA = await manager.CancelDownloadAsync(a.Id!.Value);
        Assert.True(cleanupA.Success);
        var cleanupB = await manager.CancelDownloadAsync(b.Id!.Value);
        Assert.True(cleanupB.Success);
    }

    /// <summary>Stress-test regression for a second bug found in manual testing of #25: resuming
    /// a paused download cancels its stale handle internally before persisting the new state, and
    /// that stale handle's own "I'm Cancelled" write (from its independent finalization
    /// continuation) could previously land *after* the new state was written, silently reverting
    /// it - observed as a download the user never cancelled ending up stuck Cancelled after
    /// repeated pause/resume cycling. DownloadManager now awaits the stale handle's full
    /// finalization (not just its Completion task) before writing anything new for that id.</summary>
    [Fact]
    public async Task RepeatedPauseAndResumeCycling_NeverLeavesADownloadIncorrectlyCancelled()
    {
        var payload = CreatePayload(64 * 1024);
        await using var serverA = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverB = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var a = await manager.AddDownloadAsync(serverA.Uri, Path.Combine(_tempDirectory, "a.bin"));
        await serverA.GetHeadersSent;

        var b = await manager.AddDownloadAsync(serverB.Uri, Path.Combine(_tempDirectory, "b.bin"));
        Assert.Null(b.Handle); // queued - A holds the only slot

        for (var i = 0; i < 15; i++)
        {
            var aHandle = manager.GetActiveHandle(a.Id!.Value);
            var bHandle = manager.GetActiveHandle(b.Id!.Value);

            if (aHandle is { State: DownloadState.Running })
            {
                aHandle.Pause();
                Assert.True((await manager.ResumeDownloadAsync(b.Id!.Value)).Success);
            }
            else if (bHandle is { State: DownloadState.Running })
            {
                bHandle.Pause();
                Assert.True((await manager.ResumeDownloadAsync(a.Id!.Value)).Success);
            }

            await Task.Delay(20); // let the admission/finalization chain settle before checking

            var recordA = await manager.GetDownloadAsync(a.Id!.Value);
            var recordB = await manager.GetDownloadAsync(b.Id!.Value);
            Assert.NotEqual(DownloadState.Cancelled, recordA!.State);
            Assert.NotEqual(DownloadState.Cancelled, recordB!.State);
        }

        var cleanupA = await manager.CancelDownloadAsync(a.Id!.Value);
        Assert.True(cleanupA.Success);
        var cleanupB = await manager.CancelDownloadAsync(b.Id!.Value);
        Assert.True(cleanupB.Success);
    }

    [Fact]
    public async Task PauseQueuedDownloadAsync_HeldBackDownloadIsSkippedUntilResumed()
    {
        var payload = CreatePayload(64 * 1024);
        await using var serverA = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverB = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var a = await manager.AddDownloadAsync(serverA.Uri, Path.Combine(_tempDirectory, "a.bin"));
        await serverA.GetHeadersSent;

        var b = await manager.AddDownloadAsync(serverB.Uri, Path.Combine(_tempDirectory, "b.bin"));
        Assert.Null(b.Handle); // queued behind A

        var paused = await manager.PauseQueuedDownloadAsync(b.Id!.Value);
        Assert.True(paused);
        var recordB = await manager.GetDownloadAsync(b.Id!.Value);
        Assert.Equal(DownloadState.QueuedPaused, recordB!.State);

        // Free A's slot - B must be skipped (stays QueuedPaused, no handle) since it was held back.
        var cancelledA = await manager.CancelDownloadAsync(a.Id!.Value);
        Assert.True(cancelledA.Success);
        await Task.Delay(100); // give any admission pass a chance to (wrongly) pick B up anyway
        Assert.Null(manager.GetActiveHandle(b.Id!.Value));
        recordB = await manager.GetDownloadAsync(b.Id!.Value);
        Assert.Equal(DownloadState.QueuedPaused, recordB!.State);

        // Resuming flips it back to Queued and it gets admitted now that the slot is free.
        var resumedB = await manager.ResumeDownloadAsync(b.Id!.Value);
        Assert.True(resumedB.Success);
        Assert.NotNull(resumedB.Handle);

        var cleanupB = await manager.CancelDownloadAsync(b.Id!.Value);
        Assert.True(cleanupB.Success);
    }

    [Fact]
    public async Task PauseQueuedDownloadAsync_NonQueuedRow_IsANoOp()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        var added = await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "running.bin"));
        Assert.NotNull(added.Handle); // starts immediately - not Queued

        var paused = await manager.PauseQueuedDownloadAsync(added.Id!.Value);
        Assert.False(paused);
    }

    [Fact]
    public async Task ScheduleDownloadAsync_CreatesARunOnceQueueAndHoldsTheDownloadUntilItsTime()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);

        var result = await manager.ScheduleDownloadAsync(
            server.Uri, Path.Combine(_tempDirectory, "later.bin"), clock.GetUtcNow().UtcDateTime.AddHours(1));

        Assert.True(result.Success);
        Assert.Null(result.Handle);
        var record = (await manager.GetDownloadAsync(result.Id!.Value))!;
        Assert.Equal(DownloadState.Queued, record.State);
        var queue = (await manager.GetQueuesAsync()).Single(q => q.Id == record.QueueId);
        Assert.Equal("Scheduled: later.bin", queue.Name);
        Assert.Equal(new DateOnly(2026, 9, 30), queue.RunOnceDate);
        Assert.Equal(new TimeOnly(1, 0), queue.StartTime);

        await manager.EvaluateSchedulesAsync();
        Assert.Null(manager.GetActiveHandle(result.Id!.Value));

        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, result.Id!.Value, DownloadState.Completed);
    }

    [Fact]
    public async Task ScheduleDownloadAsync_ATimeAlreadyPast_StartsStraightAway()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var clock = ClockAt("2026-09-30T12:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);

        var result = await manager.ScheduleDownloadAsync(
            server.Uri, Path.Combine(_tempDirectory, "late.bin"), clock.GetUtcNow().UtcDateTime.AddDays(-2));

        Assert.True(result.Success);
        await PollUntilStateAsync(manager, result.Id!.Value, DownloadState.Completed);
    }

    [Fact]
    public async Task ScheduleDownloadAsync_Conflict_LeavesNoQueueBehind()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var path = Path.Combine(_tempDirectory, "dup.bin");
        var first = await manager.AddDownloadAsync(server.Uri, path);
        await PollUntilStateAsync(manager, first.Id!.Value, DownloadState.Completed);

        var result = await manager.ScheduleDownloadAsync(server.Uri, path, clock.GetUtcNow().UtcDateTime.AddHours(1));

        Assert.False(result.Success);
        Assert.NotNull(result.Conflict);
        Assert.Single(await manager.GetQueuesAsync()); // just Main
    }

    [Fact]
    public async Task ScheduleDownloadsAsync_PutsEveryDownloadInOneRunOnceQueue()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);

        var results = await manager.ScheduleDownloadsAsync(
            [
                new ScheduledDownload(server.Uri, Path.Combine(_tempDirectory, "a.bin")),
                new ScheduledDownload(server.Uri, Path.Combine(_tempDirectory, "b.bin")),
                new ScheduledDownload(server.Uri, Path.Combine(_tempDirectory, "c.bin")),
            ],
            clock.GetUtcNow().UtcDateTime.AddHours(1));

        Assert.All(results, r => Assert.True(r.Success));
        var queueIds = new HashSet<Guid>();
        foreach (var r in results)
            queueIds.Add((await manager.GetDownloadAsync(r.Id!.Value))!.QueueId);
        var queue = (await manager.GetQueuesAsync()).Single(q => q.Id == Assert.Single(queueIds));
        Assert.Equal("Scheduled: a.bin + 2 more", queue.Name);
        Assert.Equal(2, (await manager.GetQueuesAsync()).Count); // Main + the one-time queue

        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        foreach (var r in results)
            await PollUntilStateAsync(manager, r.Id!.Value, DownloadState.Completed);
    }

    [Fact]
    public async Task ScheduleDownloadsAsync_OneConflict_DoesNotStopTheOthers_AndNoneAddedLeavesNoQueue()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var dup = Path.Combine(_tempDirectory, "dup.bin");
        var first = await manager.AddDownloadAsync(server.Uri, dup);
        await PollUntilStateAsync(manager, first.Id!.Value, DownloadState.Completed);
        var due = clock.GetUtcNow().UtcDateTime.AddHours(1);

        var mixed = await manager.ScheduleDownloadsAsync(
            [new ScheduledDownload(server.Uri, dup), new ScheduledDownload(server.Uri, Path.Combine(_tempDirectory, "new.bin"))], due);
        Assert.False(mixed[0].Success);
        Assert.True(mixed[1].Success);

        var none = await manager.ScheduleDownloadsAsync([new ScheduledDownload(server.Uri, dup)], due);
        Assert.False(none[0].Success);
        Assert.Equal(2, (await manager.GetQueuesAsync()).Count); // Main + the queue of "new.bin"
    }

    [Fact]
    public async Task RunOnceQueue_IsRemovedAfterItsRun_AndFinishedDownloadsMoveToMain()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var result = await manager.ScheduleDownloadAsync(
            server.Uri, Path.Combine(_tempDirectory, "once.bin"), clock.GetUtcNow().UtcDateTime.AddHours(1));
        var queueId = (await manager.GetDownloadAsync(result.Id!.Value))!.QueueId;

        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, result.Id!.Value, DownloadState.Completed);
        await WaitForNoHandleAsync(manager, result.Id!.Value);
        await manager.EvaluateSchedulesAsync();

        Assert.DoesNotContain(await manager.GetQueuesAsync(), q => q.Id == queueId);
        Assert.Equal(QueueRecord.MainQueueId, (await manager.GetDownloadAsync(result.Id!.Value))!.QueueId);
    }

    [Fact]
    public async Task RunOnceQueue_WithAnUnfinishedDownloadAfterItsWindow_StaysClosed()
    {
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await manager.CreateQueueAsync("Once");
        await manager.UpdateQueueAsync(queue with
        {
            RunOnceDate = new DateOnly(2026, 9, 30), StartTime = new TimeOnly(1, 0), StopTime = new TimeOnly(2, 0),
        });
        clock.Advance(TimeSpan.FromMinutes(90)); // 01:30, inside the window

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.NotNull(a.Handle);

        clock.Advance(TimeSpan.FromMinutes(30)); // 02:00, window over
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, a.Id!.Value, DownloadState.Queued);
        await manager.EvaluateSchedulesAsync();

        Assert.Contains(await manager.GetQueuesAsync(), q => q.Id == queue.Id);
        Assert.Null(manager.GetActiveHandle(a.Id!.Value));

        clock.Advance(TimeSpan.FromDays(1)); // never reopens
        await manager.EvaluateSchedulesAsync();
        Assert.Null(manager.GetActiveHandle(a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task UpdateQueue_RejectsRunOnceWithoutStartOrCombinedWithRepeatDays()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Once");
        var date = new DateOnly(2026, 12, 24);

        await Assert.ThrowsAsync<ArgumentException>(() => manager.UpdateQueueAsync(queue with { RunOnceDate = date }));
        await Assert.ThrowsAsync<ArgumentException>(() => manager.UpdateQueueAsync(queue with
        {
            RunOnceDate = date, StartTime = new TimeOnly(1, 0), Days = QueueDays.Weekdays,
        }));
    }

    [Fact]
    public async Task MoveQueuedDownloadUpAsync_ChangesAdmissionOrder()
    {
        var payload = CreatePayload(64 * 1024);
        // B and C hold their bodies open once admitted, so whichever one wins the single slot
        // stays observably Running rather than racing straight through to completion - the same
        // reason the queuedCount/QueuedDownload_StartsAutomatically tests poll repository state
        // instead of a live handle.
        await using var occupying = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverB = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var serverC = await LocalHttpServer.StartAsync(payload, holdBody: true);
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var occupant = await manager.AddDownloadAsync(occupying.Uri, Path.Combine(_tempDirectory, "occupant.bin"));
        await occupying.GetHeadersSent;

        var queuedB = await manager.AddDownloadAsync(serverB.Uri, Path.Combine(_tempDirectory, "b.bin"));
        var queuedC = await manager.AddDownloadAsync(serverC.Uri, Path.Combine(_tempDirectory, "c.bin"));
        Assert.Null(queuedB.Handle);
        Assert.Null(queuedC.Handle);

        // C was added after B, so it starts behind B by default - move it to the front.
        var moved = await manager.MoveQueuedDownloadUpAsync(queuedC.Id!.Value);
        Assert.True(moved);

        var cancelled = await manager.CancelDownloadAsync(occupant.Id!.Value);
        Assert.True(cancelled.Success);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (manager.GetActiveHandle(queuedC.Id!.Value) is null && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        Assert.NotNull(manager.GetActiveHandle(queuedC.Id!.Value));
        Assert.Null(manager.GetActiveHandle(queuedB.Id!.Value));

        var cleanupC = await manager.CancelDownloadAsync(queuedC.Id!.Value);
        Assert.True(cleanupC.Success);
    }

    [Fact]
    public async Task ResumeAllInterruptedAsync_AdmitsOnlyUpToTheConcurrencyLimit()
    {
        var payload = CreatePayload(64 * 1024);
        await using var server1 = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var server2 = await LocalHttpServer.StartAsync(payload, holdBody: true);
        await using var server3 = await LocalHttpServer.StartAsync(payload, holdBody: true);

        // Seed three rows as if left "Running" by a previous process - no live handle exists for
        // any of them yet, matching what the UI shows as "Interrupted".
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id1, server1.Uri.AbsoluteUri, Path.Combine(_tempDirectory, "r1.bin"), DownloadState.Running, 1);
        await repository.InsertAsync(id2, server2.Uri.AbsoluteUri, Path.Combine(_tempDirectory, "r2.bin"), DownloadState.Running, 1);
        await repository.InsertAsync(id3, server3.Uri.AbsoluteUri, Path.Combine(_tempDirectory, "r3.bin"), DownloadState.Running, 1);

        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 2);

        await manager.ResumeAllInterruptedAsync();

        var handles = new[] { id1, id2, id3 }.Select(manager.GetActiveHandle).ToList();
        Assert.Equal(2, handles.Count(h => h is not null));
        Assert.Equal(1, handles.Count(h => h is null));
    }

    [Fact]
    public async Task AutoResumeDownloadsOnStartup_True_ResumesInterruptedRowOnFirstUse()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var id = Guid.NewGuid();
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id, server.Uri.AbsoluteUri, Path.Combine(_tempDirectory, "startup.bin"), DownloadState.Running, 1);

        using var client = CreateHttpClient();
        var manager = CreateManager(client, autoResumeDownloadsOnStartup: true);

        // Any call is enough to trigger EnsureInitializedAsync's one-time startup rehydration.
        await manager.GetAllDownloadsAsync();

        var record = await PollUntilStateAsync(manager, id, DownloadState.Completed);
        Assert.Equal(DownloadState.Completed, record.State);
        Assert.True(File.Exists(Path.Combine(_tempDirectory, "startup.bin")));
    }

    [Fact]
    public async Task AutoResumeDownloadsOnStartup_False_LeavesInterruptedRowUntouched()
    {
        var payload = CreatePayload(4 * 1024);
        await using var server = await LocalHttpServer.StartAsync(payload, holdBody: false);
        var id = Guid.NewGuid();
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id, server.Uri.AbsoluteUri, Path.Combine(_tempDirectory, "no-startup.bin"), DownloadState.Running, 1);

        using var client = CreateHttpClient();
        var manager = CreateManager(client); // AutoResumeDownloadsOnStartup defaults to false

        await manager.GetAllDownloadsAsync();
        await Task.Delay(200); // give a wrongly-auto-resuming implementation a chance to prove itself

        Assert.Null(manager.GetActiveHandle(id));
        var record = await manager.GetDownloadAsync(id);
        Assert.Equal(DownloadState.Running, record!.State); // untouched, not flipped to Queued either
    }

    // ---- Named queues (B2 of #44): per-queue caps, global cap, moves, start now ----

    private async Task<(AddDownloadResult Result, LocalHttpServer Server)> AddHeldAsync(
        DownloadManager manager, string name, Guid? queueId = null, bool startNow = false)
    {
        var server = await LocalHttpServer.StartAsync(CreatePayload(64 * 1024), holdBody: true);
        var result = await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, name), queueId: queueId, startNow: startNow);
        return (result, server);
    }

    private static async Task<bool> WaitForHandleAsync(DownloadManager manager, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (manager.GetActiveHandle(id) is null && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        return manager.GetActiveHandle(id) is not null;
    }

    [Fact]
    public async Task QueueCap_LimitsOnlyThatQueue()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night", maxConcurrent: 1);

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        var (b, sb) = await AddHeldAsync(manager, "b.bin", queue.Id);
        var (c, sc) = await AddHeldAsync(manager, "c.bin");
        await using var _a = sa; await using var _b = sb; await using var _c = sc;

        Assert.NotNull(a.Handle);
        Assert.Null(b.Handle);
        Assert.Equal(DownloadState.Queued, (await manager.GetDownloadAsync(b.Id!.Value))!.State);
        Assert.NotNull(c.Handle); // Main has no cap of its own

        foreach (var r in new[] { a, b, c })
            await manager.CancelDownloadAsync(r.Id!.Value);
    }

    [Fact]
    public async Task GlobalCap_AppliesAcrossQueues()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);
        var queue = await manager.CreateQueueAsync("Night");

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        var (b, sb) = await AddHeldAsync(manager, "b.bin");
        await using var _a = sa; await using var _b = sb;

        Assert.NotNull(a.Handle);
        Assert.Null(b.Handle);

        await manager.CancelDownloadAsync(a.Id!.Value);
        Assert.True(await WaitForHandleAsync(manager, b.Id!.Value));
        await manager.CancelDownloadAsync(b.Id!.Value);
    }

    [Fact]
    public async Task DisabledQueue_HoldsDownloadsUntilReEnabled()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        await manager.UpdateQueueAsync(queue with { Enabled = false });

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.Null(a.Handle);
        Assert.Equal(DownloadState.Queued, (await manager.GetDownloadAsync(a.Id!.Value))!.State);

        await manager.UpdateQueueAsync(queue with { Enabled = true });

        Assert.True(await WaitForHandleAsync(manager, a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task MoveToQueue_WaitingDownload_StartsWhenNewQueueHasRoom()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night", maxConcurrent: 1);

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        var (b, sb) = await AddHeldAsync(manager, "b.bin", queue.Id);
        await using var _a = sa; await using var _b = sb;
        Assert.Null(b.Handle);

        Assert.True(await manager.MoveToQueueAsync(b.Id!.Value, QueueRecord.MainQueueId));

        Assert.Equal(QueueRecord.MainQueueId, (await manager.GetDownloadAsync(b.Id!.Value))!.QueueId);
        Assert.True(await WaitForHandleAsync(manager, b.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
        await manager.CancelDownloadAsync(b.Id!.Value);
    }

    [Fact]
    public async Task MoveToQueue_UnknownDownloadOrQueue_ReturnsFalse()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var (a, sa) = await AddHeldAsync(manager, "a.bin");
        await using var _a = sa;

        Assert.False(await manager.MoveToQueueAsync(Guid.NewGuid(), QueueRecord.MainQueueId));
        Assert.False(await manager.MoveToQueueAsync(a.Id!.Value, Guid.NewGuid()));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task UpdateQueue_LoweredCap_RequeuesTheNewestRunningDownload()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night", maxConcurrent: 2);

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        var (b, sb) = await AddHeldAsync(manager, "b.bin", queue.Id);
        await using var _a = sa; await using var _b = sb;
        Assert.NotNull(a.Handle);
        Assert.NotNull(b.Handle);

        await manager.UpdateQueueAsync(queue with { MaxConcurrent = 1 });

        var requeued = await PollUntilStateAsync(manager, b.Id!.Value, DownloadState.Queued);
        Assert.Equal(DownloadState.Queued, requeued.State);
        Assert.Equal(DownloadState.Running, (await manager.GetDownloadAsync(a.Id!.Value))!.State);

        await manager.CancelDownloadAsync(a.Id!.Value);
        await manager.CancelDownloadAsync(b.Id!.Value);
    }

    [Fact]
    public async Task StartNow_QueuedRow_IgnoresItsQueueCap()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night", maxConcurrent: 1);

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        var (b, sb) = await AddHeldAsync(manager, "b.bin", queue.Id);
        await using var _a = sa; await using var _b = sb;
        Assert.Null(b.Handle);

        Assert.True(await manager.StartNowAsync(b.Id!.Value));

        Assert.True(await WaitForHandleAsync(manager, b.Id!.Value));
        Assert.NotNull(manager.GetActiveHandle(a.Id!.Value));

        // A later cap change must not bump the download the user explicitly started.
        await manager.UpdateQueueAsync(queue with { MaxConcurrent = 1 });
        await Task.Delay(200);
        Assert.NotNull(manager.GetActiveHandle(b.Id!.Value));

        await manager.CancelDownloadAsync(a.Id!.Value);
        await manager.CancelDownloadAsync(b.Id!.Value);
    }

    [Fact]
    public async Task StartNow_GlobalCapFull_MakesTheRowNextInLine()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);

        var (a, sa) = await AddHeldAsync(manager, "a.bin");
        var (b, sb) = await AddHeldAsync(manager, "b.bin");
        var (c, sc) = await AddHeldAsync(manager, "c.bin");
        await using var _a = sa; await using var _b = sb; await using var _c = sc;

        Assert.True(await manager.StartNowAsync(c.Id!.Value));
        Assert.Null(manager.GetActiveHandle(c.Id!.Value)); // the global cap still holds

        await manager.CancelDownloadAsync(a.Id!.Value);

        Assert.True(await WaitForHandleAsync(manager, c.Id!.Value));
        Assert.Null(manager.GetActiveHandle(b.Id!.Value)); // b was ahead of c, but c was started now
        await manager.CancelDownloadAsync(c.Id!.Value);
        await manager.CancelDownloadAsync(b.Id!.Value);
    }

    [Fact]
    public async Task StartNow_NotWaiting_ReturnsFalse_AndUnknownReturnsFalse()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var (a, sa) = await AddHeldAsync(manager, "a.bin");
        await using var _a = sa;

        Assert.True(await manager.StartNowAsync(a.Id!.Value)); // already running
        Assert.False(await manager.StartNowAsync(Guid.NewGuid()));
        await manager.CancelDownloadAsync(a.Id!.Value);
        await PollUntilStateAsync(manager, a.Id!.Value, DownloadState.Cancelled);
        var deadline = DateTime.UtcNow.AddSeconds(5); // the handle leaves the live map once it finalizes
        while (manager.GetActiveHandle(a.Id!.Value) is not null && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.False(await manager.StartNowAsync(a.Id!.Value)); // cancelled, not waiting
    }

    [Fact]
    public async Task AddDownload_StartNow_BypassesADisabledQueue()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        await manager.UpdateQueueAsync(queue with { Enabled = false });

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id, startNow: true);
        await using var _a = sa;

        Assert.NotNull(a.Handle);
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task AddDownload_UnknownQueue_FailsWithoutCreatingARow()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);

        var result = await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "a.bin"), queueId: Guid.NewGuid());

        Assert.False(result.Success);
        Assert.Equal("No queue found with that id.", result.Error);
        Assert.Empty(await manager.GetAllDownloadsAsync());
    }

    [Fact]
    public async Task MoveQueuedDownloadUp_OnlySwapsWithinTheSameQueue()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client, maxConcurrentDownloads: 1);
        var queue = await manager.CreateQueueAsync("Night");

        var (occupant, so) = await AddHeldAsync(manager, "occupant.bin");
        var (n1, s1) = await AddHeldAsync(manager, "n1.bin", queue.Id);
        var (m1, s2) = await AddHeldAsync(manager, "m1.bin");
        var (n2, s3) = await AddHeldAsync(manager, "n2.bin", queue.Id);
        await using var _o = so; await using var _1 = s1; await using var _2 = s2; await using var _3 = s3;

        Assert.True(await manager.MoveQueuedDownloadUpAsync(n2.Id!.Value));

        var n1After = (await manager.GetDownloadAsync(n1.Id!.Value))!;
        var n2After = (await manager.GetDownloadAsync(n2.Id!.Value))!;
        var m1After = (await manager.GetDownloadAsync(m1.Id!.Value))!;
        Assert.True(n2After.QueueOrder < n1After.QueueOrder);
        Assert.Equal(2, m1After.QueueOrder); // Main order 1 is the occupant; the swap only touched the Night queue
        Assert.False(await manager.MoveQueuedDownloadUpAsync(n2.Id!.Value)); // already first in its own queue

        foreach (var r in new[] { occupant, n1, m1, n2 })
            await manager.CancelDownloadAsync(r.Id!.Value);
    }

    [Fact]
    public async Task DeleteQueue_MovesWaitingDownloadsToMainAndStartsThem()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        await manager.UpdateQueueAsync(queue with { Enabled = false });
        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.Null(a.Handle);

        Assert.True((await manager.DeleteQueueAsync(queue.Id)).Success);
        Assert.False((await manager.DeleteQueueAsync(QueueRecord.MainQueueId)).Success);

        Assert.Equal(QueueRecord.MainQueueId, (await manager.GetDownloadAsync(a.Id!.Value))!.QueueId);
        Assert.True(await WaitForHandleAsync(manager, a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task DeleteQueue_RemoveFromList_CancelsAndRemovesDownloadsButKeepsFiles()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night", maxConcurrent: 1);
        var keptFile = Path.Combine(_tempDirectory, "kept.bin");
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        var finished = await manager.AddDownloadAsync(server.Uri, keptFile, queueId: queue.Id);
        await PollUntilStateAsync(manager, finished.Id!.Value, DownloadState.Completed);

        var (running, s1) = await AddHeldAsync(manager, "running.bin", queue.Id);
        var (waiting, s2) = await AddHeldAsync(manager, "waiting.bin", queue.Id);
        var (other, s3) = await AddHeldAsync(manager, "other.bin"); // Main: must survive
        await using var _1 = s1; await using var _2 = s2; await using var _3 = s3;
        Assert.NotNull(running.Handle);

        var result = await manager.DeleteQueueAsync(queue.Id, QueueDeleteMode.RemoveFromList);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Null(await manager.GetDownloadAsync(finished.Id!.Value));
        Assert.Null(await manager.GetDownloadAsync(running.Id!.Value));
        Assert.Null(await manager.GetDownloadAsync(waiting.Id!.Value));
        Assert.NotNull(await manager.GetDownloadAsync(other.Id!.Value));
        Assert.True(File.Exists(keptFile));
        Assert.DoesNotContain(await manager.GetQueuesAsync(), q => q.Id == queue.Id);
        await manager.CancelDownloadAsync(other.Id!.Value);
    }

    [Fact]
    public async Task DeleteQueue_RemoveAndDeleteFiles_AlsoDeletesTheFiles()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        var file = Path.Combine(_tempDirectory, "gone.bin");
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        var added = await manager.AddDownloadAsync(server.Uri, file, queueId: queue.Id);
        await PollUntilStateAsync(manager, added.Id!.Value, DownloadState.Completed);
        Assert.True(File.Exists(file));

        var result = await manager.DeleteQueueAsync(queue.Id, QueueDeleteMode.RemoveAndDeleteFiles);

        Assert.True(result.Success);
        Assert.False(File.Exists(file));
        Assert.Null(await manager.GetDownloadAsync(added.Id!.Value));
    }

    [Fact]
    public async Task DeleteQueue_MainOrUnknown_ChangesNothingEvenWhenRemovingDownloads()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);
        var (a, sa) = await AddHeldAsync(manager, "a.bin");
        await using var _a = sa;

        Assert.False((await manager.DeleteQueueAsync(QueueRecord.MainQueueId, QueueDeleteMode.RemoveAndDeleteFiles)).Success);
        Assert.False((await manager.DeleteQueueAsync(Guid.NewGuid(), QueueDeleteMode.RemoveFromList)).Success);

        Assert.NotNull(manager.GetActiveHandle(a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    // ---- Queue finished event (B4 of #44) ----

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        return condition();
    }

    [Fact]
    public async Task QueueFinished_RaisedOnceWhenTheLastDownloadOfAQueueCompletes()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        await manager.UpdateQueueAsync(queue with { WhenFinished = QueueFinishedAction.Shutdown });
        var raised = new List<QueueFinishedEventArgs>();
        manager.QueueFinished += (_, e) => { lock (raised) raised.Add(e); };

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "one.bin"), queueId: queue.Id);

        Assert.True(await WaitForAsync(() => { lock (raised) return raised.Count > 0; }));
        await Task.Delay(200);
        lock (raised)
        {
            var only = Assert.Single(raised);
            Assert.Equal(queue.Id, only.Queue.Id);
            Assert.Equal(QueueFinishedAction.Shutdown, only.Queue.WhenFinished);
        }
    }

    [Fact]
    public async Task QueueFinished_WaitsForADownloadStillWaitingForASlotInAnOpenQueue()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, maxConcurrentDownloads: 1);
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        var (a, sa) = await AddHeldAsync(manager, "a.bin");
        var (b, sb) = await AddHeldAsync(manager, "b.bin"); // Main, queued behind a
        await using var _a = sa; await using var _b = sb;
        Assert.NotNull(a.Handle);
        Assert.Null(b.Handle);

        await manager.CancelDownloadAsync(a.Id!.Value); // a ends; b is admitted and keeps the queue busy
        await Task.Delay(300);
        Assert.Equal(0, Volatile.Read(ref raised));

        await manager.CancelDownloadAsync(b.Id!.Value);
        Assert.True(await WaitForAsync(() => Volatile.Read(ref raised) == 1));
    }

    [Fact]
    public async Task QueueFinished_NotRaisedByAnIdleQueue()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Idle");
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        await manager.UpdateQueueAsync(queue with { Name = "Renamed" });
        await manager.EvaluateSchedulesAsync();
        await Task.Delay(200);

        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task QueueFinished_RaisedAtStopTimeWhenOnlyClosedQueueDownloadsRemain_NotForCapRequeues()
    {
        var clock = ClockAt("2026-09-30T02:00:00Z"); // inside 01:00-07:00
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", "07:00");
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.NotNull(a.Handle);

        clock.Advance(TimeSpan.FromHours(5)); // 07:00: a goes back to the closed queue
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, a.Id!.Value, DownloadState.Queued);

        Assert.True(await WaitForAsync(() => Volatile.Read(ref raised) == 1));
        await Task.Delay(200);
        Assert.Equal(1, raised);
    }

    [Theory]
    [InlineData(DownloadState.Running)]
    [InlineData(DownloadState.Pending)]
    public async Task QueueFinished_NotHeldBackByARowAnEarlierProcessLeftRunningOrPending(DownloadState leftBehind)
    {
        // A row persisted as Running/Pending with no live handle is what the UI calls "Interrupted": it is
        // not transferring and nothing will start it, so it must not keep the queue from finishing.
        await using var staleServer = await LocalHttpServer.StartAsync(CreatePayload(64 * 1024), holdBody: true);
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(Guid.NewGuid(), staleServer.Uri.AbsoluteUri, Path.Combine(_tempDirectory, "stale.bin"), leftBehind, 1);

        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "fresh.bin"));

        Assert.True(await WaitForAsync(() => Volatile.Read(ref raised) == 1));
    }

    [Fact]
    public async Task QueueFinished_NotHeldBackByAPausedDownload()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        var (held, heldServer) = await AddHeldAsync(manager, "paused.bin");
        await using var _held = heldServer;
        Assert.True(await WaitForHandleAsync(manager, held.Id!.Value));
        held.Handle!.Pause();
        await PollUntilStateAsync(manager, held.Id.Value, DownloadState.Paused);
        Assert.Equal(0, Volatile.Read(ref raised)); // pausing is not a download ending

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "other.bin"));

        Assert.True(await WaitForAsync(() => Volatile.Read(ref raised) == 1));
    }

    [Fact]
    public async Task QueueFinished_RaisedOnceAfterAFailedDownloadUsesUpItsAutoRetries()
    {
        var handler = new AlwaysFailingHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var manager = new DownloadManager(client, new DownloadSettings
        {
            RepositoryPath = DatabasePath,
            DefaultDownloadDirectory = _tempDirectory,
            DefaultMaxRetryAttempts = 1,
            DefaultAutoRetryAttempts = 2,
            DefaultAutoRetryBaseDelay = TimeSpan.Zero,
        });
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        await manager.AddDownloadAsync(new Uri("http://127.0.0.1/always-fails.bin"), Path.Combine(_tempDirectory, "always-fails.bin"));

        Assert.True(await WaitForAsync(() => Volatile.Read(ref raised) >= 1));
        await Task.Delay(500); // a premature event between two attempts would show up as a second one
        Assert.Equal(1, raised);
        Assert.Equal(3, handler.RequestCount); // the event waited for both automatic retries // the event waited for both automatic retries
    }

    [Fact]
    public async Task QueueFinished_RaisedForARunOnceQueueEvenThoughItIsDeletedOnceItsRunHasPassed()
    {
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queues = new List<QueueRecord>();
        manager.QueueFinished += (_, e) => { lock (queues) queues.Add(e.Queue); };

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        var result = await manager.ScheduleDownloadAsync(
            server.Uri, Path.Combine(_tempDirectory, "once.bin"), clock.GetUtcNow().UtcDateTime.AddHours(1));
        var runOnce = (await manager.GetQueuesAsync()).Single(q => q.IsRunOnce);
        await manager.UpdateQueueAsync(runOnce with { WhenFinished = QueueFinishedAction.Shutdown });

        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, result.Id!.Value, DownloadState.Completed);
        // Keep evaluating while the download finishes: the run is over, so the sweep is allowed to delete the queue.
        for (var i = 0; i < 20; i++)
        {
            await manager.EvaluateSchedulesAsync();
            await Task.Delay(10);
        }

        Assert.True(await WaitForAsync(() => { lock (queues) return queues.Count == 1; }));
        lock (queues)
            Assert.Equal(QueueFinishedAction.Shutdown, queues[0].WhenFinished);
    }

    [Fact]
    public async Task QueueFinished_RaisedForAQueueWithNoStopTimeWhenItsLastDownloadCompletes()
    {
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", null);
        await manager.UpdateQueueAsync(queue with { WhenFinished = QueueFinishedAction.Sleep });
        await manager.EvaluateSchedulesAsync();
        var raised = new List<QueueFinishedEventArgs>();
        manager.QueueFinished += (_, e) => { lock (raised) raised.Add(e); };

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        var result = await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "latch.bin"), queueId: queue.Id);
        Assert.Null(result.Handle); // before 01:00
        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync(); // 01:00: the window opens and the download runs

        await PollUntilStateAsync(manager, result.Id!.Value, DownloadState.Completed);
        Assert.True(await WaitForAsync(() => { lock (raised) return raised.Count == 1; }));
        lock (raised)
            Assert.Equal(QueueFinishedAction.Sleep, raised[0].Queue.WhenFinished);
    }

    [Fact]
    public async Task QueueFinished_SeveralDownloadsFinishingTogether_RaiseItOnceAfterEveryRowIsCompleted()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        var statesAtRaise = new List<DownloadState[]>();
        manager.QueueFinished += (_, _) =>
        {
            var states = manager.GetAllDownloadsAsync().GetAwaiter().GetResult().Select(r => r.State).ToArray();
            lock (statesAtRaise) statesAtRaise.Add(states);
        };

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        for (var i = 0; i < 6; i++)
            await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, $"d{i}.bin"), queueId: queue.Id);

        Assert.True(await WaitForAsync(() => { lock (statesAtRaise) return statesAtRaise.Count > 0; }));
        await Task.Delay(300);
        lock (statesAtRaise)
        {
            var states = Assert.Single(statesAtRaise);
            Assert.Equal(6, states.Length);
            Assert.All(states, state => Assert.Equal(DownloadState.Completed, state));
        }
    }

    [Fact]
    public async Task QueueFinished_RaisedWhenAWindowedQueueFinishesBeforeItsStopTime()
    {
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", "07:00");
        await manager.UpdateQueueAsync(queue with { WhenFinished = QueueFinishedAction.Shutdown });
        await manager.EvaluateSchedulesAsync();
        var raised = 0;
        manager.QueueFinished += (_, _) => Interlocked.Increment(ref raised);

        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        var result = await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "window.bin"), queueId: queue.Id);
        Assert.Null(result.Handle); // before 01:00
        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, result.Id!.Value, DownloadState.Completed);

        Assert.True(await WaitForAsync(() => Volatile.Read(ref raised) == 1));
        clock.Advance(TimeSpan.FromHours(6)); // the stop time passes with nothing left to stop
        await manager.EvaluateSchedulesAsync();
        await Task.Delay(300);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task QueueFinished_TwoQueuesFinishIndependently()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var a = await manager.CreateQueueAsync("A");
        var b = await manager.CreateQueueAsync("B");
        var raised = new List<Guid>();
        manager.QueueFinished += (_, e) => { lock (raised) raised.Add(e.Queue.Id); };

        var (held, heldServer) = await AddHeldAsync(manager, "b.bin", b.Id);
        await using var _held = heldServer;
        await using var server = await LocalHttpServer.StartAsync(CreatePayload(1024), holdBody: false);
        await manager.AddDownloadAsync(server.Uri, Path.Combine(_tempDirectory, "a.bin"), queueId: a.Id);

        Assert.True(await WaitForAsync(() => { lock (raised) return raised.Count == 1; }));
        lock (raised)
            Assert.Equal(a.Id, raised[0]); // B is still downloading
        await manager.CancelDownloadAsync(held.Id!.Value);
        Assert.True(await WaitForAsync(() => { lock (raised) return raised.Count == 2; }));
        lock (raised)
            Assert.Equal(b.Id, raised[1]);
    }

    // ---- Queue schedules (B3a of #44) ----

    private static FakeTimeProvider ClockAt(string utc)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse(utc));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        return clock;
    }

    private static async Task<QueueRecord> CreateScheduledQueueAsync(
        DownloadManager manager, string start, string? stop, QueueDays days = QueueDays.Everyday, int? maxConcurrent = null)
    {
        var queue = await manager.CreateQueueAsync("Night", maxConcurrent);
        await manager.UpdateQueueAsync(queue with
        {
            Days = days,
            StartTime = TimeOnly.Parse(start),
            StopTime = stop is null ? null : TimeOnly.Parse(stop),
        });
        return (await manager.GetQueuesAsync()).Single(q => q.Id == queue.Id);
    }

    private static async Task WaitForNoHandleAsync(DownloadManager manager, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (manager.GetActiveHandle(id) is not null && DateTime.UtcNow < deadline)
            await Task.Delay(25);
    }

    [Fact]
    public async Task ScheduledQueue_HoldsDownloadsUntilItsWindowOpens()
    {
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", "07:00");

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.Null(a.Handle);
        Assert.Equal(DownloadState.Queued, (await manager.GetDownloadAsync(a.Id!.Value))!.State);

        clock.Advance(TimeSpan.FromMinutes(59));
        await manager.EvaluateSchedulesAsync();
        Assert.Null(manager.GetActiveHandle(a.Id!.Value));

        clock.Advance(TimeSpan.FromMinutes(1)); // 01:00
        await manager.EvaluateSchedulesAsync();
        Assert.True(await WaitForHandleAsync(manager, a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task StopTime_SendsRunningDownloadsBackToTheQueue_AndTheNextRunResumesThem()
    {
        var clock = ClockAt("2026-09-30T02:00:00Z"); // inside 01:00-07:00
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", "07:00");

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.NotNull(a.Handle);

        clock.Advance(TimeSpan.FromHours(5)); // 07:00
        await manager.EvaluateSchedulesAsync();

        await PollUntilStateAsync(manager, a.Id!.Value, DownloadState.Queued);
        await WaitForNoHandleAsync(manager, a.Id!.Value);
        Assert.Null(manager.GetActiveHandle(a.Id!.Value));
        Assert.Equal(DownloadState.Queued, (await manager.GetDownloadAsync(a.Id!.Value))!.State);

        clock.Advance(TimeSpan.FromHours(18)); // next day 01:00
        await manager.EvaluateSchedulesAsync();
        Assert.True(await WaitForHandleAsync(manager, a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task StopTime_FreesTheGlobalSlotForAnotherOpenQueue()
    {
        var clock = ClockAt("2026-09-30T02:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, maxConcurrentDownloads: 1, timeProvider: clock);
        var night = await CreateScheduledQueueAsync(manager, "01:00", "07:00");

        var (a, sa) = await AddHeldAsync(manager, "a.bin", night.Id);
        var (b, sb) = await AddHeldAsync(manager, "b.bin"); // Main, waiting for the only slot
        await using var _a = sa; await using var _b = sb;
        Assert.NotNull(a.Handle);
        Assert.Null(b.Handle);

        clock.Advance(TimeSpan.FromHours(5));
        await manager.EvaluateSchedulesAsync();

        Assert.True(await WaitForHandleAsync(manager, b.Id!.Value));
        Assert.Null(manager.GetActiveHandle(a.Id!.Value));
        await manager.CancelDownloadAsync(b.Id!.Value);
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task StartNow_RunsInAClosedQueue_AndIsNotStoppedAtTheStopTime()
    {
        var clock = ClockAt("2026-09-30T02:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", "07:00");

        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        clock.Advance(TimeSpan.FromHours(5));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, a.Id!.Value, DownloadState.Queued);
        await WaitForNoHandleAsync(manager, a.Id!.Value);

        Assert.True(await manager.StartNowAsync(a.Id!.Value)); // 07:00, queue closed
        Assert.True(await WaitForHandleAsync(manager, a.Id!.Value));

        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        Assert.NotNull(manager.GetActiveHandle(a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task LaunchingInsideTheWindow_StartsWaitingDownloadsLate()
    {
        using var client = CreateHttpClient();
        var closedClock = ClockAt("2026-09-30T00:00:00Z");
        using var before = CreateManager(client, timeProvider: closedClock);
        var queue = await CreateScheduledQueueAsync(before, "01:00", "07:00");
        var (a, sa) = await AddHeldAsync(before, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.Null(a.Handle); // closed, waiting

        // "Next launch" at 03:00 - same database, a new process.
        using var after = CreateManager(client, timeProvider: ClockAt("2026-09-30T03:00:00Z"));
        after.StartScheduling();

        Assert.True(await WaitForHandleAsync(after, a.Id!.Value));
        await after.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task LaunchingAfterTheWindowPassed_SkipsIt()
    {
        using var client = CreateHttpClient();
        using var before = CreateManager(client, timeProvider: ClockAt("2026-09-30T00:00:00Z"));
        var queue = await CreateScheduledQueueAsync(before, "01:00", "07:00");
        var (a, sa) = await AddHeldAsync(before, "a.bin", queue.Id);
        await using var _a = sa;

        using var after = CreateManager(client, timeProvider: ClockAt("2026-09-30T09:00:00Z"));
        await after.EvaluateSchedulesAsync();

        Assert.Null(after.GetActiveHandle(a.Id!.Value));
        Assert.Equal(DownloadState.Queued, (await after.GetDownloadAsync(a.Id!.Value))!.State);
    }

    [Fact]
    public async Task NoStopTime_OpensAtStart_AndClosesOnceTheQueueRunsOutOfWork()
    {
        var clock = ClockAt("2026-09-30T00:00:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", stop: null);
        await manager.EvaluateSchedulesAsync();

        await using var fast = await LocalHttpServer.StartAsync(CreatePayload(2 * 1024), holdBody: false);
        var first = await manager.AddDownloadAsync(fast.Uri, Path.Combine(_tempDirectory, "first.bin"), queueId: queue.Id);
        Assert.Null(first.Handle); // before 01:00

        clock.Advance(TimeSpan.FromHours(1));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, first.Id!.Value, DownloadState.Completed);

        await manager.EvaluateSchedulesAsync(); // nothing left: the window ends
        await using var fast2 = await LocalHttpServer.StartAsync(CreatePayload(2 * 1024), holdBody: false);
        var second = await manager.AddDownloadAsync(fast2.Uri, Path.Combine(_tempDirectory, "second.bin"), queueId: queue.Id);
        Assert.Null(second.Handle); // waits for the next start

        clock.Advance(TimeSpan.FromHours(24));
        await manager.EvaluateSchedulesAsync();
        await PollUntilStateAsync(manager, second.Id!.Value, DownloadState.Completed);
        Assert.True(File.Exists(Path.Combine(_tempDirectory, "second.bin")));
    }

    [Fact]
    public async Task DisablingAQueue_StopsItsRunningDownloads()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");
        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        Assert.NotNull(a.Handle);

        await manager.UpdateQueueAsync(queue with { Enabled = false });

        await PollUntilStateAsync(manager, a.Id!.Value, DownloadState.Queued);
        await manager.UpdateQueueAsync(queue with { Enabled = true });
        Assert.True(await WaitForHandleAsync(manager, a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task ScheduleLoop_OpensTheQueueWhenTheClockReachesTheStartTime()
    {
        var clock = ClockAt("2026-09-30T00:59:00Z");
        using var client = CreateHttpClient();
        using var manager = CreateManager(client, timeProvider: clock);
        var queue = await CreateScheduledQueueAsync(manager, "01:00", "07:00");
        var (a, sa) = await AddHeldAsync(manager, "a.bin", queue.Id);
        await using var _a = sa;
        manager.StartScheduling();
        manager.StartScheduling(); // idempotent

        // The loop sleeps on the fake clock; keep nudging it forward until it opens the window.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (manager.GetActiveHandle(a.Id!.Value) is null && DateTime.UtcNow < deadline)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(25);
        }

        Assert.NotNull(manager.GetActiveHandle(a.Id!.Value));
        await manager.CancelDownloadAsync(a.Id!.Value);
    }

    [Fact]
    public async Task UpdateQueue_RejectsAnInvalidSchedule()
    {
        using var client = CreateHttpClient();
        using var manager = CreateManager(client);
        var queue = await manager.CreateQueueAsync("Night");

        await Assert.ThrowsAsync<ArgumentException>(() => manager.UpdateQueueAsync(queue with { Days = QueueDays.Weekdays })); // no start time
        await Assert.ThrowsAsync<ArgumentException>(() => manager.UpdateQueueAsync(queue with
        {
            Days = QueueDays.Weekdays, StartTime = new TimeOnly(1, 0), StopTime = new TimeOnly(1, 0),
        }));
    }

    [Fact]
    public async Task CreateQueue_RejectsBlankNameAndNonPositiveCap()
    {
        using var client = CreateHttpClient();
        var manager = CreateManager(client);

        await Assert.ThrowsAsync<ArgumentException>(() => manager.CreateQueueAsync("  "));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.CreateQueueAsync("Night", maxConcurrent: 0));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private DownloadManager CreateManager(
        HttpClient client, int? maxConcurrentDownloads = null, bool autoResumeDownloadsOnStartup = false, TimeProvider? timeProvider = null) =>
        new(
            client,
            new DownloadSettings
            {
                RepositoryPath = DatabasePath,
                DefaultDownloadDirectory = _tempDirectory,
                DefaultMaxRetryAttempts = 1,
                DefaultRetryBaseDelay = TimeSpan.Zero,
                DefaultAutoRetryBaseDelay = TimeSpan.Zero,
                DefaultInactivityTimeout = TimeSpan.FromSeconds(5),
                DefaultMaxConcurrentDownloads = maxConcurrentDownloads ?? new DownloadSettings().DefaultMaxConcurrentDownloads,
                AutoResumeDownloadsOnStartup = autoResumeDownloadsOnStartup,
            },
            timeProvider);

    private HttpClient CreateHttpClient() => new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Polls the repository (not the transient <see cref="DownloadManager.GetActiveHandle"/>
    /// map) until a download reaches <paramref name="expected"/> or a 5-second deadline passes -
    /// a small/fast download can start and finish between two polls, taking itself back out of
    /// the live-handle map before a check ever catches it there.</summary>
    private static async Task<DownloadRecord> PollUntilStateAsync(DownloadManager manager, Guid id, DownloadState expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        DownloadRecord? record;
        while ((record = await manager.GetDownloadAsync(id))!.State != expected && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        return record!;
    }

    private async Task<DownloadRepository> SeedRecordAsync(
        Guid id,
        string uri,
        string destination,
        DownloadState state,
        long totalBytes = 1)
    {
        var repository = new DownloadRepository(DatabasePath);
        await repository.InitializeAsync();
        await repository.InsertAsync(id, uri, destination, state, totalBytes);
        return repository;
    }

    private static byte[] CreatePayload(int length)
    {
        var payload = new byte[length];
        for (var i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i % 251);
        return payload;
    }

    /// <summary>Fails every request immediately with no network I/O, so a download attempt faults
    /// as fast as possible - lets auto-retry tests assert exact attempt counts without relying on
    /// timing-sensitive network behavior.</summary>
    private sealed class AlwaysFailingHandler : HttpMessageHandler
    {
        private int _requestCount;
        public int RequestCount => _requestCount;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            // Not a transient error, so the engine's own retries stay out of it and one run is one request.
            throw new InvalidDataException("Simulated permanent failure.");
        }
    }

    private sealed class LocalHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly byte[] _payload;
        private readonly bool _holdBody;
        private readonly bool _omitContentLength;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _acceptLoop;
        private readonly ConcurrentBag<Task> _connections = new();
        private readonly TaskCompletionSource<bool> _getHeadersSent =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _bodyGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private LocalHttpServer(byte[] payload, bool holdBody, bool omitContentLength)
        {
            _payload = payload;
            _holdBody = holdBody;
            _omitContentLength = omitContentLength;
            _listener = new TcpListener(IPAddress.Loopback, port: 0);
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Uri = new Uri($"http://127.0.0.1:{endpoint.Port}/payload.bin");
            _acceptLoop = AcceptLoopAsync();
        }

        public Uri Uri { get; }
        public Task GetHeadersSent => _getHeadersSent.Task;

        /// <summary>Total TCP connections accepted so far (one per HEAD or GET - every response
        /// sends <c>Connection: close</c>). Used to detect a retried/restarted request: a HEAD
        /// plus exactly one GET is 2, a retried GET would push it to 3+.</summary>
        public int ConnectionCount => _connections.Count;

        public static Task<LocalHttpServer> StartAsync(byte[] payload, bool holdBody, bool omitContentLength = false) =>
            Task.FromResult(new LocalHttpServer(payload, holdBody, omitContentLength));

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    var connection = HandleClientAsync(client);
                    _connections.Add(connection);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
            }
            // _listener.Stop() (called from DisposeAsync) can race a pending
            // AcceptTcpClientAsync call: depending on exactly when the underlying socket is torn
            // down, the pending accept can observe it as "not listening" or a raw socket error
            // instead of the cleaner OperationCanceledException/ObjectDisposedException above -
            // all four are the same benign "we're shutting down" outcome, just surfaced
            // differently depending on timing. More test classes now run more concurrent
            // LocalHttpServer instances in parallel (see #25's queue tests), which made this
            // pre-existing shutdown race in the test harness itself show up more often - nothing
            // to do with the production code under test.
            catch (InvalidOperationException) when (_stop.IsCancellationRequested)
            {
            }
            catch (SocketException) when (_stop.IsCancellationRequested)
            {
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    await using var stream = client.GetStream();
                    var request = await ReadRequestAsync(stream, _stop.Token);
                    if (request is null)
                        return;

                    var contentLength = _omitContentLength ? (int?)null : _payload.Length;
                    var method = request.Split(' ', 2)[0];
                    if (method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseHeadersAsync(stream, 200, contentLength, _stop.Token);
                        return;
                    }

                    if (!method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseHeadersAsync(stream, 405, 0, _stop.Token);
                        return;
                    }

                    await WriteResponseHeadersAsync(stream, 200, contentLength, _stop.Token);
                    _getHeadersSent.TrySetResult(true);
                    if (_holdBody)
                        await _bodyGate.Task.WaitAsync(_stop.Token);

                    const int chunkSize = 8192;
                    for (var offset = 0; offset < _payload.Length; offset += chunkSize)
                    {
                        var count = Math.Min(chunkSize, _payload.Length - offset);
                        await stream.WriteAsync(_payload.AsMemory(offset, count), _stop.Token);
                        await stream.FlushAsync(_stop.Token);
                        await Task.Delay(TimeSpan.FromMilliseconds(10), _stop.Token);
                    }
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                }
                catch (IOException)
                {
                    // The client closing a cancelled request is expected.
                }
                catch (SocketException)
                {
                    // The client closing a cancelled request is expected.
                }
            }
        }

        private static async Task<string?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
        {
            var bytes = new List<byte>();
            var buffer = new byte[1];
            while (bytes.Count < 64 * 1024)
            {
                var count = await stream.ReadAsync(buffer, ct);
                if (count == 0)
                    return null;
                bytes.Add(buffer[0]);
                var length = bytes.Count;
                if (length >= 4 && bytes[length - 4] == '\r' && bytes[length - 3] == '\n' &&
                    bytes[length - 2] == '\r' && bytes[length - 1] == '\n')
                {
                    return Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n", 2)[0];
                }
            }

            return null;
        }

        private static async Task WriteResponseHeadersAsync(
            NetworkStream stream, int statusCode, int? contentLength, CancellationToken ct)
        {
            var reason = statusCode == 200 ? "OK" : "Method Not Allowed";
            var contentLengthLine = contentLength.HasValue ? $"Content-Length: {contentLength}\r\n" : "";
            var response = $"HTTP/1.1 {statusCode} {reason}\r\n" +
                           contentLengthLine +
                           "Content-Type: application/octet-stream\r\n" +
                           "Connection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes, ct);
            await stream.FlushAsync(ct);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            _bodyGate.TrySetCanceled(_stop.Token);
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }

            await Task.WhenAll(_connections.ToArray());
            _stop.Dispose();
        }
    }
}
