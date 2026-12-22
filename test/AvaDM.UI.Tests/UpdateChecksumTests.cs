using System.Net;
using System.Security.Cryptography;
using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class UpdateChecksumTests : IDisposable
{
    private const string AssetName = "AvaDM-9.9.9-linux-x64.tar.gz";
    private readonly string _file = Path.GetTempFileName();
    private readonly string _hash;

    public UpdateChecksumTests()
    {
        File.WriteAllText(_file, "the new build");
        _hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_file))).ToLowerInvariant();
    }

    [Theory]
    [InlineData("{0}  AvaDM-9.9.9-linux-x64.tar.gz\n")]
    [InlineData("{0} *AvaDM-9.9.9-linux-x64.tar.gz\r\n")]
    [InlineData("0000  other-AvaDM-9.9.9-linux-x64.tar.gz\n{0}  AvaDM-9.9.9-linux-x64.tar.gz\n")]
    public Task MatchingHash_IsAccepted(string sums) => VerifyAsync(string.Format(sums, _hash));

    [Fact]
    public async Task WrongHash_StopsTheUpdate()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync($"{new string('0', 64)}  {AssetName}\n"));
        Assert.Contains("mismatch", error.Message);
    }

    [Fact]
    public async Task AssetNotListed_StopsTheUpdate()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync($"{_hash}  AvaDM-9.9.9-win-x64-setup.exe\n"));
        Assert.Contains("can't be verified", error.Message);
    }

    [Fact]
    public async Task NoChecksumsFile_StopsTheUpdate()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(null));
        Assert.Contains("can't be verified", error.Message);
    }

    private async Task VerifyAsync(string? sums)
    {
        using var client = new HttpClient(new Stub(sums ?? string.Empty));
        var update = new UpdateCheckResult(
            true, "1.0.0", "9.9.9", "http://example.test/", UpdateChannel.LinuxPortable,
            new GitHubReleaseAsset(AssetName, "http://example.test/asset", 1),
            sums is null ? null : new GitHubReleaseAsset("SHA256SUMS.txt", "http://example.test/sums", 1));
        await new UpdateService(client).VerifyChecksumAsync(update, _file, TestContext.Current.CancellationToken);
    }

    public void Dispose() => File.Delete(_file);

    private sealed class Stub(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
