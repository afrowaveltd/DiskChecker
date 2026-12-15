using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class DestructiveTargetGuardTests
{
    private static CoreDriveInfo Disk(string serial = "SERIAL123") => new()
    {
        Path = "/dev/sdb", TotalSize = 500_000_000_000, SerialNumber = serial,
        IsPhysical = true, IsReady = true
    };

    private static ISettingsService Settings(params string[] locked)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetLockedDisksAsync().Returns(Task.FromResult(new List<string>(locked)));
        return settings;
    }

    [Fact]
    public async Task UnchangedDevicePasses()
    {
        var detection = Substitute.For<IDiskDetectionService>();
        var original = Disk();
        detection.GetDriveAsync(original.Path, Arg.Any<CancellationToken>()).Returns(Task.FromResult<CoreDriveInfo?>(Disk()));
        await new DestructiveTargetGuard(detection, Settings())
            .VerifyAsync(DestructiveTargetIdentity.Capture(original), original.Path, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("replacement")]
    [InlineData("capacity")]
    [InlineData("system")]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("locked")]
    [InlineData("original-system")]
    [InlineData("original-unknown")]
    public async Task RejectsChangedOrUnverifiableDevice(string failure)
    {
        var detection = Substitute.For<IDiskDetectionService>();
        var original = Disk();
        CoreDriveInfo? current = Disk();
        switch (failure)
        {
            case "replacement": current.SerialNumber = "OTHER987"; break;
            case "capacity": current.TotalSize--; break;
            case "system": current.IsSystemDisk = true; break;
            case "missing": current = null; break;
            case "unknown": current.SerialNumber = "UNKNOWN"; break;
            case "original-system": original.IsSystemDisk = true; break;
            case "original-unknown": original.SerialNumber = null; break;
        }
        detection.GetDriveAsync(original.Path, Arg.Any<CancellationToken>()).Returns(Task.FromResult(current));
        var settings = failure == "locked" ? Settings(original.Path) : Settings();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DestructiveTargetGuard(detection, settings).VerifyAsync(
                DestructiveTargetIdentity.Capture(original), original.Path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("WD-EXAMPLE12345", false, true)]
    [InlineData("WD-REPLACEMENT", false, false)]
    [InlineData("WD-EXAMPLE12345", true, false)]
    [InlineData(null, false, false)]
    public async Task SmartSelectedSerialRequiresMatchingFreshSmartIdentity(string? freshSerial, bool cached, bool allowed)
    {
        var original = Disk("WD-EXAMPLE12345");
        original.SerialNumberFromSmart = true;
        var live = Disk("USB-BRIDGE-1234");
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDriveAsync(original.Path, Arg.Any<CancellationToken>()).Returns(Task.FromResult<CoreDriveInfo?>(live));
        var smart = Substitute.For<ISmartaProvider>();
        smart.GetFreshSmartaDataAsync(original.Path, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SmartaData?>(freshSerial == null ? null :
                new SmartaData { SerialNumber = freshSerial, IsFromCache = cached }));
        var guard = new DestructiveTargetGuard(detection, Settings(), smart);
        var verify = () => guard.VerifyAsync(DestructiveTargetIdentity.Capture(original), original.Path, TestContext.Current.CancellationToken);
        if (allowed)
            await verify();
        else
            await Assert.ThrowsAsync<InvalidOperationException>(verify);
        await smart.Received(1).GetFreshSmartaDataAsync(original.Path, Arg.Any<CancellationToken>());
        await smart.DidNotReceive().GetSmartaDataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SmartIdentityCannotOverrideChangedCapacityOrProtectedDisk()
    {
        var original = Disk("WD-EXAMPLE12345");
        original.SerialNumberFromSmart = true;
        var live = Disk("USB-BRIDGE-1234");
        live.TotalSize--;
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDriveAsync(original.Path, Arg.Any<CancellationToken>()).Returns(Task.FromResult<CoreDriveInfo?>(live));
        var smart = Substitute.For<ISmartaProvider>();
        var guard = new DestructiveTargetGuard(detection, Settings(), smart);
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.VerifyAsync(
            DestructiveTargetIdentity.Capture(original), original.Path, TestContext.Current.CancellationToken));
        live.TotalSize = original.TotalSize;
        live.IsSystemDisk = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.VerifyAsync(
            DestructiveTargetIdentity.Capture(original), original.Path, TestContext.Current.CancellationToken));
        await smart.DidNotReceive().GetFreshSmartaDataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EliminationIdentityPassesWhenTargetIsOnlyUnidentifiedDisk()
    {
        var original = Disk();
        original.SerialNumber = null;
        original.OsSerialNumber = null;
        var peers = new List<CoreDriveInfo>
        {
            new() { Path = "/dev/sda", TotalSize = 1_000, SerialNumber = "SYS-SERIAL-1234", OsSerialNumber = "SYS-SERIAL-1234", IsPhysical = true, IsReady = true, IsSystemDisk = true },
            new() { Path = "/dev/sdc", TotalSize = 1_000, SerialNumber = "DATA-SERIAL-1234", OsSerialNumber = "DATA-SERIAL-1234", IsPhysical = true, IsReady = true }
        };
        var drives = new List<CoreDriveInfo>(peers) { original };
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CoreDriveInfo>>(drives));

        await new DestructiveTargetGuard(detection, Settings()).VerifyAsync(
            DestructiveTargetIdentity.Capture(original), original.Path,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EliminationIdentityPassesWithSystemDiskAndUnknownTarget()
    {
        var original = Disk();
        original.SerialNumber = null;
        original.OsSerialNumber = null;
        var system = new CoreDriveInfo
        {
            Path = "/dev/sda", TotalSize = 1_000, SerialNumber = "SYS-SERIAL-1234",
            OsSerialNumber = "SYS-SERIAL-1234", IsPhysical = true, IsReady = true, IsSystemDisk = true
        };
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CoreDriveInfo>>(
                new List<CoreDriveInfo> { system, original }));

        await new DestructiveTargetGuard(detection, Settings()).VerifyAsync(
            DestructiveTargetIdentity.Capture(original), original.Path,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EliminationIdentityRefusesWithSingleDiskOnly()
    {
        var original = Disk();
        original.SerialNumber = null;
        original.OsSerialNumber = null;
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CoreDriveInfo>>(
                new List<CoreDriveInfo> { original }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DestructiveTargetGuard(detection, Settings()).VerifyAsync(
                DestructiveTargetIdentity.Capture(original), original.Path,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IdentitySnapshotIsNotChangedWhenUiSelectionObjectIsMutated()
    {
        var detection = Substitute.For<IDiskDetectionService>();
        var original = Disk();
        var identity = DestructiveTargetIdentity.Capture(original);
        original.SerialNumber = "OTHER987";
        detection.GetDriveAsync(original.Path, Arg.Any<CancellationToken>()).Returns(Task.FromResult<CoreDriveInfo?>(original));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DestructiveTargetGuard(detection, Settings()).VerifyAsync(
                identity, original.Path, TestContext.Current.CancellationToken));
    }
}
