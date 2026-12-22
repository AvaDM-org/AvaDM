using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class AppPathsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-appdir-").FullName;

    [Fact]
    public void ProgramInsideTheMountedAppDir_IsOurAppImage() =>
        Assert.True(AppPaths.RunsFromAppDir("/tmp/.mount_AvaDMx", "/tmp/.mount_AvaDMx/usr/bin/AvaDM.UI"));

    [Theory]
    [InlineData("/tmp/.mount_Other", "/opt/avadm/AvaDM.UI")] // inherited from another program
    [InlineData("/tmp/.mount_Ava", "/tmp/.mount_AvaDMx/usr/bin/AvaDM.UI")] // only a shared prefix
    [InlineData(null, "/opt/avadm/AvaDM.UI")]
    [InlineData("", "/opt/avadm/AvaDM.UI")]
    [InlineData("/tmp/.mount_AvaDMx", null)]
    public void AnythingElse_IsNot(string? appDir, string? processPath) =>
        Assert.False(AppPaths.RunsFromAppDir(appDir, processPath));

    [Fact]
    public void AppDirReachedThroughASymlink_StillCounts()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "usr", "bin"));
        File.WriteAllText(Path.Combine(_dir, "usr", "bin", "AvaDM.UI"), string.Empty);

        Assert.True(AppPaths.RunsFromAppDir(_dir, "/another/spelling/usr/bin/AvaDM.UI"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
