using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SafeSanitizationPassTests
{
    [Theory]
    [InlineData(true, 4096, 4096, 0, false, false, true)]
    [InlineData(false, 4096, 4096, 0, false, false, false)]
    [InlineData(true, 4095, 4096, 0, false, false, false)]
    [InlineData(true, 4096, 4095, 0, false, false, false)]
    [InlineData(true, 4096, 4096, 1, false, false, false)]
    [InlineData(true, 4096, 4096, 0, true, false, false)]
    [InlineData(true, 4096, 4096, 0, false, true, false)]
    public async Task RequiresCompleteErrorFreePassAndDisablesPartitioning(bool success, long written,
        long read, int errors, bool partitioned, bool formatted, bool accepted)
    {
        var service = Substitute.For<IDiskSanitizationService>();
        var ct = TestContext.Current.CancellationToken;
        var expected = new SanitizationResult
        {
            Success = success, BytesWritten = written, BytesRead = read,
            ErrorsDetected = errors, PartitionCreated = partitioned, Formatted = formatted
        };
        service.SanitizeDiskAsync("test-device", 4096, false, false, string.Empty, null, ct)
            .Returns(Task.FromResult(expected));
        if (accepted)
            Assert.Same(expected, await SafeSanitizationPass.RunAsync(service, "test-device", 4096, null, ct));
        else
            await Assert.ThrowsAsync<IOException>(() => SafeSanitizationPass.RunAsync(service, "test-device", 4096, null, ct));
        await service.Received(1).SanitizeDiskAsync("test-device", 4096, false, false, string.Empty, null, ct);
    }

    [Fact]
    public async Task ForwardsConfirmedTargetIdentityToSanitizer()
    {
        var service = Substitute.For<IDiskSanitizationService>();
        var ct = TestContext.Current.CancellationToken;
        var expectedIdentity = new DiskChecker.Core.Models.SanitizationTargetIdentity("test-device", 4096, "ABC123");
        var expected = new SanitizationResult { Success = true, BytesWritten = 4096, BytesRead = 4096 };
        service.SanitizeDiskAsync("test-device", 4096, false, false, string.Empty, null, ct, expectedIdentity)
            .Returns(Task.FromResult(expected));

        Assert.Same(expected, await SafeSanitizationPass.RunAsync(service, "test-device", 4096, null, ct, expectedIdentity));
        await service.Received(1).SanitizeDiskAsync("test-device", 4096, false, false, string.Empty, null, ct, expectedIdentity);
    }

    [Fact]
    public async Task CancellationDoesNotReleaseCallerBeforeServiceReturns()
    {
        using var cts = new CancellationTokenSource();
        var service = Substitute.For<IDiskSanitizationService>();
        var release = new TaskCompletionSource<SanitizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.SanitizeDiskAsync("test-device", 4096, false, false, string.Empty, null, cts.Token)
            .Returns(release.Task);
        var task = SafeSanitizationPass.RunAsync(service, "test-device", 4096, null, cts.Token);
        cts.Cancel();
        Assert.False(task.IsCompleted);
        release.SetResult(new SanitizationResult { Success = true, BytesWritten = 4096, BytesRead = 4096 });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
