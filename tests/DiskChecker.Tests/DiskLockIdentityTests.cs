using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class DiskLockIdentityTests
{
    [Theory]
    [InlineData("/dev/sda", "/dev/sda", true)]
    [InlineData("/dev/sda", "/dev/sdb", false)]
    [InlineData("/dev/sda", "/dev/sda1", false)]
    [InlineData("/dev/nvme0n1", "/dev/nvme1n1", false)]
    [InlineData(@"\\.\PHYSICALDRIVE2", @"\\.\PhysicalDrive2", true)]
    [InlineData(@"\\.\PHYSICALDRIVE2", @"\\.\PHYSICALDRIVE12", false)]
    [InlineData(@"\\.\PhysicalDrive1", "/dev/sda", false)]
    [InlineData("SERIAL:ABC1", "SERIAL:XYZ1", false)]
    [InlineData("SERIAL:abc-1", "SERIAL:ABC1", true)]
    [InlineData("serial:abc_1", "SERIAL:ABC1", true)]
    [InlineData("SERIAL:ABC1", @"\\.\PhysicalDrive1", false)]
    [InlineData("SERIAL:", "SERIAL:", false)]
    [InlineData("", "/dev/sda", false)]
    public void IsSameDiskIdentifier_DoesNotExtractDigitsOrMixFamilies(
        string first, string second, bool expected)
    {
        Assert.Equal(expected, DriveIdentityResolver.IsSameDiskIdentifier(first, second));
    }

    [Fact]
    public void BuildLockIdentifier_PrefersReliableSerial()
    {
        var drive = new CoreDriveInfo { Path = @"/dev/sdb", SerialNumber = " WD-WMC1T1234567 " };

        Assert.Equal("SERIAL:WDWMC1T1234567", DriveIdentityResolver.BuildLockIdentifier(drive));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("UNKNOWN")]
    [InlineData("00000000")]
    [InlineData("TOBEFILLED")]
    public void BuildLockIdentifier_FallsBackToExactPathWhenSerialUnreliable(string? serial)
    {
        var drive = new CoreDriveInfo { Path = @"/dev/sdb", SerialNumber = serial };

        Assert.Equal("/dev/sdb", DriveIdentityResolver.BuildLockIdentifier(drive));
    }

    [Fact]
    public async Task SettingsService_SerialLocksMatchNormalizedSerialsOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DiskCheckerLockTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new SettingsService(dir);
            await service.LockDiskAsync("SERIAL:abc-1");

            Assert.True(await service.IsDiskLockedAsync("SERIAL:ABC1"));
            Assert.False(await service.IsDiskLockedAsync("SERIAL:XYZ1"));
            Assert.False(await service.IsDiskLockedAsync(@"\\.\PhysicalDrive1"));
            Assert.False(await service.IsDiskLockedAsync("/dev/nvme0n1"));

            await service.UnlockDiskAsync("SERIAL:ABC1");
            Assert.False(await service.IsDiskLockedAsync("SERIAL:ABC1"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsService_PathLocksMatchExactPathOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DiskCheckerLockTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new SettingsService(dir);
            await service.LockDiskAsync("/dev/sda");

            Assert.True(await service.IsDiskLockedAsync("/dev/sda"));
            Assert.False(await service.IsDiskLockedAsync("/dev/sdb"));
            Assert.False(await service.IsDiskLockedAsync("/dev/sda1"));
            Assert.False(await service.IsDiskLockedAsync("/dev/sd"));
            Assert.False(await service.IsDiskLockedAsync(@"\\.\PhysicalDrive7"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsService_DoesNotInjectWindowsSystemDiskLockOnLinux()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DiskCheckerLockTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new SettingsService(dir);
            var locked = await service.GetLockedDisksAsync();

            if (OperatingSystem.IsWindows())
            {
                Assert.Contains(@"\\.\PhysicalDrive0", locked);
            }
            else
            {
                Assert.DoesNotContain(@"\\.\PhysicalDrive0", locked);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static CoreDriveInfo GuardDisk() => new()
    {
        Path = "/dev/sdb",
        TotalSize = 500_000_000_000,
        SerialNumber = "ABC-1",
        IsPhysical = true,
        IsReady = true
    };

    private static ISettingsService SettingsWithLocks(params string[] locked)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetLockedDisksAsync().Returns(Task.FromResult(new List<string>(locked)));
        return settings;
    }

    [Theory]
    [InlineData("SERIAL:ABC1", true)]
    [InlineData("SERIAL:XYZ1", false)]
    [InlineData("/dev/sdb", true)]
    [InlineData("/dev/sda", false)]
    public async Task Guard_MatchesLockByStableSerialOrLegacyPath(string lockedIdentifier, bool rejected)
    {
        var original = GuardDisk();
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDriveAsync(original.Path, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CoreDriveInfo?>(GuardDisk()));
        var guard = new DestructiveTargetGuard(detection, SettingsWithLocks(lockedIdentifier));

        var verify = () => guard.VerifyAsync(
            DestructiveTargetIdentity.Capture(original), original.Path, TestContext.Current.CancellationToken);

        if (rejected)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(verify);
            Assert.Contains("locked", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            await verify();
        }
    }
}
