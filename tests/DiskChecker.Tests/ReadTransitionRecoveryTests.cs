using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class ReadTransitionRecoveryTests
{
    [Fact]
    public async Task FirstReadTimeoutRetriesAfterRecoveryWithoutAdvancingOffset()
    {
        int reads = 0, recoveries = 0;
        var result = await ReadTransitionRecovery.ExecuteAsync(0,
            _ => ++reads == 1 ? Task.FromException<int>(new TimeoutException()) : Task.FromResult(64),
            _ => { recoveries++; return Task.FromResult(true); }, 2, TestContext.Current.CancellationToken);
        Assert.Equal(64, result);
        Assert.Equal(2, reads);
        Assert.Equal(1, recoveries);
    }

    [Theory]
    [InlineData(0, 0, true, 1, 0)]
    [InlineData(0, 2, false, 1, 1)]
    [InlineData(4096, 2, true, 1, 0)]
    [InlineData(0, 2, true, 3, 2)]
    public async Task RefusalLaterOffsetsAndRetryLimitStopSafely(long offset, int limit,
        bool recoverable, int expectedReads, int expectedRecoveries)
    {
        int reads = 0, recoveries = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => ReadTransitionRecovery.ExecuteAsync(offset,
            _ => { reads++; return Task.FromException<int>(new TimeoutException()); },
            _ => { recoveries++; return Task.FromResult(recoverable); }, limit, TestContext.Current.CancellationToken));
        Assert.Equal(expectedReads, reads);
        Assert.Equal(expectedRecoveries, recoveries);
    }

    [Fact]
    public async Task UserCancellationDoesNotAttemptRecovery()
    {
        using var cts = new CancellationTokenSource();
        var recoveries = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReadTransitionRecovery.ExecuteAsync(0,
                _ => { cts.Cancel(); return Task.FromException<int>(new TimeoutException()); },
                _ => { recoveries++; return Task.FromResult(true); }, 2, cts.Token));
        Assert.Equal(0, recoveries);
    }
}
