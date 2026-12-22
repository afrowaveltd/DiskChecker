using System;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Hardware;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SeekIoDrainTests
{
    [Fact]
    public async Task TimedOutSeek_BlocksNextSeekAndDefersCleanupUntilIoDrains()
    {
        using var gate = new ManualResetEventSlim(false);
        var operationFinished = false;
        var cleanupRan = false;
        var cleanupTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new SeekIoLease();

        var timedOut = lease.Run(
            () =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                operationFinished = true;
                return true;
            },
            TimeSpan.FromMilliseconds(50),
            CancellationToken.None);

        Assert.False(timedOut.Completed);
        Assert.False(timedOut.IsCanceled);
        Assert.False(operationFinished);
        Assert.NotNull(timedOut.PendingTask);
        Assert.True(lease.HasPendingIo);

        // A second seek must never reuse the same buffer/handle while the first read may still run.
        Assert.Throws<InvalidOperationException>(() =>
        {
            lease.Run(() => true, TimeSpan.FromMilliseconds(50), CancellationToken.None);
        });

        lease.Cleanup(() =>
        {
            Assert.True(operationFinished);
            cleanupRan = true;
            cleanupTcs.TrySetResult(true);
        });

        Assert.False(cleanupRan);

        gate.Set();
        await cleanupTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(cleanupRan);
        Assert.False(lease.HasPendingIo);
    }

    [Fact]
    public async Task CancelledSeek_DefersCleanupAndReportsCancellation()
    {
        using var started = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var operationFinished = false;
        var cleanupRan = false;
        var cleanupTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new SeekIoLease();
        using var cts = new CancellationTokenSource();

        var runTask = Task.Run(() => lease.Run(
            () =>
            {
                started.Set();
                gate.Wait(TimeSpan.FromSeconds(10));
                operationFinished = true;
                return true;
            },
            TimeSpan.FromSeconds(30),
            cts.Token));

        Assert.True(started.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        cts.Cancel();

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(result.IsCanceled);
        Assert.False(result.Completed);
        Assert.NotNull(result.PendingTask);
        Assert.False(operationFinished);

        lease.Cleanup(() =>
        {
            Assert.True(operationFinished);
            cleanupRan = true;
            cleanupTcs.TrySetResult(true);
        });
        Assert.False(cleanupRan);

        gate.Set();
        await cleanupTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(cleanupRan);
    }

    [Fact]
    public void CleanupRunsImmediatelyAfterCompletedSeekAndOnlyOnce()
    {
        var lease = new SeekIoLease();
        var result = lease.Run(() => true, TimeSpan.FromSeconds(5), CancellationToken.None);
        var cleanupCount = 0;

        Assert.True(result.Completed);
        Assert.Null(result.PendingTask);
        Assert.False(lease.HasPendingIo);

        lease.Cleanup(() => cleanupCount++);
        lease.Cleanup(() => cleanupCount++);

        Assert.Equal(1, cleanupCount);
    }
}
