using System.Net;
using AvaDM.Core;
using Xunit;

namespace AvaDM.Core.Tests;

/// <summary>Issue #107: one path belongs to one download, whatever link it comes from.</summary>
public sealed class DestinationTakenTests : IDisposable
{
    private static readonly Uri LinkA = new("http://a.invalid/file.zip");
    private static readonly Uri LinkB = new("http://b.invalid/file.zip");

    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-taken-tests-").FullName;
    private readonly DownloadRepository _repository;
    private readonly DownloadManager _manager;
    private string Destination => Path.Combine(_dir, "file.zip");

    public DestinationTakenTests()
    {
        var database = Path.Combine(_dir, "avadm.db");
        _repository = new DownloadRepository(database);
        _manager = new DownloadManager(new HttpClient(new BodyHandler()), new DownloadSettings
        {
            RepositoryPath = database,
            DefaultDownloadDirectory = _dir,
            DefaultMaxRetryAttempts = 1,
            DefaultRetryBaseDelay = TimeSpan.Zero,
            DefaultAutoRetryAttempts = 0,
        });
    }

    [Theory]
    [InlineData(DownloadState.Running)]
    [InlineData(DownloadState.Queued)]
    [InlineData(DownloadState.Paused)]
    [InlineData(DownloadState.Failed)]
    public async Task OtherLinksUnfinishedDownload_BlocksThePath(DownloadState state)
    {
        await SeedAsync(LinkA, state);

        var plain = await _manager.AddDownloadAsync(LinkB, Destination);
        Assert.False(plain.Success);
        Assert.True(plain.Conflict!.DestinationTaken);
        Assert.False(plain.Conflict.CanResume);
        Assert.False(plain.Conflict.CanOverwrite);

        Assert.False((await _manager.AddDownloadAsync(LinkB, Destination, resolution: new ConflictResolution.Overwrite())).Success);
        Assert.False((await _manager.AddDownloadAsync(LinkB, Destination, resolution: new ConflictResolution.Resume())).Success);
        Assert.Single(await _repository.GetAllAsync());
    }

    [Fact]
    public async Task CancelledDownload_LeavesThePathFree()
    {
        await SeedAsync(LinkA, DownloadState.Cancelled);
        Assert.False((await _manager.CheckConflictAsync(LinkB, Destination)).HasConflict);
    }

    [Fact]
    public async Task UnknownFileOnDisk_IsKeptUntilOverwriteIsChosen()
    {
        await File.WriteAllTextAsync(Destination, "mine", TestContext.Current.CancellationToken);

        var plain = await _manager.AddDownloadAsync(LinkA, Destination);
        Assert.False(plain.Success);
        Assert.True(plain.Conflict!.CanOverwrite);
        Assert.Null(plain.Conflict.ExistingRecord);
        Assert.Equal("mine", await File.ReadAllTextAsync(Destination, TestContext.Current.CancellationToken));

        var overwrite = await _manager.AddDownloadAsync(LinkA, Destination, resolution: new ConflictResolution.Overwrite());
        Assert.True(overwrite.Success, overwrite.Error);
        await overwrite.Handle!.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(BodyHandler.Body, await File.ReadAllBytesAsync(Destination, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RestartingACancelledRow_IsRefusedWhileAnotherDownloadHasThePath()
    {
        var cancelled = await SeedAsync(LinkA, DownloadState.Cancelled);
        await SeedAsync(LinkB, DownloadState.Paused);

        var result = await _manager.ResumeDownloadAsync(cancelled);

        Assert.False(result.Success);
        Assert.Contains("same file", result.Error);
    }

    [Fact]
    public async Task FindFreeDestination_SkipsRowsAndFiles()
    {
        await SeedAsync(LinkA, DownloadState.Running);
        await File.WriteAllTextAsync(Path.Combine(_dir, "file (2).zip"), "mine", TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(_dir, "file (3).zip"), await _manager.FindFreeDestinationAsync(LinkB, Destination));
        Assert.Equal(Path.Combine(_dir, "other.zip"), await _manager.FindFreeDestinationAsync(LinkB, Path.Combine(_dir, "other.zip")));
    }

    private async Task<Guid> SeedAsync(Uri uri, DownloadState state)
    {
        await _repository.InitializeAsync(TestContext.Current.CancellationToken);
        var id = Guid.NewGuid();
        await _repository.InsertAsync(id, uri.AbsoluteUri, Destination, state, 0);
        return id;
    }

    public void Dispose()
    {
        _manager.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class BodyHandler : HttpMessageHandler
    {
        public static readonly byte[] Body = [1, 2, 3, 4];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) });
    }
}
