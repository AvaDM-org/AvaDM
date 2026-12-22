using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Styling;

namespace AvaDM.UI.Theming;

/// <summary>A theme file (docs/DESIGN.md section 7): metadata plus one #AARRGGBB color per token.
/// Themes are data only - they never carry code.</summary>
public sealed class ThemeDefinition
{
    /// <summary>Every token a theme must define (DESIGN.md section 3). A missing or unparsable one
    /// falls back to the built-in Dark glass value for that token.</summary>
    public static readonly string[] TokenNames =
    [
        "Glass", "Edge", "Fg", "Fg2", "Fg3", "Hair", "Line", "LineStrong", "Field", "Surface", "Sel", "Hover",
        "Bar", "Panel", "Track", "Accent", "OnAccent", "Ok", "Warn", "Bad", "Menu", "Scrim",
    ];

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required bool IsDark { get; init; }
    public required IReadOnlyDictionary<string, Color> Colors { get; init; }
    /// <summary>Opaque replacement for Glass when the window has no OS transparency.</summary>
    public required Color SolidGlass { get; init; }
    public bool IsBuiltIn { get; init; }
    /// <summary>Tokens that were missing or invalid in the file and came from the fallback theme.</summary>
    public IReadOnlyList<string> FallbackTokens { get; init; } = [];

    /// <summary>The file a user theme was loaded from; null for built-in themes and ones not saved yet.</summary>
    public string? SourcePath { get; init; }

    public ThemeVariant Variant => IsDark ? ThemeVariant.Dark : ThemeVariant.Light;

    /// <summary>Parses a theme JSON. Throws <see cref="FormatException"/> when the file isn't a theme at
    /// all (bad JSON, no id/name, unknown variant); individual bad tokens fall back to <paramref name="fallback"/>.</summary>
    public static ThemeDefinition Parse(string json, ThemeDefinition? fallback, bool builtIn = false, string? sourcePath = null)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new FormatException("Not a valid theme file: " + e.Message, e); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("Not a theme file.");

            string? Str(JsonElement e, string name) =>
                e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

            var id = Str(root, "id");
            var name = Str(root, "name");
            var variant = Str(root, "variant");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                throw new FormatException("A theme needs an id and a name.");
            if (variant is not ("Dark" or "Light"))
                throw new FormatException("A theme's variant must be Dark or Light.");

            var colors = new Dictionary<string, Color>();
            var missing = new List<string>();
            root.TryGetProperty("colors", out var colorsEl);
            foreach (var token in TokenNames)
            {
                var text = colorsEl.ValueKind == JsonValueKind.Object ? Str(colorsEl, token) : null;
                if (text is not null && Color.TryParse(text, out var c))
                    colors[token] = c;
                else
                {
                    missing.Add(token);
                    if (fallback is not null) colors[token] = fallback.Colors[token];
                    else throw new FormatException($"Theme token '{token}' is missing or not a #AARRGGBB color.");
                }
            }

            Color solid;
            var solidText = root.TryGetProperty("solidFallback", out var sf) && sf.ValueKind == JsonValueKind.Object ? Str(sf, "Glass") : null;
            if (solidText is not null && Color.TryParse(solidText, out var sc)) solid = sc;
            else
            {
                // No usable solid value: composite Glass over white (light) or black (dark) so it is opaque.
                solid = Composite(colors["Glass"], variant == "Light" ? Avalonia.Media.Colors.White : Avalonia.Media.Colors.Black);
            }

            return new ThemeDefinition
            {
                Id = id!, Name = name!, IsDark = variant == "Dark", Colors = colors, SolidGlass = solid,
                IsBuiltIn = builtIn, FallbackTokens = missing, SourcePath = sourcePath,
            };
        }
    }

    /// <summary>The same theme, not saved yet, under another id (and so another file).</summary>
    public ThemeDefinition WithId(string id) =>
        new() { Id = id, Name = Name, IsDark = IsDark, Colors = Colors, SolidGlass = SolidGlass };

    /// <summary>This theme as a theme file: every token in a fixed order, colours as #AARRGGBB.</summary>
    public string Serialize()
    {
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        using (var json = new Utf8JsonWriter(stream, options))
        {
            json.WriteStartObject();
            json.WriteNumber("formatVersion", 1);
            json.WriteString("id", Id);
            json.WriteString("name", Name);
            json.WriteString("variant", IsDark ? "Dark" : "Light");
            json.WriteStartObject("solidFallback");
            json.WriteString("Glass", Hex(SolidGlass));
            json.WriteEndObject();
            json.WriteStartObject("colors");
            foreach (var token in TokenNames) json.WriteString(token, Hex(Colors[token]));
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color Composite(Color top, Color bottom)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return Color.FromArgb(255, Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }
}
