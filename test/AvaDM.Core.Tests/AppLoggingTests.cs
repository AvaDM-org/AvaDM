using AvaDM.Core.Diagnostics;
using Xunit;

namespace AvaDM.Core.Tests;

public sealed class AppLoggingTests
{
    [Fact]
    public void IsCancellation_TaskCanceledAndOperationCanceled_True()
    {
        Assert.True(AppLogging.IsCancellation(new TaskCanceledException()));
        Assert.True(AppLogging.IsCancellation(new OperationCanceledException()));
    }

    [Fact]
    public void IsCancellation_AggregateOfOnlyCancellations_True()
    {
        Assert.True(AppLogging.IsCancellation(new AggregateException(new TaskCanceledException())));
    }

    [Fact]
    public void IsCancellation_AggregateWithARealFailure_False()
    {
        Assert.False(AppLogging.IsCancellation(new AggregateException(new TaskCanceledException(), new InvalidOperationException())));
    }

    [Fact]
    public void IsCancellation_OtherOrNull_False()
    {
        Assert.False(AppLogging.IsCancellation(new InvalidOperationException()));
        Assert.False(AppLogging.IsCancellation(null));
    }
}
