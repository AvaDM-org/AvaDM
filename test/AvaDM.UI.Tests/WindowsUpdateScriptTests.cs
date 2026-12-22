using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public class WindowsUpdateScriptTests
{
    [Theory]
    [InlineData(@"C:\Apps\AvaDM", @"'C:\Apps\AvaDM'")]
    [InlineData(@"C:\My $Apps`1\دانلود", @"'C:\My $Apps`1\دانلود'")]
    [InlineData(@"C:\Bob's", @"'C:\Bob''s'")]
    [InlineData("C:\\Bob\u2019s", "'C:\\Bob\u2019\u2019s'")]
    public void Paths_AreLiteralStrings(string path, string expected) =>
        Assert.Equal(expected, UpdateService.PowerShellLiteral(path));

    [Fact]
    public void Script_CopiesCleansUpAndRestarts()
    {
        var lines = UpdateService.BuildWindowsSwapScript(42, @"C:\A $x\.staging", @"C:\A $x", @"C:\A $x\AvaDM.UI.exe").ReplaceLineEndings("\n").Split('\n');

        Assert.Equal(
        [
            "Wait-Process -Id 42 -ErrorAction SilentlyContinue",
            "Start-Sleep -Milliseconds 500",
            @"robocopy 'C:\A $x\.staging' 'C:\A $x' /E /IS /IT /NFL /NDL /NJH /NJS",
            @"Remove-Item -Recurse -Force -LiteralPath 'C:\A $x\.staging'",
            @"Start-Process -FilePath 'C:\A $x\AvaDM.UI.exe'",
        ], lines);
    }
}
