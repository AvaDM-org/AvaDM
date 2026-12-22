using AvaDM.Core;
using AvaDM.UI.ViewModels;
using Xunit;

namespace AvaDM.UI.Tests;

/// <summary>Issue #107: Import downloads picks a free name by itself, but still refuses the same link twice.</summary>
public sealed class BulkImportDestinationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-bulk-").FullName;

    [Fact]
    public async Task TakenNames_AreNumbered_AndTheSameLinkIsNot()
    {
        var database = Path.Combine(_dir, "avadm.db");
        var repository = new DownloadRepository(database);
        await repository.InitializeAsync(TestContext.Current.CancellationToken);
        var known = new Uri("http://a.invalid/file.zip");
        await repository.InsertAsync(Guid.NewGuid(), known.AbsoluteUri, Path.Combine(_dir, "file.zip"), DownloadState.Paused, 0);
        await File.WriteAllTextAsync(Path.Combine(_dir, "file (2).zip"), "mine", TestContext.Current.CancellationToken);
        using var client = new HttpClient();
        using var manager = new DownloadManager(client, new DownloadSettings { RepositoryPath = database, DefaultDownloadDirectory = _dir });

        Task<string> Free(string link, HashSet<string> used) =>
            BulkImportViewModel.FreeDestinationAsync(manager, new Uri(link), _dir, "file.zip", used);

        var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(_dir, "file (3).zip"), await Free("http://b.invalid/file.zip", batch));
        Assert.Equal(Path.Combine(_dir, "file (4).zip"), await Free("http://c.invalid/file.zip", batch));
        Assert.Equal(Path.Combine(_dir, "file.zip"), await Free(known.AbsoluteUri, []));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
