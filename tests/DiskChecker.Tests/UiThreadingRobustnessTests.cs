using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class UiThreadingRobustnessTests
{
    [Fact]
    public void NonBlockingUiQueue_PostReturnsImmediatelyAndDrainsInOrder()
    {
        var scheduled = new List<Action>();
        var queue = new NonBlockingUiActionDispatcher(action => scheduled.Add(action));
        var executed = new List<int>();

        queue.Post(() => executed.Add(1)); // must not run on the worker thread
        Assert.Empty(executed);
        Assert.Single(scheduled);

        queue.Post(() => executed.Add(2));
        queue.Post(() => executed.Add(3));
        Assert.Single(scheduled); // only one dispatch scheduled for the burst
        Assert.Empty(executed);

        scheduled[0]();
        Assert.Equal(new[] { 1, 2, 3 }, executed);
    }

    [Fact]
    public void NonBlockingUiQueue_StopDiscardsPendingActionsAndIgnoresLaterPosts()
    {
        var scheduled = new List<Action>();
        var queue = new NonBlockingUiActionDispatcher(action => scheduled.Add(action));
        var executed = 0;
        queue.Post(() => executed++);
        queue.Post(() => executed++);

        queue.Stop();
        queue.Post(() => executed++);
        scheduled[0]();

        Assert.Equal(0, executed);
        Assert.Single(scheduled);
    }

    [Fact]
    public async Task DiskCache_ConcurrentCallersShareSingleFlightRefresh()
    {
        var detection = Substitute.For<IDiskDetectionService>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<CoreDriveInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                started.TrySetResult();
                return release.Task;
            });
        var cache = new DiskCacheService(detection);
        var drives = new List<CoreDriveInfo> { new() { Path = "/dev/synth", Name = "Synthetic" } };

        var first = cache.GetDrivesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var second = cache.GetDrivesAsync();
        await Task.Delay(75, TestContext.Current.CancellationToken);

        Assert.False(second.IsCompleted); // must wait for the shared refresh, never return empty
        release.SetResult(drives);

        var firstResult = await first;
        var secondResult = await second;
        Assert.Single(firstResult);
        Assert.Single(secondResult);
        Assert.Equal("/dev/synth", secondResult[0].Path);
        await detection.Received(1).GetDrivesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DiskCache_FailedRefreshAllowsRetry()
    {
        var detection = Substitute.For<IDiskDetectionService>();
        var attempts = 0;
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                attempts++;
                if (attempts == 1) return Task.FromException<IReadOnlyList<CoreDriveInfo>>(new IOException("detect failed"));
                return Task.FromResult<IReadOnlyList<CoreDriveInfo>>(new[] { new CoreDriveInfo { Path = "/dev/ok" } });
            });
        var cache = new DiskCacheService(detection);

        await Assert.ThrowsAsync<IOException>(() => cache.GetDrivesAsync());
        var drives = await cache.GetDrivesAsync();

        Assert.Single(drives);
        Assert.Equal("/dev/ok", drives[0].Path);
        Assert.Equal(2, attempts);
    }
}
