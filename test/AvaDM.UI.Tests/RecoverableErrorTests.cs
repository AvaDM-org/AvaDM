using AvaDM.Core;
using AvaDM.UI.Services;
using AvaDM.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AvaDM.UI.Tests;

/// <summary>A disk or database error is shown and leaves the view models usable; it must not escape and end the app.</summary>
public sealed class RecoverableErrorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-errors-").FullName;
    private readonly HttpClient _client = new();
    private readonly DownloadSettings _settings;
    private readonly DownloadManager _brokenManager;

    public RecoverableErrorTests()
    {
        // The database "file" is a folder, so every access fails with a SqliteException.
        _settings = new DownloadSettings { RepositoryPath = _dir, DefaultDownloadDirectory = _dir };
        _brokenManager = new DownloadManager(_client, _settings);
    }

    [Fact]
    public void OnlyDiskAndDatabaseErrorsMatch()
    {
        Assert.True(RecoverableErrors.Matches(new IOException()));
        Assert.True(RecoverableErrors.Matches(new UnauthorizedAccessException()));
        Assert.True(RecoverableErrors.Matches(new SqliteException("locked", 5)));
        Assert.True(RecoverableErrors.Matches(new AggregateException(new IOException())));

        Assert.False(RecoverableErrors.Matches(new NullReferenceException()));
        Assert.False(RecoverableErrors.Matches(new FileLoadException()));
        Assert.False(RecoverableErrors.Matches(new AggregateException(new IOException(), new InvalidOperationException())));
    }

    [Fact]
    public async Task AddDownload_ShowsTheErrorAndStaysUsable()
    {
        var dialog = new AddDownloadViewModel(_brokenManager, _settings, new LinkProbe(_client), (_, _) => { }, () => { }, (_, _, _) => { })
        {
            Url = "http://example.invalid/file.zip",
        };

        await dialog.SubmitCommand.ExecuteAsync(null);

        Assert.StartsWith("Couldn't add the download", dialog.ErrorMessage);
        Assert.False(dialog.IsBusy);
        Assert.True(dialog.SubmitCommand.CanExecute(null));
    }

    [Fact]
    public async Task ListRefresh_ReportsALastingErrorOnce()
    {
        var toasts = new List<string>();
        var list = new DownloadListViewModel(
            _brokenManager, _settings, new UiPreferencesRepository(Path.Combine(_dir, "prefs.db")), new LinkProbe(_client),
            () => { }, () => default, toasts.Add);

        await list.ReconcileAsync();
        await list.ReconcileAsync();

        Assert.StartsWith("Couldn't refresh the list", Assert.Single(toasts));
    }

    public void Dispose()
    {
        _brokenManager.Dispose();
        _client.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
