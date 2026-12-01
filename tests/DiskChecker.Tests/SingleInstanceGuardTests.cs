using System;
using System.Threading;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void CompetingThreadCannotAcquireAndReleaseAllowsNextRun()
    {
        var name = "DiskChecker-Test-" + Guid.NewGuid().ToString("N");
        using (var first = SingleInstanceGuard.TryAcquire(name))
        {
            Assert.NotNull(first);
            bool acquired = true;
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var second = SingleInstanceGuard.TryAcquire(name);
                    acquired = second != null;
                }
                catch (Exception ex) { error = ex; }
            });
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
            Assert.Null(error);
            Assert.False(acquired);
        }
        using var next = SingleInstanceGuard.TryAcquire(name);
        Assert.NotNull(next);
    }
}
