using System.Net;
using System.Net.Http.Headers;

namespace AvaDM.UI.Services;

/// <summary>What a quick look at a link found: whether the server answered, how big the file is and whether it can be resumed.</summary>
public sealed record ProbeResult(bool Ok, int? StatusCode, long? Size, bool AcceptsRanges, string? Error)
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
public sealed class LinkProbe(HttpClient client)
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
                    return FromHeaders(response);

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
                return new ProbeResult(true, 206, total, true, null);
            }

            return new ProbeResult(true, (int)ranged.StatusCode, ranged.Content.Headers.ContentLength, false, null);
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
            return new ProbeResult(false, null, null, false, "Couldn't reach the server");
        }
    }

    private static ProbeResult FromHeaders(HttpResponseMessage response)
    {
        var ranges = response.Headers.AcceptRanges.Contains("bytes");
        var length = response.Content.Headers.ContentLength;
        return new ProbeResult(true, (int)response.StatusCode, length is > 0 ? length : null, ranges, null);
    }

    private static ProbeResult Failure(HttpStatusCode status)
    {
        var code = (int)status;
        var text = status switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Gone => $"Link expired ({code})",
            _ => $"Server answered {code} ({status})",
        };
        return new ProbeResult(false, code, null, false, text);
    }
}
