using System.Diagnostics;
using AvaDM.Core;
using Xunit;

namespace AvaDM.Core.Tests;

public sealed class SpeedLimiterTests
{
    private static readonly TimeSpan s_hangGuard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Unlimited_NeverWaits()
    {
        var limiter = new SpeedLimiter();
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
            await limiter.WaitForTokensAsync(1_000_000);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
    }

    /// <summary>A read bigger than one second of allowance used to loop forever (bucket capped at
    /// one second of tokens, so it could never hold enough).</summary>
    [Fact]
    public async Task ReadLargerThanOneSecondOfTokens_StillCompletes()
    {
        var limiter = new SpeedLimiter(1_000);
        await limiter.WaitForTokensAsync(64_000).WaitAsync(s_hangGuard);
    }

    [Fact]
    public async Task Limited_ThrottlesToRoughlyTheConfiguredRate()
    {
        const int rate = 20_000;
        var limiter = new SpeedLimiter(rate);
        await limiter.WaitForTokensAsync(rate); // drain the initial empty-bucket ramp
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 4; i++)
            await limiter.WaitForTokensAsync(rate / 4);
        // 20_000 bytes at 20_000 B/s ~= 1 s.
        Assert.InRange(sw.Elapsed.TotalSeconds, 0.7, 2.0);
    }

    [Fact]
    public async Task SetLimit_ToNull_ReleasesAWaitingCaller()
    {
        var limiter = new SpeedLimiter(1);
        var wait = limiter.WaitForTokensAsync(1);
        limiter.SetLimit(null);
        await wait.WaitAsync(s_hangGuard);
    }

    [Fact]
    public async Task TwoBuckets_TighterLimitWins_WhicheverSideItIs()
    {
        const int slow = 20_000;
        foreach (var (perDownload, global) in new (long?, long?)[] { (slow, 10_000_000), (10_000_000, slow) })
        {
            var a = new SpeedLimiter(perDownload);
            var b = new SpeedLimiter(global);
            await SpeedLimiter.WaitForTokensAsync(a, b, slow);
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 4; i++)
                await SpeedLimiter.WaitForTokensAsync(a, b, slow / 4);
            Assert.InRange(sw.Elapsed.TotalSeconds, 0.7, 2.0);
        }
    }

    [Fact]
    public async Task TwoBuckets_GlobalNull_BehavesLikePerDownloadOnly()
    {
        var a = new SpeedLimiter();
        await SpeedLimiter.WaitForTokensAsync(a, null, 1_000_000).WaitAsync(s_hangGuard);
    }

    /// <summary>The global bucket must bound the sum across downloads.</summary>
    [Fact]
    public async Task GlobalBucket_IsSharedAcrossDownloads()
    {
        const int rate = 20_000;
        var global = new SpeedLimiter(rate);
        var d1 = new SpeedLimiter();
        var d2 = new SpeedLimiter();
        await SpeedLimiter.WaitForTokensAsync(d1, global, rate);
        var sw = Stopwatch.StartNew();
        async Task Pump(SpeedLimiter d)
        {
            for (var i = 0; i < 2; i++)
                await SpeedLimiter.WaitForTokensAsync(d, global, rate / 4);
        }
        await Task.WhenAll(Pump(d1), Pump(d2)); // 20_000 bytes total
        Assert.InRange(sw.Elapsed.TotalSeconds, 0.7, 2.0);
    }

    /// <summary>Blocked on one bucket must not drain the other.</summary>
    [Fact]
    public async Task TwoBuckets_WhenBlocked_DoesNotConsumeFromTheOtherBucket()
    {
        var perDownload = new SpeedLimiter(10_000_000);
        var global = new SpeedLimiter(1_000);
        await Task.Delay(100); // let perDownload accumulate tokens
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SpeedLimiter.WaitForTokensAsync(perDownload, global, 500_000, cts.Token));
        // perDownload still holds its tokens, so this only waits on the (new) global side.
        global.SetLimit(null);
        var sw = Stopwatch.StartNew();
        await SpeedLimiter.WaitForTokensAsync(perDownload, global, 500_000).WaitAsync(s_hangGuard);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500));
    }
}
