using AvaDM.Core;
using AvaDM.UI.ViewModels;
using Xunit;

namespace AvaDM.UI.Tests;

public class CountdownTextTests
{
    [Theory]
    [InlineData(QueueFinishedAction.Shutdown, "Shutting down in 28 s")]
    [InlineData(QueueFinishedAction.Sleep, "Going to sleep in 28 s")]
    [InlineData(QueueFinishedAction.QuitApp, "Quitting AvaDM in 28 s")]
    public void Title_FollowsTheAction(QueueFinishedAction action, string expected) =>
        Assert.Equal(expected, CountdownViewModel.TitleText(action, 28));

    [Theory]
    [InlineData(QueueFinishedAction.Shutdown, 28, "Shutting down in 0:28")]
    [InlineData(QueueFinishedAction.Shutdown, 5, "Shutting down in 0:05")]
    [InlineData(QueueFinishedAction.Sleep, 90, "Going to sleep in 1:30")]
    [InlineData(QueueFinishedAction.QuitApp, 600, "Quitting in 10:00")]
    public void Chip_UsesMinutesAndSeconds(QueueFinishedAction action, int seconds, string expected) =>
        Assert.Equal(expected, CountdownViewModel.ChipLabel(action, seconds));

    [Theory]
    [InlineData(QueueFinishedAction.Shutdown, "Shut down now")]
    [InlineData(QueueFinishedAction.Sleep, "Sleep now")]
    [InlineData(QueueFinishedAction.QuitApp, "Quit now")]
    public void RunNow_FollowsTheAction(QueueFinishedAction action, string expected) =>
        Assert.Equal(expected, CountdownViewModel.RunNowText(action));

    [Theory]
    [InlineData("Night queue", 3, "Night queue finished · 3 downloads completed")]
    [InlineData("Night queue", 1, "Night queue finished · 1 download completed")]
    [InlineData("Night queue", 0, "Night queue finished")]
    public void Subtitle_CountsCompletedDownloads(string name, int completed, string expected) =>
        Assert.Equal(expected, CountdownViewModel.SubtitleText(name, completed));
}
