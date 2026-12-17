using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class LinuxSanitizationSafetyTests
{
    private const string OtherDeviceMountInfo =
        "36 35 8:0 / / rw,relatime shared:1 - ext4 /dev/sdb1 rw\n";
    private const string SwapsHeader =
        "Filename\t\t\t\tType\t\tSize\t\tUsed\t\tPriority\n";

    private static string MountInfoWithTarget(string mountPoint = "/", string source = "/dev/sda1") =>
        $"36 35 8:0 / {mountPoint} rw,relatime shared:1 - ext4 {source} rw\n";

    [Theory]
    [InlineData("/dev/sda")]
    [InlineData("/dev/sdb")]
    [InlineData("/dev/vda")]
    [InlineData("/dev/hda")]
    [InlineData("/dev/xvda")]
    [InlineData("/dev/nvme0n1")]
    [InlineData("/dev/nvme2n10")]
    [InlineData("/dev/mmcblk0")]
    public void NormalizeDevicePath_AcceptsWholeDiskDevices(string input)
    {
        Assert.Equal(input, LinuxDiskSanitizationService.NormalizeDevicePath(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sda")]
    [InlineData("PhysicalDrive0")]
    [InlineData(@"\\.\PhysicalDrive1")]
    [InlineData("/dev/sda1")]
    [InlineData("/dev/nvme0n1p1")]
    [InlineData("/dev/mapper/vg-root")]
    [InlineData("/dev/dm-0")]
    [InlineData("/dev/loop0")]
    [InlineData("/dev/md0")]
    [InlineData("/dev/../dev/sda")]
    [InlineData("/dev/sda ")]
    [InlineData(" /dev/sda")]
    public void NormalizeDevicePath_RejectsGuessedOrNonWholeDiskPaths(string? input)
    {
        Assert.Throws<ArgumentException>(() => LinuxDiskSanitizationService.NormalizeDevicePath(input));
    }

    [Fact]
    public async Task SanitizeDiskAsync_RejectsGuessedPathWithoutRunningCommands()
    {
        var service = new LinuxDiskSanitizationService();

        var result = await service.SanitizeDiskAsync(
            @"\\.\PhysicalDrive1", 1024 * 1024, createPartition: false, format: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Refusing", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseMountedTargets_MatchesDeviceAndItsPartitionsOnly()
    {
        const string mountInfo =
            "36 35 98:0 / / rw,relatime shared:1 - ext4 /dev/sda1 rw\n" +
            "37 35 98:1 / /mnt/data rw,relatime shared:2 - ext4 /dev/sda2 rw\n" +
            "38 35 98:2 / /other rw,relatime shared:3 - ext4 /dev/sdb1 rw\n" +
            "39 35 98:3 / /sneaky rw,relatime shared:4 - ext4 /dev/sdaa1 rw\n" +
            "40 35 98:4 / /mnt/my\\040disk rw,relatime shared:5 - ext4 /dev/sda3 rw\n";

        var targets = LinuxMountInfo.ParseMountedTargets(mountInfo, "/dev/sda");

        Assert.Equal(new[] { "/", "/mnt/data", "/mnt/my disk" }, targets.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void ParseMountedTargets_MatchesNvmePartitions()
    {
        const string mountInfo =
            "36 35 259:1 / / rw,relatime shared:1 - ext4 /dev/nvme0n1p2 rw\n" +
            "37 35 259:2 / /boot rw,relatime shared:2 - ext4 /dev/nvme1n1p1 rw\n";

        var targets = LinuxMountInfo.ParseMountedTargets(mountInfo, "/dev/nvme0n1");

        Assert.Equal(new[] { "/" }, targets);
    }

    [Fact]
    public void ParseMountedTargets_EmptyOrInvalidContentReturnsEmpty()
    {
        Assert.Empty(LinuxMountInfo.ParseMountedTargets(null, "/dev/sda"));
        Assert.Empty(LinuxMountInfo.ParseMountedTargets("", "/dev/sda"));
        Assert.Empty(LinuxMountInfo.ParseMountedTargets("not a mountinfo line", "/dev/sda"));
        Assert.Empty(LinuxMountInfo.ParseMountedTargets(MountInfoWithTarget(), "/dev/sdb"));
    }

    [Fact]
    public void ParseActiveSwaps_MatchesDeviceAndItsPartitionsOnly()
    {
        const string swaps = SwapsHeader +
            "/dev/sda2                partition\t1048572\t0\t-2\n" +
            "/dev/sdb1                partition\t1048572\t0\t-3\n" +
            "/swapfile                file\t\t1048572\t0\t-4\n";

        Assert.Equal(new[] { "/dev/sda2" }, LinuxMountInfo.ParseActiveSwaps(swaps, "/dev/sda"));
        Assert.Empty(LinuxMountInfo.ParseActiveSwaps(swaps, "/dev/sdc"));
        Assert.Empty(LinuxMountInfo.ParseActiveSwaps(SwapsHeader, "/dev/sda"));
    }

    [Fact]
    public void UnescapeOctal_DecodesProcfsEscapes()
    {
        Assert.Equal("/mnt/my disk", LinuxMountInfo.UnescapeOctal("/mnt/my\\040disk"));
        Assert.Equal("/mnt/a\\b", LinuxMountInfo.UnescapeOctal("/mnt/a\\134b"));
    }

    [Fact]
    public async Task UnmountAllPartitions_UsesArgumentListAndUnmountsMountedTarget()
    {
        var unmounted = false;
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var service = new LinuxDiskSanitizationService(
            null,
            path => path switch
            {
                "/proc/self/mountinfo" => unmounted ? OtherDeviceMountInfo : MountInfoWithTarget("/mnt/test\\040disk"),
                "/proc/swaps" => SwapsHeader,
                _ => null
            },
            (file, args, _) =>
            {
                calls.Add((file, args));
                if (file == "umount")
                {
                    unmounted = true;
                    return Task.FromResult(new CommandExecutionResult(0, "", ""));
                }

                return Task.FromResult(new CommandExecutionResult(1, "", "unexpected command"));
            });

        await service.UnmountAllPartitionsAsync("/dev/sda", TestContext.Current.CancellationToken);

        var call = Assert.Single(calls);
        Assert.Equal("umount", call.File);
        Assert.Equal(new[] { "/mnt/test disk" }, call.Args);
        Assert.DoesNotContain(call.Args, arg => arg.Contains('|') || arg.Contains("grep", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnmountAllPartitions_FailsClosedWhenUnmountFails()
    {
        var service = new LinuxDiskSanitizationService(
            null,
            path => path == "/proc/self/mountinfo" ? MountInfoWithTarget() : SwapsHeader,
            (_, _, _) => Task.FromResult(new CommandExecutionResult(1, "", "target is busy")));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UnmountAllPartitionsAsync("/dev/sda", TestContext.Current.CancellationToken));

        Assert.Contains("target is busy", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnmountAllPartitions_FailsClosedWhenMountPersistsAfterUnmount()
    {
        var service = new LinuxDiskSanitizationService(
            null,
            path => path == "/proc/self/mountinfo" ? MountInfoWithTarget() : SwapsHeader,
            (_, _, _) => Task.FromResult(new CommandExecutionResult(0, "", "")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UnmountAllPartitionsAsync("/dev/sda", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnmountAllPartitions_FailsClosedWhenMountInfoUnavailable()
    {
        var called = false;
        var service = new LinuxDiskSanitizationService(
            null,
            path => path == "/proc/swaps" ? SwapsHeader : null,
            (_, _, _) =>
            {
                called = true;
                return Task.FromResult(new CommandExecutionResult(0, "", ""));
            });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UnmountAllPartitionsAsync("/dev/sda", TestContext.Current.CancellationToken));

        Assert.False(called);
    }

    [Fact]
    public async Task UnmountAllPartitions_SwapsOffActiveSwapOnDevice()
    {
        var swappedOff = false;
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var service = new LinuxDiskSanitizationService(
            null,
            path => path switch
            {
                "/proc/self/mountinfo" => OtherDeviceMountInfo,
                "/proc/swaps" => swappedOff
                    ? SwapsHeader
                    : SwapsHeader + "/dev/sda2 partition 1048572 0 -2\n",
                _ => null
            },
            (file, args, _) =>
            {
                calls.Add((file, args));
                if (file == "swapoff")
                {
                    swappedOff = true;
                    return Task.FromResult(new CommandExecutionResult(0, "", ""));
                }

                return Task.FromResult(new CommandExecutionResult(1, "", "unexpected command"));
            });

        await service.UnmountAllPartitionsAsync("/dev/sda", TestContext.Current.CancellationToken);

        var call = Assert.Single(calls);
        Assert.Equal("swapoff", call.File);
        Assert.Equal(new[] { "/dev/sda2" }, call.Args);
    }

    [Fact]
    public async Task EnsureDeviceNotMounted_RefusesMountedDeviceAndActiveSwap()
    {
        var mountedService = new LinuxDiskSanitizationService(
            null,
            path => path == "/proc/self/mountinfo" ? MountInfoWithTarget() : SwapsHeader,
            (_, _, _) => Task.FromResult(new CommandExecutionResult(0, "", "")));

        var mountEx = await Assert.ThrowsAsync<IOException>(
            () => mountedService.EnsureDeviceNotMountedAsync("/dev/sda", TestContext.Current.CancellationToken));
        Assert.Contains("/dev/sda", mountEx.Message, StringComparison.Ordinal);
        Assert.Contains("(/", mountEx.Message, StringComparison.Ordinal);

        var swapService = new LinuxDiskSanitizationService(
            null,
            path => path == "/proc/self/mountinfo"
                ? OtherDeviceMountInfo
                : SwapsHeader + "/dev/sda2 partition 1048572 0 -2\n",
            (_, _, _) => Task.FromResult(new CommandExecutionResult(0, "", "")));

        var swapEx = await Assert.ThrowsAsync<IOException>(
            () => swapService.EnsureDeviceNotMountedAsync("/dev/sda", TestContext.Current.CancellationToken));
        Assert.Contains("/dev/sda2", swapEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureDeviceNotMounted_AllowsUnmountedDevice()
    {
        var service = new LinuxDiskSanitizationService(
            null,
            path => path == "/proc/self/mountinfo" ? OtherDeviceMountInfo : SwapsHeader,
            (_, _, _) => Task.FromResult(new CommandExecutionResult(0, "", "")));

        await service.EnsureDeviceNotMountedAsync("/dev/sda", TestContext.Current.CancellationToken);
    }

    [Fact]
    public void DirectOpenFlags_IncludeExclusiveOpen()
    {
        const int linuxOExcl = 0x80;

        Assert.NotEqual(0, LinuxDiskSanitizationService.GetDirectOpenFlags() & linuxOExcl);
    }
}
