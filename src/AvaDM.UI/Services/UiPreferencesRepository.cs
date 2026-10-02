using Dapper;
using Microsoft.Data.Sqlite;

namespace AvaDM.UI.Services;

/// <summary>
/// Dapper + <c>Microsoft.Data.Sqlite</c> key/value store for UI-only preferences (currently just
/// the theme-variant choice), persisted in the same SQLite file as <c>AvaDM.Core</c>'s download
/// index (<c>DownloadSettings.GetResolvedRepositoryPath()</c>). Mirrors
/// <see cref="AvaDM.Core.DownloadRepository"/>'s connection/initialization pattern exactly so the
/// two repositories behave consistently against the same file.
/// </summary>
public sealed class UiPreferencesRepository(string dbPath)
{
    public const string ThemeVariantKey = "ThemeVariant";
    /// <summary>Id of the selected theme (a built-in id or the id inside an imported theme file).</summary>
    public const string ThemeIdKey = "ThemeId";
    /// <summary>Legacy on/off glass pref; still read once to migrate to <see cref="GlassStrengthKey"/>.</summary>
    public const string GlassEnabledKey = "GlassEnabled";
    /// <summary>Glass strength, an integer 0-100 (percent).</summary>
    public const string GlassStrengthKey = "GlassStrength";
    public const string CloseToTrayKey = "CloseToTray";
    public const string DoubleClickActionKey = "DoubleClickAction";
    public const string AutoUpdateEnabledKey = "AutoUpdateEnabled";
    /// <summary>"true" = the update check also offers pre-release versions (Settings > About &amp; updates). Absent = off.</summary>
    public const string IncludePrereleasesKey = "IncludePrereleases";

    /// <summary>Mirrors <see cref="AvaDM.Core.DownloadSettings.AutoResumeDownloadsOnStartup"/>.
    /// Unlike the plain staged DownloadSettings fields (chunk count, retries, ...), which reset to
    /// their code defaults on every launch since DownloadSettings itself isn't persisted, this one
    /// has to survive a restart to do anything at all - its whole purpose is deciding what happens
    /// the *next* time the app starts, so App.axaml.cs reads it back and applies it to a fresh
    /// DownloadSettings before DownloadManager ever initializes.</summary>
    public const string AutoResumeDownloadsOnStartupKey = "AutoResumeDownloadsOnStartup";

    /// <summary>JSON blob describing the downloads-table layout: column display order, which
    /// columns are hidden, and the active sort column/direction. Written by
    /// <see cref="AvaDM.UI.ViewModels.DownloadColumnsViewModel"/>; column widths are deliberately
    /// not part of it (they reset to defaults each launch).</summary>
    public const string DownloadListLayoutKey = "DownloadListLayout";

    private string ConnectionString { get; } = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        using var connection = OpenConnection();
        var command = new CommandDefinition(
            """
            PRAGMA journal_mode=WAL;

            CREATE TABLE IF NOT EXISTS UiPreferences (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            """,
            cancellationToken: ct);
        await connection.ExecuteAsync(command);
    }

    public async Task<string?> GetValueAsync(string key)
    {
        using var connection = OpenConnection();
        return await connection.QuerySingleOrDefaultAsync<string?>(
            "SELECT Value FROM UiPreferences WHERE Key = @key",
            new { key });
    }

    public async Task SetValueAsync(string key, string value)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            """
            INSERT INTO UiPreferences (Key, Value) VALUES (@key, @value)
            ON CONFLICT(Key) DO UPDATE SET Value = @value
            """,
            new { key, value });
    }
}
