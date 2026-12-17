using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.ViewModels;
using Xunit;

namespace DiskChecker.Tests;

public sealed class WindowsSystemDiskDetectionTests
{
    private static IEnumerable<CoreDriveInfo> Drives() => new[]
    {
        new CoreDriveInfo { Path = @"\\.\PHYSICALDRIVE2", Name = "Disk 2", IsPhysical = true },
        new CoreDriveInfo { Path = @"\\.\PHYSICALDRIVE12", Name = "Disk 12", IsPhysical = true }
    };

    [Theory]
    [InlineData(@"D:\Windows\System32", "D:")]
    [InlineData(@"d:\", "D:")]
    [InlineData(@"C:\Windows", "C:")]
    [InlineData("/usr/share", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void GetSystemDriveRoot_ReturnsOnlyDriveLetterRoots(string? systemDirectory, string? expected)
    {
        Assert.Equal(expected, DiskDetectionService.GetSystemDriveRoot(systemDirectory));
    }

    [Fact]
    public void BuildSystemDiskLookupScript_UsesDetectedSystemDriveLetter()
    {
        var script = DiskDetectionService.BuildSystemDiskLookupScript('D');

        Assert.Contains("DriveLetter 'D'", script);
        Assert.DoesNotContain("DriveLetter 'C'", script);
    }

    [Theory]
    [InlineData('1')]
    [InlineData('\\')]
    [InlineData('\'')]
    public void BuildSystemDiskLookupScript_RejectsInvalidDriveLetter(char letter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskDetectionService.BuildSystemDiskLookupScript(letter));
    }

    [Theory]
    [InlineData("3\n", 3)]
    [InlineData(" 12 \r\n", 12)]
    [InlineData("", null)]
    [InlineData("not-a-number", null)]
    [InlineData("1\n2\n", null)]
    [InlineData("-1\n", null)]
    public void ParseSystemDiskNumber_ReturnsSingleKnownNumberOrNull(string output, int? expected)
    {
        Assert.Equal(expected, DiskDetectionService.ParseSystemDiskNumber(output));
    }

    [Fact]
    public async Task ResolveSystemDiskIdentity_UsesSystemDriveLetterAndParsesDiskNumber()
    {
        string? capturedScript = null;
        var service = new DiskDetectionService(null, (fileName, args, _) =>
        {
            Assert.Equal("powershell.exe", fileName);
            capturedScript = args[^1];
            return Task.FromResult<string?>("3\n");
        });

        var (path, number) = await service.ResolveSystemDiskIdentityAsync(@"E:\", CancellationToken.None);

        Assert.Equal(3, number);
        Assert.Equal(@"\\.\PHYSICALDRIVE3", path);
        Assert.NotNull(capturedScript);
        Assert.Contains("DriveLetter 'E'", capturedScript);
    }

    [Fact]
    public async Task ResolveSystemDiskIdentity_AmbiguousOrInvalidResultFailsClosed()
    {
        var runner = new List<(string File, IReadOnlyList<string> Args)>();
        var service = new DiskDetectionService(null, (fileName, args, _) =>
        {
            runner.Add((fileName, args));
            return Task.FromResult<string?>("1\n2\n");
        });

        var (path, number) = await service.ResolveSystemDiskIdentityAsync(@"D:\", CancellationToken.None);

        Assert.Null(path);
        Assert.Null(number);
        Assert.Single(runner);
    }

    [Fact]
    public async Task ResolveSystemDiskIdentity_InvalidRootDoesNotInvokeCommands()
    {
        var called = false;
        var service = new DiskDetectionService(null, (_, _, _) =>
        {
            called = true;
            return Task.FromResult<string?>("1");
        });

        var (path, number) = await service.ResolveSystemDiskIdentityAsync("/usr", CancellationToken.None);

        Assert.Null(path);
        Assert.Null(number);
        Assert.False(called);
    }

    [Fact]
    public void ApplySystemDiskProtection_MarksExactDiskNumberOnly()
    {
        var drives = Drives().ToList();

        DiskDetectionService.ApplySystemDiskProtection(drives, 2);

        Assert.True(drives.Single(d => d.Path == @"\\.\PHYSICALDRIVE2").IsSystemDisk);
        Assert.False(drives.Single(d => d.Path == @"\\.\PHYSICALDRIVE12").IsSystemDisk);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(99)]
    public void ApplySystemDiskProtection_UnknownOrMissingDisk_ProtectsAllDrives(int? number)
    {
        var drives = Drives().ToList();

        DiskDetectionService.ApplySystemDiskProtection(drives, number);

        Assert.All(drives, d => Assert.True(d.IsSystemDisk));
    }

    [Fact]
    public void SmartCheckPlaceholder_UsesDetectionFlagInsteadOfPathHeuristic()
    {
        var driveZeroNotSystem = new CoreDriveInfo
        {
            Path = @"\\.\PHYSICALDRIVE0",
            Name = "Data disk",
            IsPhysical = true,
            IsSystemDisk = false
        };
        var weirdSystemPath = new CoreDriveInfo
        {
            Path = "/dev/sda",
            Name = "System disk",
            IsPhysical = true,
            IsSystemDisk = true
        };

        var first = SmartCheckViewModel.CreateDiskListPlaceholder(driveZeroNotSystem, "-", "...");
        var second = SmartCheckViewModel.CreateDiskListPlaceholder(weirdSystemPath, "-", "...");

        Assert.False(first.IsSystemDisk);
        Assert.Equal(string.Empty, first.IsSystemDiskLabel);
        Assert.True(second.IsSystemDisk);
        Assert.NotEqual(string.Empty, second.IsSystemDiskLabel);
    }
}
