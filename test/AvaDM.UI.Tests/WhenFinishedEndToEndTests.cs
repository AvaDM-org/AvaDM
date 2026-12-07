using System.Net;
using AvaDM.Core;
using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

/// <summary>A real <see cref="DownloadManager"/> downloading through a fake HTTP handler into a real database, wired to
/// the real coordinator: downloads finish, the countdown runs, the action fires. Only the OS command is replaced.</summary>
public sealed class WhenFinishedEndToEndTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-e2e-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class FixedBodyHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            if (request.Method == HttpMethod.Head)
            {
                response.Content = new ByteArrayContent([]);
                response.Content.Headers.ContentLength = body.Length;
            }
            else
            {
                response.Content = new ByteArrayContent(body);
            }
            return Task.FromResult(response);
        }
    }

    private sealed class Harness : IDisposable
    {
        public readonly DownloadManager Manager;
        public readonly QueueFinishedCoordinator Coordinator;
        public readonly List<QueueFinishedAction> Ran = [];
        private readonly HttpClient _client;
        private Action? _tick;

        public Harness(string dir)
        {
            _client = new HttpClient(new FixedBodyHandler(new byte[4096])) { Timeout = Timeout.InfiniteTimeSpan };
            Manager = new DownloadManager(_client, new DownloadSettings
            {
                RepositoryPath = Path.Combine(dir, "avadm.db"),
                DefaultDownloadDirectory = dir,
                DefaultMaxRetryAttempts = 1,
                DefaultRetryBaseDelay = TimeSpan.Zero,
            });
            Coordinator = new QueueFinishedCoordinator(
                post: action => action(),
                getAllDownloads: Manager.GetAllDownloadsAsync,
                activeTransferIds: () => [],
                countdownSeconds: () => 2,
                countdownChanged: _ => { },
                runAction: Ran.Add,
                startTicker: tick => { _tick = tick; return new Noop(); });
            Manager.QueueFinished += (_, e) => Coordinator.OnQueueFinished(e.Queue);
        }

        public async Task<bool> WaitForCountdownAsync()
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Coordinator.Current is null && DateTime.UtcNow < deadline)
                await Task.Delay(25);
            return Coordinator.Current is not null;
        }

        public void Tick() => _tick?.Invoke();

        public void Dispose()
        {
            Manager.Dispose();
            _client.Dispose();
        }

        private sealed class Noop : IDisposable
        {
            public void Dispose() { }
        }
    }

    [Theory]
    [InlineData(QueueFinishedAction.Shutdown)]
    [InlineData(QueueFinishedAction.Sleep)]
    [InlineData(QueueFinishedAction.QuitApp)]
    public async Task DownloadsOfAQueueFinish_ThenTheActionRuns(QueueFinishedAction action)
    {
        using var h = new Harness(_dir);
        var queue = await h.Manager.CreateQueueAsync("Night");
        await h.Manager.UpdateQueueAsync(queue with { WhenFinished = action });

        await h.Manager.AddDownloadAsync(new Uri("http://example.test/a.bin"), Path.Combine(_dir, "a.bin"), queueId: queue.Id);
        await h.Manager.AddDownloadAsync(new Uri("http://example.test/b.bin"), Path.Combine(_dir, "b.bin"), queueId: queue.Id);

        Assert.True(await h.WaitForCountdownAsync(), "the queue finished but no countdown started");
        Assert.All(await h.Manager.GetAllDownloadsAsync(), r => Assert.Equal(DownloadState.Completed, r.State));
        Assert.Empty(h.Ran);
        h.Tick();
        h.Tick();
        Assert.Equal([action], h.Ran);
    }

    [Fact]
    public async Task TheMainQueue_FinishesLikeAnyOther()
    {
        using var h = new Harness(_dir);
        var main = (await h.Manager.GetQueuesAsync()).Single(q => q.Id == QueueRecord.MainQueueId);
        await h.Manager.UpdateQueueAsync(main with { WhenFinished = QueueFinishedAction.Shutdown });

        await h.Manager.AddDownloadAsync(new Uri("http://example.test/m.bin"), Path.Combine(_dir, "m.bin"), startNow: true);

        Assert.True(await h.WaitForCountdownAsync());
        h.Tick();
        h.Tick();
        Assert.Equal([QueueFinishedAction.Shutdown], h.Ran);
    }

    [Fact]
    public async Task AnInterruptedDownloadFromAnEarlierSession_DoesNotStopTheActionFromRunning()
    {
        // The row an earlier process left Running (the list shows "Interrupted") sits in Main next to the new download.
        var repository = new DownloadRepository(Path.Combine(_dir, "avadm.db"));
        await repository.InitializeAsync();
        await repository.InsertAsync(Guid.NewGuid(), "http://example.test/old.bin", Path.Combine(_dir, "old.bin"), DownloadState.Running, 1);

        using var h = new Harness(_dir);
        var main = (await h.Manager.GetQueuesAsync()).Single(q => q.Id == QueueRecord.MainQueueId);
        await h.Manager.UpdateQueueAsync(main with { WhenFinished = QueueFinishedAction.Shutdown });

        await h.Manager.AddDownloadAsync(new Uri("http://example.test/new.bin"), Path.Combine(_dir, "new.bin"));

        Assert.True(await h.WaitForCountdownAsync(), "a stale Interrupted row kept the queue from finishing");
        h.Tick();
        h.Tick();
        Assert.Equal([QueueFinishedAction.Shutdown], h.Ran);
    }
}
