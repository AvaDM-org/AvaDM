using AvaDM.Core;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace AvaDM.Core.Tests;

/// <summary>Automatic retries wait before each attempt, and a waiting download still counts as unfinished work.</summary>
public sealed class AutoRetryDelayTests : IDisposable
{
    private static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(5);

    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-auto-retry-").FullName;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-09-30T00:00:00Z"));
    private readonly FailingHandler _handler = new();
    private readonly DownloadManager _manager;
    private int _finished;

    public AutoRetryDelayTests()
    {
        _clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        _manager = new DownloadManager(new HttpClient(_handler), new DownloadSettings
        {
            RepositoryPath = Path.Combine(_dir, "avadm.db"),
            DefaultDownloadDirectory = _dir,
            DefaultMaxRetryAttempts = 1,
            DefaultRetryBaseDelay = TimeSpan.Zero,
            DefaultAutoRetryAttempts = 3,
            DefaultAutoRetryBaseDelay = BaseDelay,
        }, _clock);
        _manager.QueueFinished += (_, _) => Interlocked.Increment(ref _finished);
    }

    [Fact]
    public async Task EachRetryWaitsLonger_AndTheQueueFinishesAfterTheLast()
    {
        var id = await AddFailingAsync();

        foreach (var (runs, seconds) in new[] { (1, 5), (2, 10), (3, 20) })
        {
            await WaitForRetryAsync(id, runs);
            Assert.Equal(TimeSpan.FromSeconds(seconds), _manager.GetTimeUntilAutoRetry(id));

            _clock.Advance(TimeSpan.FromSeconds(seconds - 1));
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.Equal(runs, _handler.Requests);
            Assert.Equal(0, Volatile.Read(ref _finished));
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        await WaitUntilAsync(() => Volatile.Read(ref _finished) == 1);
        Assert.Equal(4, _handler.Requests);
        Assert.Null(_manager.GetTimeUntilAutoRetry(id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingOrCancelling_DropsTheWaitingRetry_AndFinishesTheQueue(bool remove)
    {
        var id = await AddFailingAsync();
        await WaitForRetryAsync(id, 1);

        if (remove)
            await _manager.RemoveDownloadAsync(id, deleteFile: false, TestContext.Current.CancellationToken);
        else
            await _manager.CancelDownloadAsync(id, TestContext.Current.CancellationToken);

        Assert.Equal(1, Volatile.Read(ref _finished));
        Assert.Null(_manager.GetTimeUntilAutoRetry(id));
        _clock.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(1, _handler.Requests);
    }

    [Fact]
    public async Task ResumingByHand_ReplacesTheWaitingRetryAndRestoresTheBudget()
    {
        var id = await AddFailingAsync();
        await WaitForRetryAsync(id, 1);
        _clock.Advance(BaseDelay);
        await WaitForRetryAsync(id, 2);

        Assert.True((await _manager.ResumeDownloadAsync(id)).Success);

        await WaitForRetryAsync(id, 3);
        Assert.Equal(BaseDelay, _manager.GetTimeUntilAutoRetry(id));
    }

    [Fact]
    public async Task AQueueWithNoStopTime_StaysOpenForAWaitingRetry()
    {
        var queue = await _manager.CreateQueueAsync("Night");
        await _manager.UpdateQueueAsync(queue with { Days = QueueDays.Everyday, StartTime = new TimeOnly(1, 0) });
        var added = await _manager.AddDownloadAsync(new Uri("http://example.invalid/file.bin"), Path.Combine(_dir, "file.bin"), queueId: queue.Id);
        _clock.Advance(TimeSpan.FromHours(1));
        await _manager.EvaluateSchedulesAsync();
        await WaitForRetryAsync(added.Id!.Value, 1);

        await _manager.EvaluateSchedulesAsync();
        _clock.Advance(BaseDelay);

        await WaitForRetryAsync(added.Id.Value, 2);
    }

    [Fact]
    public void Delay_DoublesUpToFiveMinutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), DownloadManager.AutoRetryDelay(1, BaseDelay));
        Assert.Equal(TimeSpan.FromSeconds(160), DownloadManager.AutoRetryDelay(6, BaseDelay));
        Assert.Equal(TimeSpan.FromMinutes(5), DownloadManager.AutoRetryDelay(7, BaseDelay));
        Assert.Equal(TimeSpan.FromMinutes(5), DownloadManager.AutoRetryDelay(100, BaseDelay));
    }

    private async Task<Guid> AddFailingAsync() =>
        (await _manager.AddDownloadAsync(new Uri("http://example.invalid/file.bin"), Path.Combine(_dir, "file.bin"))).Id!.Value;

    private Task WaitForRetryAsync(Guid id, int requests) =>
        WaitUntilAsync(() => _handler.Requests == requests && _manager.GetTimeUntilAutoRetry(id) > TimeSpan.Zero);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    public void Dispose()
    {
        _manager.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>Fails in a way the engine never retries itself, so each run is exactly one request.</summary>
    private sealed class FailingHandler : HttpMessageHandler
    {
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            throw new InvalidDataException("Simulated permanent failure.");
        }
    }
}
