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
}
