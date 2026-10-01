using AvaDM.UI.Converters;
using AvaDM.UI.ViewModels;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class DownloadStatusTests
{
    [Theory]
    [InlineData(DownloadDisplayStatus.Starting, StatusGroup.Running)]
    [InlineData(DownloadDisplayStatus.Running, StatusGroup.Running)]
    [InlineData(DownloadDisplayStatus.Paused, StatusGroup.Paused)]
    [InlineData(DownloadDisplayStatus.OnHold, StatusGroup.Paused)]
    [InlineData(DownloadDisplayStatus.Queued, StatusGroup.Queued)]
    [InlineData(DownloadDisplayStatus.Interrupted, StatusGroup.Interrupted)]
    [InlineData(DownloadDisplayStatus.Cancelled, StatusGroup.Cancelled)]
    public void Group_MapsDisplayStatusToTheFilterGroup(DownloadDisplayStatus status, StatusGroup expected) =>
        Assert.Equal(expected, DownloadStatusMap.GroupOf(status));

    [Fact]
    public void StatusSortRank_IsRunningPausedQueuedFailedCompleted()
    {
        var order = new[]
        {
            DownloadDisplayStatus.Running, DownloadDisplayStatus.Paused, DownloadDisplayStatus.Queued,
            DownloadDisplayStatus.Failed, DownloadDisplayStatus.Completed,
        };

        var ranks = order.Select(DownloadStatusMap.RankOf).ToList();

        Assert.Equal(ranks.OrderBy(r => r), ranks);
        Assert.Equal(ranks.Count, ranks.Distinct().Count());
    }

    [Theory]
    [InlineData("mkv", TypeCategory.Video)]
    [InlineData("FLAC", TypeCategory.Audio)]
    [InlineData("xz", TypeCategory.Archive)]
    [InlineData("iso", TypeCategory.DiskImage)]
    [InlineData("pdf", TypeCategory.Document)]
    [InlineData("exe", TypeCategory.Other)]
    [InlineData("", TypeCategory.Other)]
    public void Category_IsDerivedFromTheExtension(string extension, TypeCategory expected) =>
        Assert.Equal(expected, DownloadStatusMap.CategoryOf(extension));

    [Fact]
    public void RelativeDate_UsesTodayYesterdayThenMonthAndDay()
    {
        var now = new DateTime(2026, 10, 1, 12, 0, 0);

        Assert.Equal("Today, 22:59", FormatHelpers.FormatRelativeDate(new DateTime(2026, 10, 1, 22, 59, 0), now));
        Assert.Equal("Yesterday, 20:19", FormatHelpers.FormatRelativeDate(new DateTime(2026, 9, 30, 20, 19, 0), now));
        Assert.Equal("Sep 24, 14:50", FormatHelpers.FormatRelativeDate(new DateTime(2026, 9, 24, 14, 50, 0), now));
    }

    [Theory]
    [InlineData(5L * 1024 * 1024, "5 MB/s")]
    [InlineData(1572864L, "1.5 MB/s")]
    [InlineData(512L * 1024, "512 KB/s")]
    public void FormatLimit_ShowsMegabytesOrKilobytes(long bytes, string expected) =>
        Assert.Equal(expected, DownloadListViewModel.FormatLimit(bytes));

    [Fact]
    public void FormatFolder_AbbreviatesTheHomeFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) return;

        Assert.Equal("~/Downloads", FormatHelpers.FormatFolder(Path.Combine(home, "Downloads")));
        Assert.Equal("/data/vm", FormatHelpers.FormatFolder("/data/vm"));
    }
}
