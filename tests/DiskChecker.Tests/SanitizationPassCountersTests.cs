using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SanitizationPassCountersTests
{
    [Fact]
    public void ReadProgressDoesNotChangeCompletedWriteCounter()
    {
        var counters = new SanitizationPassCounters(1000);
        counters.Observe(new SanitizationProgress { PhaseKind = SanitizationProgressPhase.Write, BytesProcessed = 1000 });
        counters.Observe(new SanitizationProgress { PhaseKind = SanitizationProgressPhase.ReadVerify, BytesProcessed = 0 });
        Assert.Equal(1000L, counters.Written);
        Assert.Equal(0L, counters.Read);
        counters.Observe(new SanitizationProgress { PhaseKind = SanitizationProgressPhase.ReadVerify, BytesProcessed = 300 });
        Assert.Equal(1000L, counters.Written);
        Assert.Equal(300L, counters.Read);
    }

    [Fact]
    public void SecondPassStartsAtZeroAndUsesActualBytesRatherThanPercentage()
    {
        var first = new SanitizationPassCounters(1000);
        first.ObserveResult(new SanitizationResult { BytesWritten = 1000, BytesRead = 1000 });
        var second = new SanitizationPassCounters(1000);
        Assert.Equal(0L, second.Written);
        Assert.Equal(0L, second.Read);
        second.Observe(new SanitizationProgress { PhaseKind = SanitizationProgressPhase.Write, BytesProcessed = 200, ProgressPercent = 90 });
        Assert.Equal(200L, second.Written);
        Assert.Equal(0L, second.Read);
        Assert.Equal(1000L, first.Read);
    }

    [Fact]
    public void NonIoUpdatesAndDelayedLowerValuesCannotResetCounters()
    {
        var counters = new SanitizationPassCounters(1000);
        counters.Observe(new SanitizationProgress { PhaseKind = SanitizationProgressPhase.Write, BytesProcessed = 800 });
        counters.Observe(new SanitizationProgress { PhaseKind = SanitizationProgressPhase.Write, BytesProcessed = 200 });
        Assert.False(counters.Observe(new SanitizationProgress { Phase = "Preparing", BytesProcessed = 0 }));
        Assert.Equal(800L, counters.Written);
        counters.ObserveResult(new SanitizationResult { BytesWritten = 1000, BytesRead = 600 });
        Assert.Equal(1000L, counters.Written);
        Assert.Equal(600L, counters.Read);
        counters.ObserveResult(new SanitizationResult { BytesWritten = 0, BytesRead = 0 });
        Assert.Equal(1000L, counters.Written);
        Assert.Equal(600L, counters.Read);
    }
}
