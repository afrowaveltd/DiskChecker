using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class PostTestPartitionSafetyTests
{
    [Fact]
    public async Task ChangedTargetFailsClosedBeforePartitionCreation()
    {
        using var harness = TestHarness.Create();
        harness.Io.EnqueueConfirm(true); // offer new GPT partition
        harness.Io.EnqueueConfirm(true); // destructive format confirmation
        var sanitizer = Substitute.For<IDiskSanitizationService>();
        sanitizer.GetSupportedFileSystemsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { "NTFS" }));
        var disk = new CoreDriveInfo
        {
            Path = "/dev/synthetic-post-test", Name = "Synthetic SSD", Model = "Synthetic SSD",
            SerialNumber = "POST-TEST-FIXTURE", TotalSize = 4096, IsPhysical = true
        };
        bool verified = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PostTestPartitionPreparation.OfferAsync(
                harness.Context, sanitizer, disk.Path, disk.Name,
                TestContext.Current.CancellationToken,
                SanitizationTargetIdentity.FromDrive(disk),
                (path, ct) =>
                {
                    verified = true;
                    Assert.Equal(disk.Path, path);
                    throw new InvalidOperationException("Synthetic identity mismatch");
                }));

        Assert.True(verified);
        Assert.Contains("identity mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
        await sanitizer.DidNotReceive().CreatePartitionWithFileSystemAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SanitizationProgress>?>(),
            Arg.Any<CancellationToken>(), Arg.Any<SanitizationTargetIdentity?>());
    }
}
