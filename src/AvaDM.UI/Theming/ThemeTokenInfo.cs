namespace AvaDM.UI.Theming;

/// <summary>A theme colour as the theme designer names it: the token, a plain name and where it shows up.</summary>
public sealed record ThemeTokenInfo(string Token, string Name, string Where);

public sealed record ThemeTokenGroup(string Title, IReadOnlyList<ThemeTokenInfo> Tokens);

public static class ThemeTokens
{
    /// <summary>Not a colour token of its own: the theme's <c>solidFallback.Glass</c>, the window with no glass effect.</summary>
    public const string Solid = "Solid";

    public static readonly IReadOnlyList<ThemeTokenGroup> Groups =
    [
        new("ACCENT AND STATUS",
        [
            new("Accent", "Accent", "Main buttons, progress bars and selection marks"),
            new("OnAccent", "Text on accent", "Text and icons on the main buttons"),
            new("Ok", "Completed", "Finished downloads"),
            new("Warn", "Paused and warnings", "Paused downloads and warnings"),
            new("Bad", "Failed and delete", "Errors and delete buttons"),
        ]),
        new("WINDOW",
        [
            new(Solid, "Window", "The window when the glass effect is off"),
            new("Glass", "Glass window", "The window with the glass effect. Lower opacity lets more of the desktop through"),
            new("Edge", "Window edge", "The thin outline around the window"),
            new("Bar", "Bars", "Top bar and status bar"),
            new("Panel", "Panels", "Detail panel and the settings menu"),
        ]),
        new("TEXT",
        [
            new("Fg", "Text", "Names, titles and values"),
            new("Fg2", "Secondary text", "Descriptions, icons and quieter values"),
            new("Fg3", "Helper text", "Column headings, paths and hints"),
        ]),
        new("CONTROLS",
        [
            new("Surface", "Buttons", "Buttons, file tiles and settings groups"),
            new("Field", "Fields", "Text fields and choice groups"),
            new("Track", "Progress track", "The empty part of a progress bar, and switches that are off"),
            new("Hover", "Hovered row", "A row or menu item under the pointer"),
            new("Sel", "Selected row", "Selected rows and list items"),
        ]),
        new("LINES",
        [
            new("Hair", "Dividers", "Thin lines between bars, panels and rows"),
            new("Line", "Borders", "Outlines of buttons, fields and menus"),
            new("LineStrong", "Strong borders", "Checkbox outlines"),
        ]),
        new("OVERLAYS",
        [
            new("Menu", "Menus and dialogs", "Menus, dialogs and notices"),
            new("Scrim", "Dialog backdrop", "Covers the window behind a dialog"),
        ]),
    ];

    public static ThemeTokenInfo Find(string token) => Groups.SelectMany(g => g.Tokens).First(t => t.Token == token);
}
