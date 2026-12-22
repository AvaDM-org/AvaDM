using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace AvaDM.Core.Tests;

/// <summary>Every kind of download against a server that keeps dropping connections, while it is paused and resumed at
/// random moments: the finished file must still be the exact file.</summary>
public sealed class DownloaderUnreliableServerTests : IDisposable
{
    public enum Kind { Ranged, NoRanges, NoSize }

    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-unreliable-").FullName;

    public static TheoryData<Kind, int> Cases()
    {
        var cases = new TheoryData<Kind, int>();
        foreach (var kind in Enum.GetValues<Kind>())
            for (var seed = 1; seed <= 8; seed++)
                cases.Add(kind, seed);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task FinishedFile_IsExactlyTheServersFile(Kind kind, int seed)
    {
        var ct = TestContext.Current.CancellationToken;
        var content = new byte[1_000_003];
        new Random(seed).NextBytes(content);
        using var client = new HttpClient(new UnreliableServer(content, kind, seed));
        var settings = new DownloadSettings { DefaultMaxRetryAttempts = 200, DefaultRetryBaseDelay = TimeSpan.FromTicks(1) };
        var path = Path.Combine(_dir, $"{kind}-{seed}.bin");

        var handle = new Downloader(client, settings).StartDownload(new Uri("http://example.test/file.bin"), path, new DownloadOptions { ChunkCount = 4 });
        var random = new Random(seed * 31);
        for (var i = 0; i < 5 && !handle.Completion.IsCompleted; i++)
        {
            await Task.Delay(random.Next(1, 8), ct);
            handle.Pause();
            await Task.Delay(random.Next(1, 4), ct);
            handle.Resume();
        }
        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(30), ct);

        Assert.Equal(DownloadState.Completed, handle.State);
        Assert.Equal(content.Length, handle.BytesDownloaded);
        var written = await File.ReadAllBytesAsync(path, ct);
        Assert.True(content.AsSpan().SequenceEqual(written), "The file differs from the server's.");
        Assert.False(File.Exists(path + ".avadm"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class UnreliableServer(byte[] content, Kind kind, int seed) : HttpMessageHandler
    {
        private readonly Random _random = new(seed);

        private int Next(int max)
        {
            lock (_random)
                return _random.Next(max);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                if (kind == Kind.NoSize)
                    head.Content = new StreamContent(new NoLength());
                else
                    head.Content.Headers.ContentLength = content.Length;
                if (kind == Kind.Ranged)
                    head.Headers.AcceptRanges.Add("bytes");
                return Task.FromResult(head);
            }

            if (Next(6) == 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            long from = 0, to = content.Length - 1;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (kind == Kind.Ranged)
            {
                var range = request.Headers.Range!.Ranges.Single();
                (from, to) = (range.From!.Value, range.To!.Value);
                response.StatusCode = HttpStatusCode.PartialContent;
            }

            // One in three bodies is whole; the others break off, or (ranged only) end early without an error. With no
            // size given an early end can't be told from the real one, so there it always breaks off.
            var length = (int)(to - from + 1);
            var served = Next(3) == 0 ? length : Next(length);
            var breaks = served < length && (kind != Kind.Ranged || Next(2) == 0);
            response.Content = new StreamContent(new Body(content.AsMemory((int)from, served), breaks, () => 1 + Next(40_000)));
            if (kind == Kind.Ranged)
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
            return Task.FromResult(response);
        }
    }

    private class NoLength : MemoryStream
    {
        public override bool CanSeek => false;
    }

    private sealed class Body(ReadOnlyMemory<byte> bytes, bool breaks, Func<int> pieceSize) : NoLength
    {
        private int _position;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var count = Math.Min(Math.Min(buffer.Length, bytes.Length - _position), pieceSize());
            if (count == 0 && breaks)
                throw new IOException("Connection reset.");
            bytes.Slice(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
