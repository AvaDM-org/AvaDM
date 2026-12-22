using AvaDM.Core;
using Dapper;
using Microsoft.Data.Sqlite;

namespace AvaDM.UI.Services;

/// <summary>
/// Passwords, in a table of their own in the app's database so that how they are kept can change without touching the
/// other preferences. For now they are stored as plain text in a file only this user can read; the system keyring or
/// Windows data protection would replace the inside of this class (#151).
/// </summary>
public sealed class SecretsRepository(string dbPath)
{
    public const string ProxyPasswordName = "ProxyPassword";

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString());
        connection.Open();
        return connection;
    }

    public async Task InitializeAsync()
    {
        using (var connection = OpenConnection())
            await connection.ExecuteAsync("CREATE TABLE IF NOT EXISTS Secrets (Name TEXT PRIMARY KEY, Value TEXT NOT NULL)");

        // SQLite creates the -wal and -shm files with the database's own permissions, but they may exist already.
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            DownloadRepository.RestrictToOwner(dbPath + suffix);
    }

    public async Task<string?> GetAsync(string name)
    {
        using var connection = OpenConnection();
        return await connection.QuerySingleOrDefaultAsync<string?>("SELECT Value FROM Secrets WHERE Name = @name", new { name });
    }

    /// <summary>Stores a secret; an empty one is removed.</summary>
    public async Task SetAsync(string name, string value)
    {
        using var connection = OpenConnection();
        await connection.ExecuteAsync(
            value.Length == 0
                ? "DELETE FROM Secrets WHERE Name = @name"
                : "INSERT INTO Secrets (Name, Value) VALUES (@name, @value) ON CONFLICT(Name) DO UPDATE SET Value = @value",
            new { name, value });
    }
}
