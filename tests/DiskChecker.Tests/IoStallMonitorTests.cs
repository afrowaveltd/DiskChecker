using DiskChecker.Core.Interfaces;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public class IoStallMonitorTests
{
    [Fact]
    public async Task FastOperation_CompletesBeforeThreshold_ReportsNoStall()
    {
        var samples = new List<SanitizationProgress>();

        var result = await IoStallMonitor.ExecuteAsync(
            _ => Task.FromResult(42),
            (elapsed, stall) => CreateProgress(100, elapsed, stall),
            new CallbackProgress<SanitizationProgress>(samples.Add),
            logger: null,
            phase: "Write",
            offsetBytes: 0,
            TestContext.Current.CancellationToken,
            stallReportThreshold: TimeSpan.FromSeconds(1),
            reportInterval: TimeSpan.FromMilliseconds(20));

        Assert.Equal(42, result.Value);
        Assert.False(result.WasStalled);
        Assert.Empty(samples);
    }

    [Fact]
    public async Task SlowOperation_ReportsStallsAndThenCompletes()
    {
        var samples = new List<SanitizationProgress>();

        var result = await IoStallMonitor.ExecuteAsync(
            async ct =>
            {
                await Task.Delay(160, ct);
                return 64;
            },
            (elapsed, stall) => CreateProgress(1234, elapsed, stall),
            new CallbackProgress<SanitizationProgress>(samples.Add),
            logger: null,
            phase: "Read",
            offsetBytes: 1234,
            TestContext.Current.CancellationToken,
            stallReportThreshold: TimeSpan.FromMilliseconds(50),
            reportInterval: TimeSpan.FromMilliseconds(25));

        Assert.Equal(64, result.Value);
        Assert.True(result.WasStalled);
        Assert.NotEmpty(samples);
        Assert.All(samples, sample =>
        {
            Assert.True(sample.IsStalled);
            Assert.True(sample.IsWaitingForDevice);
            Assert.Equal(1234, sample.BytesProcessed);
            Assert.Equal(0, sample.CurrentSpeedMBps);
        });
        Assert.True(result.OperationElapsed >= TimeSpan.FromMilliseconds(140));
    }

    [Fact]
    public async Task SlowOperationThatThrows_ReportsStallBeforeFailure()
    {
        var samples = new List<SanitizationProgress>();

        var ex = await Assert.ThrowsAsync<IOException>(() => IoStallMonitor.ExecuteAsync<int>(
            async ct =>
            {
                await Task.Delay(120, ct);
                throw new IOException("No such device");
            },
            (elapsed, stall) => CreateProgress(4096, elapsed, stall),
            new CallbackProgress<SanitizationProgress>(samples.Add),
            logger: null,
            phase: "Read",
            offsetBytes: 4096,
            TestContext.Current.CancellationToken,
            stallReportThreshold: TimeSpan.FromMilliseconds(40),
            reportInterval: TimeSpan.FromMilliseconds(25)));

        Assert.Contains("No such device", ex.Message);
        Assert.NotEmpty(samples);
        Assert.All(samples, sample => Assert.Equal(4096, sample.BytesProcessed));
    }

    [Fact]
    public async Task WaitingOperation_CanBeCanceledCleanly()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => IoStallMonitor.ExecuteAsync<int>(
            async ct =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return 1;
            },
            (elapsed, stall) => CreateProgress(0, elapsed, stall),
            new CallbackProgress<SanitizationProgress>(_ => { }),
            logger: null,
            phase: "Write",
            offsetBytes: 0,
            cts.Token,
            stallReportThreshold: TimeSpan.FromMilliseconds(20),
            reportInterval: TimeSpan.FromMilliseconds(20)));
    }


    [Fact]
    public async Task TransitionOpenThatNeverResponds_TimesOutInsteadOfBlockingForever()
    {
        var samples = new List<SanitizationProgress>();

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => IoStallMonitor.ExecuteAsync<int>(
            async ct =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return 1;
            },
            (elapsed, stall) => new SanitizationProgress
            {
                PhaseKind = SanitizationProgressPhase.ReadVerify,
                Phase = "Read and verify",
                BytesProcessed = 0,
                TotalBytes = 1024,
                CurrentOperationElapsed = elapsed,
                StallDuration = stall
            },
            new CallbackProgress<SanitizationProgress>(samples.Add),
            logger: null,
            phase: "ReadTransition",
            offsetBytes: 0,
            TestContext.Current.CancellationToken,
            stallReportThreshold: TimeSpan.FromMilliseconds(20),
            reportInterval: TimeSpan.FromMilliseconds(20),
            operationTimeout: TimeSpan.FromMilliseconds(80)));

        Assert.Contains("ReadTransition", ex.Message);
        Assert.NotEmpty(samples);
        Assert.All(samples, sample =>
        {
            Assert.True(sample.IsStalled);
            Assert.True(sample.IsWaitingForDevice);
            Assert.True(sample.IsReadVerifyPhase);
        });
    }

    [Fact]
    public async Task DrainingTimeoutDoesNotReturnWhileNativeRequestStillOwnsResources()
    {
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testToken = TestContext.Current.CancellationToken;
        var task = IoStallMonitor.ExecuteAsync<int>(async ct =>
        {
            using var registration = ct.Register(() => cancellationObserved.TrySetResult(true));
            return await release.Task; // Simulates a driver ignoring cancellation.
        }, (elapsed, stall) => CreateProgress(0, elapsed, stall),
            progress: null, logger: null, phase: "ReadTransition", offsetBytes: 0,
            cancellationToken: testToken, reportInterval: TimeSpan.FromMilliseconds(10),
            operationTimeout: TimeSpan.FromMilliseconds(50), drainOnCancellation: true);
        try
        {
            await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
            Assert.False(task.IsCompleted);
        }
        finally { release.TrySetResult(64); }
        await Assert.ThrowsAsync<TimeoutException>(() => task);
    }

    [Fact]
    public async Task TimeoutStartsRecoveryBeforeBlockedReadCompletesAndDrainsBoth()
    {
        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reset = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resetEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ct = TestContext.Current.CancellationToken;
        var operation = IoStallMonitor.ExecuteAsync(_ => read.Task,
            (elapsed, stall) => CreateProgress(0, elapsed, stall),
            progress: null, logger: null, phase: "ReadTransition", offsetBytes: 0,
            cancellationToken: ct, reportInterval: TimeSpan.FromMilliseconds(10),
            operationTimeout: TimeSpan.FromMilliseconds(40), drainOnCancellation: true,
            timeoutRecovery: async _ =>
            {
                resetEntered.TrySetResult(true);
                await reset.Task;
            },
            usbReadTransition: true);
        try
        {
            await resetEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(operation.IsCompleted);
            read.TrySetResult(64);
            Assert.False(operation.IsCompleted);
        }
        finally
        {
            read.TrySetResult(64);
            reset.TrySetResult(true);
        }
        await Assert.ThrowsAsync<TimeoutException>(() => operation);
    }

    [Fact]
    public async Task ExplicitCancellationNeverStartsAutomaticReset()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resets = 0;
        var task = IoStallMonitor.ExecuteAsync(_ =>
        {
            entered.TrySetResult(true);
            return read.Task;
        }, (elapsed, stall) => CreateProgress(0, elapsed, stall), null, null,
            "ReadTransition", 0, cts.Token,
            reportInterval: TimeSpan.FromMilliseconds(10), drainOnCancellation: true,
            timeoutRecovery: _ => { Interlocked.Increment(ref resets); return Task.CompletedTask; },
            usbReadTransition: true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            cts.Cancel();
            Assert.False(task.IsCompleted);
        }
        finally { read.TrySetResult(64); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, resets);
    }

    private static SanitizationProgress CreateProgress(long bytesProcessed, TimeSpan elapsed, TimeSpan stall)
    {
        return new SanitizationProgress
        {
            PhaseKind = SanitizationProgressPhase.Write,
            Phase = "Zápis nul",
            ProgressPercent = 10,
            BytesProcessed = bytesProcessed,
            TotalBytes = 10_000,
            CurrentOperationElapsed = elapsed,
            StallDuration = stall,
            EffectiveSpeedMBps = 0
        };
    }

    private sealed class CallbackProgress<T> : IProgress<T>
    {
        private readonly Action<T> _callback;

        public CallbackProgress(Action<T> callback)
        {
            _callback = callback;
        }

        public void Report(T value) => _callback(value);
    }
}
