using DiskChecker.Core.Interfaces;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class UsbReconnectWaitTests
{
    [Fact]
    public async Task ReconnectRequiresObservedRemovalThenReturn()
    {
        int present = 1;
        var unplug = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replug = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        var task = WindowsUsbReadRecovery.WaitForCycleAsync(
            () => Volatile.Read(ref present) != 0,
            state =>
            {
                if (state == SanitizationRecoveryState.DisconnectUsb) unplug.TrySetResult(true);
                if (state == SanitizationRecoveryState.ReconnectUsb) replug.TrySetResult(true);
            }, TimeSpan.FromMilliseconds(10), cts.Token);
        await unplug.Task.WaitAsync(cts.Token);
        Assert.False(task.IsCompleted);
        Assert.False(replug.Task.IsCompleted);
        Volatile.Write(ref present, 0);
        await replug.Task.WaitAsync(cts.Token);
        Assert.False(task.IsCompleted);
        Volatile.Write(ref present, 1);
        await task.WaitAsync(cts.Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopCancelsEitherManualWait(bool present)
    {
        using var cts = new CancellationTokenSource();
        var task = WindowsUsbReadRecovery.WaitForCycleAsync(
            () => present, _ => { }, TimeSpan.FromMilliseconds(10), cts.Token);
        Assert.False(task.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
