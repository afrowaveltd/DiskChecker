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

    [Fact]
    public async Task RefusedResetAllowsOneReconnectAndRetriesFirstRead()
    {
        int reads = 0, resets = 0, reconnects = 0;
        var value = await ReadTransitionRecovery.ExecuteAsync(0,
            _ => ++reads == 1 ? Task.FromException<int>(new TimeoutException()) : Task.FromResult(64),
            _ => { resets++; return Task.FromResult(false); }, 2, TestContext.Current.CancellationToken,
            reconnect: _ => { reconnects++; return Task.FromResult(true); });
        Assert.Equal(64, value);
        Assert.Equal(2, reads);
        Assert.Equal(1, resets);
        Assert.Equal(1, reconnects);
    }

    [Theory]
    [InlineData(0, true, 2, 1)]
    [InlineData(0, false, 1, 1)]
    [InlineData(4096, true, 1, 0)]
    public async Task ReconnectIsBoundedAndNeverRetriesLaterOffsets(long offset, bool available, int expectedReads, int expectedReconnects)
    {
        int reads = 0, reconnects = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => ReadTransitionRecovery.ExecuteAsync(offset,
            _ => { reads++; return Task.FromException<int>(new TimeoutException()); },
            _ => Task.FromResult(false), 0, TestContext.Current.CancellationToken,
            reconnect: _ => { reconnects++; return Task.FromResult(available); }));
        Assert.Equal(expectedReads, reads);
        Assert.Equal(expectedReconnects, reconnects);
    }

    [Fact]
    public async Task DisconnectedOriginalCanReconnectWithoutReplayingWrite()
    {
        int reads = 0, reconnects = 0;
        var value = await ReadTransitionRecovery.ExecuteAsync(0,
            _ => ++reads == 1 ? Task.FromException<int>(new IOException("removed")) : Task.FromResult(64),
            _ => Task.FromResult(false), 0, TestContext.Current.CancellationToken,
            additionalFailure: ex => ex is IOException,
            reconnect: _ => { reconnects++; return Task.FromResult(true); });
        Assert.Equal(64, value);
        Assert.Equal(1, reconnects);
    }
}
