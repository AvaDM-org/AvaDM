using System.Net;
using AvaDM.Core;
using Xunit;

namespace AvaDM.Core.Tests;

/// <summary>Issue #94: the size from HEAD must never be trusted over what the GET delivers.</summary>
public sealed class DownloaderSizeTests : IDisposable
{
    private readonly string _tempDirectory = Directory.CreateTempSubdirectory("avadm-size-tests-").FullName;

    [Fact]
    public async Task FailedHead_DownloadsTheWholeGetBody()
    {
        var payload = CreatePayload(300_000);
        var handler = new StubHandler(
            head: () => Response(HttpStatusCode.NotFound, "404 Not Found\n"u8.ToArray()),
            get: () => Response(HttpStatusCode.OK, payload));
        var destination = Path.Combine(_tempDirectory, "failed-head.bin");

        var handle = await StartAsync(handler, destination);
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DownloadState.Completed, handle.State);
        Assert.Equal(payload, await File.ReadAllBytesAsync(destination));
    }

    [Fact]
    public async Task NoRanges_GetLongerThanHead_FailsAndKeepsNoTruncatedFile()
    {
        var handler = new StubHandler(
            head: () => Response(HttpStatusCode.OK, new byte[14]),
            get: () => Response(HttpStatusCode.OK, CreatePayload(300_000)));
        var destination = Path.Combine(_tempDirectory, "longer.bin");

        var handle = await StartAsync(handler, destination);
        await Record.ExceptionAsync(() => handle.Completion.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(DownloadState.Failed, handle.State);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task NoRanges_GetWithoutLengthOverrunningHead_Fails()
    {
        var handler = new StubHandler(
            head: () => Response(HttpStatusCode.OK, new byte[14]),
            get: () => Response(HttpStatusCode.OK, CreatePayload(300_000), omitLength: true));
        var destination = Path.Combine(_tempDirectory, "overrun.bin");

        var handle = await StartAsync(handler, destination);
        await Record.ExceptionAsync(() => handle.Completion.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(DownloadState.Failed, handle.State);
        Assert.False(File.Exists(destination));
    }

    private async Task<DownloadHandle> StartAsync(StubHandler handler, string destination)
    {
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var manager = new DownloadManager(client, new DownloadSettings
        {
            RepositoryPath = Path.Combine(_tempDirectory, "avadm.db"),
            DefaultDownloadDirectory = _tempDirectory,
            DefaultMaxRetryAttempts = 1,
            DefaultRetryBaseDelay = TimeSpan.Zero,
            DefaultInactivityTimeout = TimeSpan.FromSeconds(5),
            DefaultAutoRetryAttempts = 0,
        });
        var added = await manager.AddDownloadAsync(new Uri("http://example.invalid/file.bin"), destination);
        Assert.True(added.Success, added.Error);
        return added.Handle!;
    }

    private static HttpResponseMessage Response(HttpStatusCode status, byte[] body, bool omitLength = false)
    {
        HttpContent content = omitLength
            ? new StreamContent(new MemoryStream(body))
            : new ByteArrayContent(body);
        if (!omitLength)
            content.Headers.ContentLength = body.Length;
        return new HttpResponseMessage(status) { Content = content };
    }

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

    private sealed class StubHandler(Func<HttpResponseMessage> head, Func<HttpResponseMessage> get) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.Method == HttpMethod.Head ? head() : get());
    }
}
