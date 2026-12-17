using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class PowerSessionGuardTests
{
    private sealed class FakeSession(string? warning = null) : IPowerManagementSession
    {
        public string SessionId => "fake";
        public bool IsActive => true;
        public string? WarningMessage => warning;
        public Task RestoreAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    [Fact]
    public async Task BeginFailureReturnsWarningWithRootCauseInsteadOfThrowing()
    {
        var service = Substitute.For<IPowerManagementService>();
        service.BeginTestSessionAsync(Arg.Any<CancellationToken>())
            .Returns<Task<IPowerManagementSession>>(_ => Task.FromException<IPowerManagementSession>(
                new InvalidOperationException("systemd-inhibit is not available")));

        var result = await PowerSessionGuard.TryStartAsync(service, CancellationToken.None);

        Assert.Null(result.Session);
        Assert.NotNull(result.WarningMessage);
        Assert.Contains("systemd-inhibit is not available", result.WarningMessage);
        Assert.Contains(nameof(InvalidOperationException), result.WarningMessage);
    }

    [Fact]
    public async Task BeginCancellationIsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var service = Substitute.For<IPowerManagementService>();
        service.BeginTestSessionAsync(Arg.Any<CancellationToken>())
            .Returns<Task<IPowerManagementSession>>(_ => Task.FromCanceled<IPowerManagementSession>(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PowerSessionGuard.TryStartAsync(service, cts.Token));
    }

    [Fact]
    public async Task SessionWarningIsPropagatedToCaller()
    {
        var service = Substitute.For<IPowerManagementService>();
        service.BeginTestSessionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IPowerManagementSession>(new FakeSession("sleep could not be suppressed")));

        var result = await PowerSessionGuard.TryStartAsync(service, CancellationToken.None);

        Assert.NotNull(result.Session);
        Assert.Equal("sleep could not be suppressed", result.WarningMessage);
    }

    private sealed class StopFailingSession : IPowerManagementSession
    {
        public string SessionId => "failing";
        public bool IsActive => true;
        public Task RestoreAsync() => Task.FromException(new IOException("restore failed"));
        public void Dispose() => throw new InvalidOperationException("dispose failed");
    }

    [Fact]
    public async Task StopFailureReturnsWarningInsteadOfThrowingToWorkflow()
    {
        var warning = await PowerSessionGuard.TryStopAsync(new StopFailingSession());

        Assert.NotNull(warning);
        Assert.Contains("restore failed", warning);
        Assert.Contains("dispose failed", warning);
    }

    [Fact]
    public void DescribeHandlesEmptyExceptionMessage()
    {
        var text = PowerSessionGuard.Describe(new InvalidOperationException());

        Assert.Contains(nameof(InvalidOperationException), text);
        var inner = PowerSessionGuard.Describe(new IOException("outer", new InvalidOperationException("inner cause")));
        Assert.Contains("outer", inner);
        Assert.Contains("inner cause", inner);
    }

    [Fact]
    public async Task StopWithoutSessionIsSafe()
    {
        Assert.Null(await PowerSessionGuard.TryStopAsync(null));
    }
}
