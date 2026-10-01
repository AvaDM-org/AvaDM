using System.Net;
using System.Text.RegularExpressions;

namespace AvaDM.UI.Services;

/// <summary>Pulls download links out of arbitrary dropped text, a <c>text/uri-list</c>, a browser's link text or a metalink file
/// (where the links sit inside XML). Unlike <see cref="BulkImportParser"/>, which reads one link per line from a list file, this
/// finds http(s) URLs anywhere in the text.</summary>
public static partial class LinkExtractor
{
    [GeneratedRegex(@"https?://[^\s""'<>\]\)]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();

    public static IReadOnlyList<Uri> Extract(string? text)
    {
        var links = new List<Uri>();
        if (string.IsNullOrWhiteSpace(text))
            return links;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in UrlPattern().Matches(text))
        {
            var candidate = match.Value.TrimEnd('.', ',', ';', ':', '!', '?');
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                && seen.Add(uri.AbsoluteUri))
            {
                links.Add(uri);
            }
        }

        return links;
    }

    /// <summary>Like <see cref="Extract"/> for a dragged or copied HTML fragment. A selection of buttons or anchors puts only their
    /// labels in the plain-text flavour; the links live in attributes (<c>href</c>, <c>data-url</c>, <c>formaction</c>, an
    /// <c>onclick</c> handler, ...). Decoding the entities first (<c>&amp;amp;</c> in a query string) lets the same pattern find a
    /// link wherever the markup holds it, since it stops at the quote or angle bracket around it.</summary>
    public static IReadOnlyList<Uri> ExtractFromHtml(string? html) =>
        string.IsNullOrWhiteSpace(html) ? [] : Extract(WebUtility.HtmlDecode(html));
}
