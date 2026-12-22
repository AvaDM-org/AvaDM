using System.Net;
using System.Net.Http.Headers;
using AvaDM.Core;
using Xunit;

namespace AvaDM.Core.Tests;

/// <summary>What ends up on disk when a request has to be retried or the server answers it wrongly.</summary>
public sealed class DownloaderRetryTests : IDisposable
{
    private readonly string _tempDirectory = Directory.CreateTempSubdirectory("avadm-retry-tests-").FullName;

    [Theory]
    [InlineData(300_000)]
    [InlineData(50_000)] // shorter than what the dropped attempt already wrote
    public async Task UnknownSize_DroppedConnection_RetryStartsTheFileOver(int finalLength)
    {
        var payload = CreatePayload(finalLength);
        var gets = 0;
        var handle = await StartAsync("unknown.bin", request =>
        {
            if (request.Method == HttpMethod.Head)
                return Streamed(new MemoryStream());
            return Interlocked.Increment(ref gets) == 1
                ? Streamed(new DroppingStream(CreatePayload(100_000)))
                : Streamed(new MemoryStream(payload));
        });
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, gets);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
        Assert.Equal(finalLength, handle.BytesDownloaded);
        Assert.Equal(finalLength, handle.TotalBytes);
    }

    [Fact]
    public async Task KnownSizeWithoutRanges_DroppedConnection_DoesNotCountTheDroppedBytes()
    {
        var payload = CreatePayload(300_000);
        var gets = 0;
        var handle = await StartAsync("known.bin", request =>
        {
            var body = request.Method != HttpMethod.Head && Interlocked.Increment(ref gets) == 1
                ? new DroppingStream(payload[..200_000])
                : new MemoryStream(payload);
            var response = Streamed(body);
            response.Content.Headers.ContentLength = payload.Length;
            return response;
        });
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, gets);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
        Assert.Equal(payload.Length, handle.BytesDownloaded);
    }

    [Fact]
    public async Task RangeIgnored_StartsOverAsASingleStream()
    {
        var payload = CreatePayload(300_000);
        var handle = await StartAsync("ignored.bin", _ => Ranged(HttpStatusCode.OK, payload));
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(DownloadState.Completed, handle.State);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
        Assert.Equal(payload.Length, handle.BytesDownloaded);
        Assert.Single(handle.Chunks);
    }

    [Theory]
    [InlineData(1, 300_000)] // bytes from another offset than asked for
    [InlineData(0, 400_000)] // the file changed size since HEAD
    public async Task WrongContentRange_Fails(int shift, int reportedLength)
    {
        var payload = CreatePayload(300_000);
        var handle = await StartAsync("wrong-range.bin", request =>
        {
            if (request.Method == HttpMethod.Head)
                return Ranged(HttpStatusCode.OK, payload);
            var range = request.Headers.Range!.Ranges.Single();
            var (from, to) = ((int)range.From!.Value, (int)range.To!.Value);
            var response = Ranged(HttpStatusCode.PartialContent, payload[from..(to + 1)]);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from + shift, to + shift, reportedLength);
            return response;
        });
        await Record.ExceptionAsync(() => handle.Completion.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(DownloadState.Failed, handle.State);
        Assert.False(File.Exists(handle.DestinationPath));
    }

    [Fact]
    public async Task EmptyRangeResponses_FailAfterTheRetryLimit()
    {
        var gets = 0;
        var handle = await StartAsync("empty.bin", request =>
        {
            if (request.Method == HttpMethod.Head)
                return Ranged(HttpStatusCode.OK, CreatePayload(1000));
            Interlocked.Increment(ref gets);
            return Ranged(HttpStatusCode.PartialContent, []);
        }, chunkCount: 1);
        await Record.ExceptionAsync(() => handle.Completion.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal(DownloadState.Failed, handle.State);
        Assert.Equal(3, gets); // the first attempt and two retries
    }

    [Fact]
    public async Task ShortRangeResponses_RequestTheRest()
    {
        var payload = CreatePayload(300_000);
        var handle = await StartAsync("short.bin", request =>
        {
            if (request.Method == HttpMethod.Head)
                return Ranged(HttpStatusCode.OK, payload);
            var range = request.Headers.Range!.Ranges.Single();
            var (from, to) = ((int)range.From!.Value, (int)range.To!.Value);
            return Ranged(HttpStatusCode.PartialContent, payload[from..Math.Min(to + 1, from + 10_000)]);
        });
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FileNameWithoutExtension_IsSavedAtTheRecordedPath()
    {
        var payload = CreatePayload(1000);
        var handle = await StartAsync("LICENSE", _ => Ranged(HttpStatusCode.OK, payload));
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var expected = Path.Combine(_tempDirectory, "LICENSE");
        Assert.Equal(expected, handle.DestinationPath);
        Assert.Equal(payload, await File.ReadAllBytesAsync(expected, TestContext.Current.CancellationToken));
        var record = Assert.Single(await new DownloadRepository(Path.Combine(_tempDirectory, "avadm.db")).GetAllAsync());
        Assert.Equal(expected, record.DestinationPath);
    }

    [Theory]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task HeadRefused_StillUsesRanges(HttpStatusCode refusal)
    {
        var payload = CreatePayload(300_000);
        var handle = await StartAsync("refused.bin", request =>
        {
            if (request.Method == HttpMethod.Head)
                return Ranged(refusal, new byte[14]);
            return Partial(request, payload);
        });
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(5, handle.Chunks.Count);
        Assert.Equal(payload.Length, handle.TotalBytes);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HeadAndRangesRefused_FallsBackToAPlainGet()
    {
        var payload = CreatePayload(1000);
        var handle = await StartAsync("plain.bin", request =>
            request.Method == HttpMethod.Head || request.Headers.Range is not null
                ? Ranged(HttpStatusCode.Forbidden, new byte[14])
                : Streamed(new MemoryStream(payload)));
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HeadRefusedAndServerBusy_IsRetried()
    {
        var payload = CreatePayload(300_000);
        var gets = 0;
        var handle = await StartAsync("busy.bin", request =>
        {
            if (request.Method == HttpMethod.Head)
                return Ranged(HttpStatusCode.MethodNotAllowed, []);
            return Interlocked.Increment(ref gets) == 1
                ? Ranged(HttpStatusCode.ServiceUnavailable, [])
                : Partial(request, payload);
        });
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(5, handle.Chunks.Count);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitingForTheSpeedLimit_IsNotAStall()
    {
        var payload = CreatePayload(320_000);
        var gets = 0;
        // Four connections share 100 KB/s, so each waits far longer than the timeout for its turn.
        var handle = await StartAsync("limited.bin", (request, _) =>
        {
            if (request.Method == HttpMethod.Head)
                return Task.FromResult(Ranged(HttpStatusCode.OK, payload));
            Interlocked.Increment(ref gets);
            return Task.FromResult(Partial(request, payload));
        }, chunkCount: 4, inactivityTimeout: TimeSpan.FromMilliseconds(300), speedLimit: 100_000);
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(4, gets);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BodyThatGoesSilent_IsStillAStall()
    {
        var payload = CreatePayload(300_000);
        var gets = 0;
        var handle = await StartAsync("silent-body.bin", request =>
        {
            var body = request.Method != HttpMethod.Head && Interlocked.Increment(ref gets) == 1
                ? new SilentStream(payload[..100_000])
                : new MemoryStream(payload);
            var response = Streamed(body);
            response.Content.Headers.ContentLength = payload.Length;
            return response;
        }, inactivityTimeout: TimeSpan.FromMilliseconds(300));
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, gets);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    /// <summary>A correct 206 for the request's range.</summary>
    private static HttpResponseMessage Partial(HttpRequestMessage request, byte[] payload)
    {
        var range = request.Headers.Range!.Ranges.Single();
        var (from, to) = ((int)range.From!.Value, (int)range.To!.Value);
        var response = Ranged(HttpStatusCode.PartialContent, payload[from..(to + 1)]);
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, payload.Length);
        return response;
    }

    [Theory]
    [InlineData(true)] // never answered
    [InlineData(false)] // connection dropped
    public async Task SizeCheckThatFails_IsRetried(bool hangs)
    {
        var payload = CreatePayload(1000);
        var heads = 0;
        var handle = await StartAsync("head.bin", async (request, ct) =>
        {
            if (request.Method == HttpMethod.Head && Interlocked.Increment(ref heads) == 1)
            {
                if (hangs)
                    await Task.Delay(Timeout.Infinite, ct);
                throw new HttpRequestException("connection dropped");
            }
            return Ranged(HttpStatusCode.OK, payload);
        }, inactivityTimeout: TimeSpan.FromMilliseconds(200));
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, heads);
        Assert.Equal(payload, await File.ReadAllBytesAsync(handle.DestinationPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ServerThatNeverAnswers_FailsInsteadOfRunningForever()
    {
        var handle = await StartAsync("silent.bin", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }, inactivityTimeout: TimeSpan.FromMilliseconds(200));
        await Record.ExceptionAsync(() => handle.Completion.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(DownloadState.Failed, handle.State);
    }

    [Fact]
    public async Task CancellingDuringTheSizeCheck_IsNotRetried()
    {
        var requests = 0;
        var handle = await StartAsync("cancel.bin", async (_, ct) =>
        {
            Interlocked.Increment(ref requests);
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        while (Volatile.Read(ref requests) == 0)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        handle.Cancel();
        await Record.ExceptionAsync(() => handle.Completion.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal(DownloadState.Cancelled, handle.State);
        Assert.Equal(1, requests);
    }

    private static HttpResponseMessage Ranged(HttpStatusCode status, byte[] body)
    {
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
        response.Content.Headers.ContentLength = body.Length;
        response.Headers.AcceptRanges.Add("bytes");
        return response;
    }

    private Task<DownloadHandle> StartAsync(string fileName, Func<HttpRequestMessage, HttpResponseMessage> respond, int chunkCount = 5,
        TimeSpan? inactivityTimeout = null) =>
        StartAsync(fileName, (request, _) => Task.FromResult(respond(request)), chunkCount, inactivityTimeout);

    private async Task<DownloadHandle> StartAsync(
        string fileName, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, int chunkCount = 5,
        TimeSpan? inactivityTimeout = null, long? speedLimit = null)
    {
        var client = new HttpClient(new StubHandler(respond)) { Timeout = Timeout.InfiniteTimeSpan };
        var manager = new DownloadManager(client, new DownloadSettings
        {
            RepositoryPath = Path.Combine(_tempDirectory, "avadm.db"),
            DefaultDownloadDirectory = _tempDirectory,
            DefaultChunkCount = chunkCount,
            DefaultMaxRetryAttempts = 2,
            DefaultRetryBaseDelay = TimeSpan.Zero,
            DefaultInactivityTimeout = inactivityTimeout ?? TimeSpan.FromSeconds(5),
            DefaultAutoRetryAttempts = 0,
        });
        var added = await manager.AddDownloadAsync(new Uri("http://example.invalid/" + fileName), Path.Combine(_tempDirectory, fileName),
            new DownloadOptions { InitialSpeedLimitBytesPerSecond = speedLimit });
        Assert.True(added.Success, added.Error);
        return added.Handle!;
    }

    private static HttpResponseMessage Streamed(Stream body) => new(HttpStatusCode.OK) { Content = new UnsizedContent(body) };

    private static byte[] CreatePayload(int length)
    {
        var payload = new byte[length];
        for (var i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i % 251);
        return payload;
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDirectory, recursive: true); } catch (IOException) { }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    /// <summary>A body that reports no Content-Length unless the test sets one.</summary>
    private sealed class UnsizedContent(Stream body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => body.CopyToAsync(stream);
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(body);
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>Delivers its bytes, then never answers again.</summary>
    private sealed class SilentStream(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return read;
        }
    }

    /// <summary>Delivers its bytes, then fails like a dropped connection.</summary>
    private sealed class DroppingStream(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            return read > 0 ? read : throw new IOException("connection dropped");
        }
    }
}
