using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public class ReleaseVersionTests
{
    private static ReleaseVersion V(string text) => ReleaseVersion.TryParse(text) ?? throw new InvalidOperationException(text);

    [Fact]
    public void Precedence_FollowsTheSemVerSpecExample()
    {
        string[] ascending =
        [
            "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0",
        ];

        for (var i = 0; i < ascending.Length - 1; i++)
        {
            Assert.True(V(ascending[i]) < V(ascending[i + 1]), $"{ascending[i]} should be lower than {ascending[i + 1]}");
            Assert.True(V(ascending[i + 1]) > V(ascending[i]));
        }
    }

    [Theory]
    [InlineData("4.1.1-rc.1", "4.1.0", 1)]
    [InlineData("4.1.1-rc.1", "4.1.1", -1)]
    [InlineData("4.1.1-rc.10", "4.1.1-rc.9", 1)]
    [InlineData("4.2.0-beta.1", "4.1.9", 1)]
    [InlineData("4.1.1", "4.1.1", 0)]
    [InlineData("v4.1.1", "4.1.1+abc123", 0)]
    [InlineData("4.1.1-rc.1+sha", "4.1.1-rc.1", 0)]
    public void Compare_OrdersCoreThenPreRelease(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(V(a).CompareTo(V(b))));

    [Theory]
    [InlineData("4.1.1-rc.1+1a2b3c", "4.1.1-rc.1", true)]
    [InlineData("v4.1.1", "4.1.1", false)]
    [InlineData("4.1.1", "4.1.1", false)]
    public void Parse_KeepsThePreReleaseAndDropsPrefixAndMetadata(string text, string expected, bool preRelease)
    {
        var version = V(text);
        Assert.Equal(expected, version.ToString());
        Assert.Equal(preRelease, version.IsPreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nightly")]
    [InlineData("v4.1")]
    [InlineData("4.1.1.0")]
    [InlineData("4.1.x")]
    [InlineData("4.1.1-")]
    [InlineData("4.1.1-rc..1")]
    [InlineData("-rc.1")]
    public void Parse_RejectsWhatIsNotAReleaseVersion(string? text) => Assert.Null(ReleaseVersion.TryParse(text));
}
