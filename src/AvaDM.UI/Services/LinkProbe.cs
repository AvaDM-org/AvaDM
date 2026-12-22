using System.Net;
using System.Net.Http.Headers;
using AvaDM.Core;

namespace AvaDM.UI.Services;

/// <summary>What a quick look at a link found: whether the server answered, how big the file is, whether it can be
/// resumed and - when the server says so - the file's real name (<see cref="FileName"/>, null when the response
/// gives nothing better than the link itself).</summary>
public sealed record ProbeResult(bool Ok, int? StatusCode, long? Size, bool AcceptsRanges, string? Error, string? FileName = null)
{
    /// <summary>The link no longer works: the server says the file is gone.</summary>
    public bool IsExpired => StatusCode is 404 or 410;

    /// <summary>"Link expired (404)", "Server answered 403 (Forbidden)", "Couldn't reach the server".</summary>
    public string Summary => Error ?? (Ok ? "OK" : "Unavailable");
}

/// <summary>
/// Probes a link for the Add download and Import downloads dialogs: a HEAD request, falling back to a one-byte ranged
/// GET for servers that refuse HEAD. Uses the app's shared <see cref="HttpClient"/> (which has an infinite timeout,
/// so each probe brings its own 10 second limit). Never throws: failures come back as a <see cref="ProbeResult"/>.
/// </summary>
/// <param name="client">The app's shared client.</param>
/// <param name="proxyFor">The proxy a link would go through, or null for none; lets a failure name the proxy.</param>
public sealed class LinkProbe(HttpClient client, Func<Uri, Uri?>? proxyFor = null)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<ProbeResult> ProbeAsync(Uri uri, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            using (var head = new HttpRequestMessage(HttpMethod.Head, uri))
            using (var response = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                if (response.IsSuccessStatusCode)
                    return FromHeaders(response, uri);

                // Many servers refuse HEAD; those get a one-byte ranged GET before the link is declared bad.
                if (response.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented
                    or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest))
                    return Failure(response.StatusCode);
            }

            using var get = new HttpRequestMessage(HttpMethod.Get, uri);
            get.Headers.Range = new RangeHeaderValue(0, 0);
            using var ranged = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!ranged.IsSuccessStatusCode)
                return Failure(ranged.StatusCode);

            if (ranged.StatusCode == HttpStatusCode.PartialContent)
            {
                var total = ranged.Content.Headers.ContentRange?.Length;
                return new ProbeResult(true, 206, total, true, null, FileNameFrom(ranged, uri));
            }

            return new ProbeResult(true, (int)ranged.StatusCode, ranged.Content.Headers.ContentLength, false, null, FileNameFrom(ranged, uri));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProbeResult(false, null, null, false, "The server didn't answer in time");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException)
        {
            return new ProbeResult(false, null, null, false, ProxyErrors.Describe(ex) ?? await DescribeUnreachableAsync(uri, ex));
        }
    }

    /// <summary>With a proxy in use the only connection made is the one to the proxy, so that is what failed.</summary>
    private async Task<string> DescribeUnreachableAsync(Uri uri, Exception ex)
    {
        if (proxyFor is not null && ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError }
            && await Task.Run(() => proxyFor(uri)) is { } proxy)
            return $"Couldn't reach the proxy ({proxy.Authority})";
        return "Couldn't reach the server";
    }

    private static ProbeResult FromHeaders(HttpResponseMessage response, Uri requested)
    {
        var ranges = response.Headers.AcceptRanges.Contains("bytes");
        var length = response.Content.Headers.ContentLength;
        return new ProbeResult(true, (int)response.StatusCode, length is > 0 ? length : null, ranges, null, FileNameFrom(response, requested));
    }

    /// <summary>The file name the server gives: <c>Content-Disposition</c>'s <c>filename*</c>, then its <c>filename</c>,
    /// then the last path segment of the URL the request was redirected to. Null when there is neither (the name from
    /// the requested link is then as good as it gets).</summary>
    internal static string? FileNameFrom(HttpResponseMessage response, Uri requested)
    {
        var disposition = response.Content.Headers.ContentDisposition;
        if ((Sanitize(disposition?.FileNameStar) ?? Sanitize(disposition?.FileName)) is { } fromHeader)
            return fromHeader;

        var final = response.RequestMessage?.RequestUri;
        if (final is null || final == requested)
            return null;

        var name = Downloader.SuggestFileName(final);
        return name == Downloader.SuggestFileName(requested) ? null : Sanitize(name);
    }

    /// <summary>A server-supplied name made safe to use as a single file name: quotes stripped, any directory part
    /// dropped and characters that are invalid on Windows or here removed. Null when nothing usable is left.</summary>
    internal static string? Sanitize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        name = name.Trim().Trim('"').Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var cleaned = new string(name.Where(c => !InvalidChars.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return cleaned.Length == 0 || cleaned == ".." ? null : cleaned;
    }

    private static readonly HashSet<char> InvalidChars =
    [
        .. Path.GetInvalidFileNameChars(), '<', '>', ':', '"', '/', '\\', '|', '?', '*',
        .. Enumerable.Range(0, 32).Select(i => (char)i),
    ];

    private static ProbeResult Failure(HttpStatusCode status)
    {
        var code = (int)status;
        var text = status switch
        {
            HttpStatusCode.ProxyAuthenticationRequired => ProxyErrors.LoginRefused,
            HttpStatusCode.NotFound or HttpStatusCode.Gone => $"Link expired ({code})",
            _ => $"Server answered {code} ({status})",
        };
        return new ProbeResult(false, code, null, false, text);
    }
}
