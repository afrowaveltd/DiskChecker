using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class DiskStreamIoWatchdogTests
{
    [Fact]
    public async Task CancellationWaitsForOutstandingSynchronousRequest()
    {
        using var cts = new CancellationTokenSource();
        using var release = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testToken = TestContext.Current.CancellationToken;
        var task = DiskStreamIoWatchdog.RunAsync(() =>
        {
            started.TrySetResult(true);
            release.Wait(testToken);
            return 42;
        }, "Restore flush", 4096, null, cts.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
            cts.Cancel();
            Assert.False(task.IsCompleted);
        }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task StreamReadReturnsOnlyCompletedBytes()
    {
        using var stream = new MemoryStream(new byte[] { 1, 2, 3 });
        var buffer = new byte[8];
        var read = await DiskStreamIoWatchdog.RunAsync(() => stream.Read(buffer, 0, buffer.Length),
            "Restore verify", 0, null, TestContext.Current.CancellationToken);
        Assert.Equal(3, read);
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer[..read]);
    }
}
