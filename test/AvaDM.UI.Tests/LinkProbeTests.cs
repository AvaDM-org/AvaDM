using System.Net;
using AvaDM.Core;
using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class LinkProbeTests : IDisposable
{
    private readonly HttpListener _listener;
    private readonly Uri _baseUri;
    private readonly HttpClient _client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public LinkProbeTests()
    {
        int port;
        while (true)
        {
            port = Random.Shared.Next(41000, 49000);
            // A new one for each attempt: a Start() that fails because the port is taken also disposes the listener.
            _listener = new HttpListener();
            try
            {
                _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                _listener.Start();
                break;
            }
            catch (HttpListenerException) { }
        }

        _baseUri = new Uri($"http://127.0.0.1:{port}/");
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                try { Handle(await _listener.GetContextAsync()); }
                catch (Exception) { }
            }
        });
    }

    private static void Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        var response = ctx.Response;
        switch (path)
        {
            case "/file.bin":
                response.AddHeader("Accept-Ranges", "bytes");
                response.ContentLength64 = 1234;
                if (ctx.Request.HttpMethod != "HEAD") response.OutputStream.Write(new byte[1234]);
                break;
            case "/norange.bin":
                response.ContentLength64 = 99;
                if (ctx.Request.HttpMethod != "HEAD") response.OutputStream.Write(new byte[99]);
                break;
            case "/nohead.bin":
                if (ctx.Request.HttpMethod == "HEAD") { response.StatusCode = 405; break; }
                response.StatusCode = 206;
                response.AddHeader("Content-Range", "bytes 0-0/5000");
                response.ContentLength64 = 1;
                response.OutputStream.Write(new byte[1]);
                break;
            case "/get":
                response.AddHeader("Content-Disposition", "attachment; filename=\"report 2026.pdf\"");
                response.ContentLength64 = 10;
                if (ctx.Request.HttpMethod != "HEAD") response.OutputStream.Write(new byte[10]);
                break;
            case "/encoded":
                response.AddHeader("Content-Disposition", "attachment; filename=\"fallback.pdf\"; filename*=UTF-8''r%C3%A9sum%C3%A9.pdf");
                response.ContentLength64 = 10;
                if (ctx.Request.HttpMethod != "HEAD") response.OutputStream.Write(new byte[10]);
                break;
            case "/traversal":
                response.AddHeader("Content-Disposition", "attachment; filename=\"../../etc/passwd\"");
                response.ContentLength64 = 10;
                if (ctx.Request.HttpMethod != "HEAD") response.OutputStream.Write(new byte[10]);
                break;
            case "/redirect":
                response.StatusCode = 302;
                response.AddHeader("Location", "/files/real-name.zip");
                break;
            case "/files/real-name.zip":
                response.ContentLength64 = 42;
                if (ctx.Request.HttpMethod != "HEAD") response.OutputStream.Write(new byte[42]);
                break;
            case "/nohead-named":
                if (ctx.Request.HttpMethod == "HEAD") { response.StatusCode = 405; break; }
                response.StatusCode = 206;
                response.AddHeader("Content-Disposition", "attachment; filename=\"from-get.iso\"");
                response.AddHeader("Content-Range", "bytes 0-0/5000");
                response.ContentLength64 = 1;
                response.OutputStream.Write(new byte[1]);
                break;
            default:
                response.StatusCode = 404;
                break;
        }

        response.Close();
    }

    public void Dispose()
    {
        _listener.Stop();
        _client.Dispose();
    }

    [Fact]
    public async Task Probe_ReportsSizeAndResumeSupport()
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri(_baseUri, "file.bin"), TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal(1234, result.Size);
        Assert.True(result.AcceptsRanges);
    }

    [Fact]
    public async Task Probe_WithoutAcceptRanges_SaysItCannotBeResumed()
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri(_baseUri, "norange.bin"), TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.False(result.AcceptsRanges);
    }

    [Fact]
    public async Task Probe_FallsBackToARangedGetWhenHeadIsRefused()
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri(_baseUri, "nohead.bin"), TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal(5000, result.Size);
        Assert.True(result.AcceptsRanges);
    }

    [Fact]
    public async Task Probe_A404IsAnExpiredLink()
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri(_baseUri, "gone.bin"), TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.True(result.IsExpired);
        Assert.Equal("Link expired (404)", result.Summary);
    }

    [Fact]
    public async Task Probe_UnreachableHost_ReturnsAFailureInsteadOfThrowing()
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri("http://127.0.0.1:1/x"), TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Null(result.StatusCode);
    }

    [Theory]
    [InlineData("get", "report 2026.pdf")]
    [InlineData("encoded", "résumé.pdf")]
    [InlineData("redirect", "real-name.zip")]
    [InlineData("traversal", "passwd")]
    [InlineData("nohead-named", "from-get.iso")]
    public async Task Probe_ReadsTheFileNameTheServerGives(string path, string expected)
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri(_baseUri, path), TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal(expected, result.FileName);
    }

    [Fact]
    public async Task Probe_WithoutDispositionOrRedirect_GivesNoFileName()
    {
        var result = await new LinkProbe(_client).ProbeAsync(new Uri(_baseUri, "file.bin"), TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Null(result.FileName);
    }

    [Theory]
    [InlineData("\"a.txt\"", "a.txt")]
    [InlineData("C:\\x\\y.txt", "y.txt")]
    [InlineData("a<b>.txt", "ab.txt")]
    [InlineData("name.", "name")]
    [InlineData("..", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Sanitize_LeavesASafeFileNameOrNothing(string? name, string? expected) =>
        Assert.Equal(expected, LinkProbe.Sanitize(name));
}

public sealed class QueueTextTests
{
    [Theory]
    [InlineData(QueueDays.Weekdays, "Mon–Fri")]
    [InlineData(QueueDays.Weekends, "Sat, Sun")]
    [InlineData(QueueDays.Everyday, "Every day")]
    [InlineData(QueueDays.Monday | QueueDays.Wednesday | QueueDays.Friday, "Mon, Wed, Fri")]
    [InlineData(QueueDays.None, "")]
    public void DaysText_UsesShortNamesAndRanges(QueueDays days, string expected) =>
        Assert.Equal(expected, QueueText.DaysText(days));

    [Fact]
    public void Describe_ShowsScheduleOrState()
    {
        var main = new QueueRecord(QueueRecord.MainQueueId, "Main queue", true, true, QueueDays.None, null, null, null, QueueFinishedAction.DoNothing, 0);
        var night = new QueueRecord(Guid.NewGuid(), "Night", true, false, QueueDays.Weekdays, new TimeOnly(1, 0), new TimeOnly(6, 0), null, QueueFinishedAction.DoNothing, 1);
        var off = night with { Enabled = false };

        Assert.Equal("always on", QueueText.Describe(main));
        Assert.Equal("Mon–Fri, 01:00–06:00", QueueText.Describe(night));
        Assert.Equal("off", QueueText.Describe(off));
        Assert.Equal("no schedule", QueueText.Describe(night with { Days = QueueDays.None }));
    }
}

public sealed class LinkExtractorTests
{
    [Fact]
    public void Extract_FindsLinksInsideProse_TrimsPunctuationAndDeduplicates()
    {
        const string text = "Grab https://example.com/a.iso, then (https://example.com/b.zip). Again: https://example.com/a.iso!";

        var links = LinkExtractor.Extract(text);

        Assert.Equal(["https://example.com/a.iso", "https://example.com/b.zip"], links.Select(l => l.AbsoluteUri));
    }

    [Fact]
    public void Extract_ReadsLinksOutOfAMetalinkFile()
    {
        const string xml = """<metalink><file name="x"><resources><url type="http">http://mirror.example.org/x.iso</url></resources></file></metalink>""";

        Assert.Single(LinkExtractor.Extract(xml), l => l.Host == "mirror.example.org");
    }

    [Fact]
    public void ExtractFromHtml_FindsLinksInAttributesOfSelectedButtons_DecodingEntities()
    {
        const string html = """
            <button data-url="https://example.com/a.zip">A</button>
            <a class="btn" href='https://example.com/get?id=1&amp;x=2'>B</a>
            <form><button formaction=https://example.com/c.iso>C</button></form>
            <span onclick="location.href='https://example.com/d.bin'">D</span>
            <a href="https://example.com/a.zip">A again</a>
            """;

        var links = LinkExtractor.ExtractFromHtml(html);

        Assert.Equal(
            ["https://example.com/a.zip", "https://example.com/get?id=1&x=2", "https://example.com/c.iso", "https://example.com/d.bin"],
            links.Select(l => l.AbsoluteUri));
    }

    [Fact]
    public void ExtractFromHtml_FindsLinksInABrowserFragmentWithAMetaPrefix()
    {
        const string html = """<meta http-equiv="content-type" content="text/html; charset=utf-8"><div class="row"> <a class="btn" data-ep-link="1" href="https://dl.example.com/S01E01.mkv?userid=1&amp;md5=abc" rel="nofollow"> <i class="fas fa-link"></i> Episode 1 </a></div>""";

        Assert.Equal(["https://dl.example.com/S01E01.mkv?userid=1&md5=abc"], LinkExtractor.ExtractFromHtml(html).Select(l => l.AbsoluteUri));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ftp://example.com/x file:///home/me/x.iso no links here")]
    public void Extract_IgnoresTextWithoutHttpLinks(string? text) => Assert.Empty(LinkExtractor.Extract(text));
}
