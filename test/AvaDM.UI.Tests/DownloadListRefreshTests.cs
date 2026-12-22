using System.Collections.Specialized;
using System.Net;
using AvaDM.Core;
using AvaDM.UI.Services;
using AvaDM.UI.ViewModels;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class DownloadListRefreshTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-list-").FullName;
    private readonly HttpClient _client = new(new NotFound());
    private readonly DownloadManager _manager;
    private readonly DownloadListViewModel _list;

    public DownloadListRefreshTests()
    {
        // No free slot, so everything added stays queued.
        var settings = new DownloadSettings { RepositoryPath = Path.Combine(_dir, "avadm.db"), DefaultMaxConcurrentDownloads = 0 };
        _manager = new DownloadManager(_client, settings);
        _list = new DownloadListViewModel(
            _manager, settings, new UiPreferencesRepository(Path.Combine(_dir, "prefs.db")), new LinkProbe(_client),
            () => { }, () => default, _ => { });
    }

    [Fact]
    public async Task Refresh_AddsAndRemovesRows_AnnouncingEachBatchOnce()
    {
        var ids = await AddAsync(30);
        var announced = 0;
        _list.DownloadsChanged += (_, _) => announced++;

        await RefreshAsync();
        Assert.Equal(ids.Order(), _list.FilteredDownloads.Select(r => r.Id).Order());
        Assert.Equal(1, announced);
        Assert.Equal(30, _list.StatusOptions[0].Count);

        foreach (var id in ids.Take(10))
            await _manager.RemoveDownloadAsync(id, deleteFile: false, TestContext.Current.CancellationToken);
        await RefreshAsync();

        Assert.Equal(ids.Skip(10).Order(), _list.FilteredDownloads.Select(r => r.Id).Order());
        Assert.Equal(2, announced);
        Assert.Equal(20, _list.StatusOptions[0].Count);
    }

    [Fact]
    public async Task RemovedRows_LeaveTheSelectionInOneChange()
    {
        var ids = await AddAsync(12);
        await RefreshAsync();
        _list.SelectedDownloads.ReplaceAll(_list.FilteredDownloads.ToList());
        var selectionChanges = 0;
        _list.SelectedDownloads.CollectionChanged += (_, _) => selectionChanges++;

        foreach (var id in ids.Take(9))
            await _manager.RemoveDownloadAsync(id, deleteFile: false, TestContext.Current.CancellationToken);
        await RefreshAsync();

        Assert.Equal(ids.Skip(9).Order(), _list.SelectedDownloads.Select(r => r.Id).Order());
        Assert.Equal(1, selectionChanges);
        Assert.Equal(3, _list.SelectedCount);
    }

    [Fact]
    public async Task ANewSortOrder_IsOneChange_AndKeepsTheSelection()
    {
        await AddAsync(40);
        await RefreshAsync();
        Sort("Name");
        var selected = _list.FilteredDownloads.Skip(3).Take(2).ToList();
        _list.SelectedDownloads.ReplaceAll(selected);
        var changes = new List<NotifyCollectionChangedAction>();
        _list.FilteredDownloads.CollectionChanged += (_, e) => changes.Add(e.Action);

        Sort("Newest first");

        Assert.Equal(_list.FilteredDownloads.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase), _list.FilteredDownloads);
        Assert.Equal([NotifyCollectionChangedAction.Reset], changes);
        Assert.Equal(selected, _list.SelectedDownloads);
    }

    [Fact]
    public async Task ASingleNewDownload_IsInsertedWithoutResettingTheList()
    {
        await AddAsync(40);
        await RefreshAsync();
        var changes = new List<NotifyCollectionChangedAction>();
        _list.FilteredDownloads.CollectionChanged += (_, e) => changes.Add(e.Action);

        await AddAsync(1, "zz");
        await RefreshAsync();

        Assert.Equal([NotifyCollectionChangedAction.Add], changes);
    }

    [Theory]
    [InlineData("", "abc", 3)]
    [InlineData("abc", "abc", 0)]
    [InlineData("abc", "xabc", 1)]
    [InlineData("abcd", "dabc", 1)]
    [InlineData("abcd", "bcda", 3)]
    [InlineData("abcd", "dcba", 3)]
    public void CountRowChanges_CountsWhatTheRowByRowUpdateDoes(string shown, string wanted, int expected)
    {
        var letters = "abcdx".ToDictionary(c => c, c => new object());
        Assert.Equal(expected, DownloadListViewModel.CountRowChanges([.. shown.Select(c => letters[c])], [.. wanted.Select(c => letters[c])]));
    }

    private void Sort(string label) => _list.SortOptions.Single(o => o.Label == label).SelectCommand.Execute(null);

    /// <summary>Twice, because the first call may only return the refresh that the constructor started.</summary>
    private async Task RefreshAsync()
    {
        await _list.ReconcileAsync();
        await _list.ReconcileAsync();
    }

    private async Task<List<Guid>> AddAsync(int count, string prefix = "file")
    {
        await _list.ReconcileAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var result = await _manager.AddDownloadAsync(new Uri($"http://example.test/{prefix}{i}.bin"), Path.Combine(_dir, $"{prefix}{i}.bin"));
            ids.Add(result.Id!.Value);
        }
        return ids;
    }

    public void Dispose()
    {
        _list.Dispose();
        _manager.Dispose();
        _client.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class NotFound : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
