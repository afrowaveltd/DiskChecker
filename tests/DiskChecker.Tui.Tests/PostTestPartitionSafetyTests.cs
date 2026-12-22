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
    public async Task NativePromptsUseSelectedFileSystemWithoutConsoleAsk()
    {
        using var harness = TestHarness.Create(language: "en");
        var warnings = new List<string>();
        var sanitizer = NSubstitute.Substitute.For<IDiskSanitizationService>();
        sanitizer.GetSupportedFileSystemsAsync(NSubstitute.Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { "ext4", "xfs" }));
        sanitizer.CreatePartitionWithFileSystemAsync(
                NSubstitute.Arg.Any<string>(), NSubstitute.Arg.Any<string>(), NSubstitute.Arg.Any<string>(),
                NSubstitute.Arg.Any<IProgress<SanitizationProgress>?>(), NSubstitute.Arg.Any<CancellationToken>(),
                NSubstitute.Arg.Any<SanitizationTargetIdentity?>())
            .Returns(Task.FromResult(new SanitizationResult { Success = true, FileSystem = "xfs" }));
        var disk = new CoreDriveInfo
        {
            Path = "/dev/synthetic-native", Name = "Synthetic Native", Model = "Synthetic Native",
            SerialNumber = "NATIVE-PROMPT-FIXTURE", TotalSize = 4096, IsPhysical = true
        };
        var prompts = new TuiPartitionPrompts(
            (_, _, _) => true,
            (title, message) => warnings.Add(title + ":" + message),
            (_, _) => throw new InvalidOperationException("Console Ask must not be used with native selection."),
            options => options[1]);

        var result = await PostTestPartitionPreparation.OfferAsync(
            harness.Context, sanitizer, disk.Path, disk.Name,
            TestContext.Current.CancellationToken,
            SanitizationTargetIdentity.FromDrive(disk),
            (_, _) => Task.CompletedTask,
            prompts);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal("xfs", result.FileSystem);
        Assert.Empty(warnings);
        await sanitizer.Received(1).CreatePartitionWithFileSystemAsync(
            disk.Path, "xfs", "SCCM", NSubstitute.Arg.Any<IProgress<SanitizationProgress>?>(),
            NSubstitute.Arg.Any<CancellationToken>(), SanitizationTargetIdentity.FromDrive(disk));
    }

    [Fact]
    public async Task NativePromptCancellationCreatesNoPartition()
    {
        using var harness = TestHarness.Create(language: "en");
        var sanitizer = NSubstitute.Substitute.For<IDiskSanitizationService>();
        sanitizer.GetSupportedFileSystemsAsync(NSubstitute.Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { "ext4", "xfs" }));
        var disk = new CoreDriveInfo
        {
            Path = "/dev/synthetic-native-cancel", Name = "Synthetic Native Cancel", Model = "Synthetic Native Cancel",
            SerialNumber = "NATIVE-CANCEL-FIXTURE", TotalSize = 4096, IsPhysical = true
        };
        var prompts = new TuiPartitionPrompts(
            (_, _, _) => true,
            (_, _) => { },
            (_, _) => null,
            _ => null);

        var result = await PostTestPartitionPreparation.OfferAsync(
            harness.Context, sanitizer, disk.Path, disk.Name,
            TestContext.Current.CancellationToken,
            SanitizationTargetIdentity.FromDrive(disk),
            (_, _) => Task.CompletedTask,
            prompts);

        Assert.Null(result);
        await sanitizer.DidNotReceive().CreatePartitionWithFileSystemAsync(
            NSubstitute.Arg.Any<string>(), NSubstitute.Arg.Any<string>(), NSubstitute.Arg.Any<string>(),
            NSubstitute.Arg.Any<IProgress<SanitizationProgress>?>(), NSubstitute.Arg.Any<CancellationToken>(),
            NSubstitute.Arg.Any<SanitizationTargetIdentity?>());
    }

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
