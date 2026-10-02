using System.Text.Json;
using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public class UpdateReleaseSelectionTests
{
    private static GitHubRelease R(string tag, bool prerelease = false, bool draft = false) =>
        new(tag, $"https://example.com/{tag}", [], prerelease, draft);

    [Fact]
    public void Select_PicksTheHighestVersionWhateverTheListOrder()
    {
        // GitHub lists by creation date: a patch for an old line can come first.
        var picked = UpdateService.SelectRelease([R("v4.0.1"), R("v4.1.1-rc.1", prerelease: true), R("v4.1.0")]);
        Assert.Equal("v4.1.1-rc.1", picked?.TagName);
    }

    [Fact]
    public void Select_PrefersTheStableReleaseOverItsOwnPreRelease() =>
        Assert.Equal("v4.1.1", UpdateService.SelectRelease([R("v4.1.1-rc.2", prerelease: true), R("v4.1.1"), R("v4.1.1-rc.1", prerelease: true)])?.TagName);

    [Fact]
    public void Select_SkipsDraftsAndTagsThatAreNotVersions() =>
        Assert.Equal("v4.1.0", UpdateService.SelectRelease([R("v9.9.9", draft: true), R("nightly"), R("v4.1"), R("v4.1.0")])?.TagName);

    [Fact]
    public void Select_ReturnsNullWhenNothingQualifies()
    {
        Assert.Null(UpdateService.SelectRelease([]));
        Assert.Null(UpdateService.SelectRelease([R("v1.0.0", draft: true), R("latest")]));
    }

    [Fact]
    public void Release_ReadsPrereleaseAndDraftFromGitHubJson_AndDefaultsThemToFalse()
    {
        var withFlags = JsonSerializer.Deserialize<GitHubRelease>("""{"tag_name":"v4.1.1-rc.1","html_url":"u","assets":[],"prerelease":true,"draft":false}""");
        Assert.True(withFlags!.Prerelease);
        Assert.False(withFlags.Draft);

        var without = JsonSerializer.Deserialize<GitHubRelease>("""{"tag_name":"v4.1.0","html_url":"u","assets":[]}""");
        Assert.False(without!.Prerelease);
    }
}
