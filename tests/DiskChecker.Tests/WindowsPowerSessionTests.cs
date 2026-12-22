using System.Collections.Generic;
using System.Diagnostics;
using DiskChecker.Infrastructure.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class WindowsPowerSessionTests
{
    [Fact]
    public void FailedSleepPreventionReturnsNonFatalWarningWithDetails()
    {
        var session = new WindowsPowerSession(
            null,
            _ => 0,
            () => null,
            _ => { });

        Assert.NotNull(session.WarningMessage);
        Assert.Contains("sleep prevention", session.WarningMessage, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SetThreadExecutionState", session.WarningMessage);
        Assert.False(session.IsActive);
        session.Dispose(); // must not throw even after failed initialization
    }

    [Fact]
    public async Task SuccessfulSessionPreventsSleepAndDisposeActuallyRestoresState()
    {
        var flags = new List<uint>();
        ProcessPriorityClass? written = null;
        ProcessPriorityClass? restored = null;
        var session = new WindowsPowerSession(
            null,
            current =>
            {
                flags.Add(current);
                return 1;
            },
            () => ProcessPriorityClass.Normal,
            priority =>
            {
                if (written == null) written = priority;
                else restored = priority;
            });

        Assert.True(session.IsActive);
        Assert.Null(session.WarningMessage);
        Assert.Equal(ProcessPriorityClass.High, written);
        Assert.Contains(WindowsPowerSession.EsContinuous | WindowsPowerSession.EsSystemRequired |
                        WindowsPowerSession.EsDisplayRequired, flags);

        // Regression: Dispose used to set _disposed before RestoreAsync, skipping restore entirely.
        session.Dispose();

        Assert.False(session.IsActive);
        Assert.Equal(ProcessPriorityClass.Normal, restored);
        Assert.Contains(WindowsPowerSession.EsContinuous, flags);
        Assert.Equal(2, flags.Count);
    }

    [Fact]
    public async Task RestoreIsIdempotentAndSafe()
    {
        var calls = 0;
        var session = new WindowsPowerSession(
            null,
            _ => { calls++; return 1; },
            () => null,
            _ => { });

        await session.RestoreAsync();
        await session.RestoreAsync();
        session.Dispose();
        session.Dispose();

        Assert.Equal(2, calls); // start + restore once; second restore/dispose are no-ops
        Assert.False(session.IsActive);
    }
}
