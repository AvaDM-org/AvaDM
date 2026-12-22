using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Serilog;

namespace AvaDM.UI.Theming;

/// <summary>
/// Owns the available themes and applies one by writing its tokens into the application's
/// resources under the same keys the built-in DarkGlass/Frost dictionaries define
/// (<c>Fg</c> brush + <c>FgColor</c> color, and so on), so every <c>DynamicResource</c> repaints
/// instantly. Glass is just one of those tokens: with the effect off (or when the OS gives no
/// transparency) it is swapped for the theme's opaque <c>solidFallback.Glass</c>.
/// </summary>
public sealed class ThemeManager
{
    public const string DefaultThemeId = "dark-glass";
    private static readonly string[] BuiltInFiles = ["dark-glass.theme.json", "frost.theme.json", "cherry-dark.theme.json", "grape-dark.theme.json"];

    private readonly Application _app;
    private readonly string? _userThemesDirectory;
    private readonly Func<string, string> _readBuiltIn;
    private readonly List<ThemeDefinition> _themes = [];
    private double _glassStrength = 1;
    private bool _osTransparency = true;

    /// <param name="readBuiltIn">Reads a built-in theme file by name; null = the app's embedded assets (tests pass their own).</param>
    public ThemeManager(Application app, string? userThemesDirectory, Func<string, string>? readBuiltIn = null)
    {
        _app = app;
        _readBuiltIn = readBuiltIn ?? ReadAsset;
        _userThemesDirectory = userThemesDirectory;
        Reload();
        Current = Find(DefaultThemeId) ?? _themes[0];
    }

    public IReadOnlyList<ThemeDefinition> Themes => _themes;

    /// <summary>Folder user themes are loaded from and imported into.</summary>
    public string? UserThemesDirectory => _userThemesDirectory;
    public ThemeDefinition Current { get; private set; }

    /// <summary>The user's Glass effect setting: 0 = the theme's solid look, 1 = its full translucent Glass.</summary>
    public double GlassStrength => _glassStrength;

    /// <summary>True when the window should draw the translucent Glass token (setting on and the OS
    /// actually provides transparency); false means the solid look.</summary>
    /// <summary>Whether the OS gives the window any transparency (<c>ActualTransparencyLevel</c> is not None).</summary>
    public bool OsTransparency => _osTransparency;

    public bool IsGlassActive => _glassStrength > 0 && _osTransparency;

    public event Action? Changed;

    public ThemeDefinition? Find(string? id) => _themes.FirstOrDefault(t => t.Id == id);

    /// <summary>Re-reads the built-in themes and the user themes folder.</summary>
    public void Reload()
    {
        _themes.Clear();
        ThemeDefinition? dark = null;
        foreach (var file in BuiltInFiles)
        {
            var theme = ThemeDefinition.Parse(_readBuiltIn(file), dark, builtIn: true);
            dark ??= theme;
            _themes.Add(theme);
        }

        if (_userThemesDirectory is not null && Directory.Exists(_userThemesDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(_userThemesDirectory, "*.json").Order())
            {
                try
                {
                    var theme = ThemeDefinition.Parse(File.ReadAllText(path), dark, sourcePath: path);
                    if (_themes.All(t => t.Id != theme.Id)) _themes.Add(theme);
                }
                catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
                {
                    Log.Warning(e, "Ignoring theme file {Path}", path);
                }
            }
        }
    }

    /// <summary>Validates and copies a theme file into the user themes folder, then loads it.</summary>
    public ThemeDefinition Import(string sourcePath)
    {
        var json = File.ReadAllText(sourcePath);
        var theme = ThemeDefinition.Parse(json, Find(DefaultThemeId));
        if (_themes.Any(t => t.IsBuiltIn && t.Id == theme.Id)) throw new FormatException("That theme id is used by a built-in theme.");
        return Write(theme.Id, json) ?? theme;
    }

    /// <summary>Writes a user theme to its file (a new one gets a file named after its id) and reloads the list.</summary>
    public ThemeDefinition Save(ThemeDefinition theme)
    {
        if (_themes.Any(t => t.IsBuiltIn && t.Id == theme.Id)) throw new FormatException("That theme id is used by a built-in theme.");
        return Write(theme.Id, theme.Serialize()) ?? theme;
    }

    /// <summary>Deletes a user theme's file. When it was the current theme, the default one is applied.</summary>
    public void Remove(ThemeDefinition theme)
    {
        if (theme.IsBuiltIn) throw new InvalidOperationException("A built-in theme can't be removed.");
        if (theme.SourcePath is { } path) File.Delete(path);
        Reload();
        if (Current.Id == theme.Id) Apply(Find(DefaultThemeId)!);
        else Changed?.Invoke();
    }

    /// <summary>An id made from <paramref name="name"/> that no loaded theme uses ("ocean", "ocean-2", ...).</summary>
    public string UniqueId(string name)
    {
        var slug = string.Join('-', new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length > 60) slug = slug[..60];
        if (slug.Length == 0) slug = "theme";
        var id = slug;
        for (var n = 2; Find(id) is not null; n++) id = $"{slug}-{n}";
        return id;
    }

    /// <summary>Writes through a temporary file, so a failed write never leaves half a theme. A theme that is
    /// already loaded keeps its file; otherwise two files would claim the same id and the older one could win.</summary>
    private ThemeDefinition? Write(string id, string json)
    {
        if (_userThemesDirectory is null) throw new IOException("No themes folder is available.");
        Directory.CreateDirectory(_userThemesDirectory);
        var path = Find(id)?.SourcePath ?? FreePath(id);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
        Reload();
        return Find(id);
    }

    private string FreePath(string id)
    {
        var name = new string(id.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(60).ToArray());
        if (name.Length == 0) name = "theme";
        var path = Path.Combine(_userThemesDirectory!, name + ".json");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(_userThemesDirectory!, $"{name}-{n}.json");
        return path;
    }

    private static string ReadAsset(string file)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://AvaDM.UI/Assets/Themes/{file}"));
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public void Apply(ThemeDefinition theme)
    {
        Current = theme;
        Publish();
    }

    /// <summary>Glass effect setting plus what the OS reports (<c>false</c> when
    /// <c>ActualTransparencyLevel</c> came back as None).</summary>
    public void SetGlass(double strength, bool osTransparency)
    {
        strength = Math.Clamp(strength, 0, 1);
        if (_glassStrength == strength && _osTransparency == osTransparency)
            return;

        _glassStrength = strength;
        _osTransparency = osTransparency;
        Publish();
    }

    /// <summary>The window colour for a glass strength: the theme's solid colour at 0, its translucent
    /// Glass at 1, a straight per-channel blend between. Never more transparent than the theme defines.</summary>
    public static Color BlendGlass(Color glass, Color solid, double strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * strength);
        return Color.FromArgb(Mix(solid.A, glass.A), Mix(solid.R, glass.R), Mix(solid.G, glass.G), Mix(solid.B, glass.B));
    }

    private void Publish()
    {
        var res = _app.Resources;
        foreach (var (token, color) in Current.Colors)
        {
            var effective = token == "Glass" ? BlendGlass(color, Current.SolidGlass, _osTransparency ? _glassStrength : 0) : color;
            res[token + "Color"] = effective;
            res[token] = new SolidColorBrush(effective);
        }

        // Always-opaque variant for surfaces that must not show the desktop (dialog bodies on a
        // transparent window, the bar behind caption buttons).
        res["SolidGlassColor"] = Current.SolidGlass;
        res["SolidGlass"] = new SolidColorBrush(Current.SolidGlass);
        res["IsGlassActive"] = IsGlassActive;
        _app.RequestedThemeVariant = Current.Variant;
        Changed?.Invoke();
    }
}
