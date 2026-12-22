using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class LinuxTargetIdentityTests
{
    private const long Capacity = 1024;

    private static LinuxDiskSanitizationService CreateService(
        SanitizationCommandRunnerAsync runner,
        ISmartaProvider? smart = null) =>
        new(null, _ => null, runner, smart);

    private static SanitizationCommandRunnerAsync OsSerialRunner(
        string? serial, string? size = "1024") =>
        (file, args, _) =>
        {
            if (file != "lsblk") return Task.FromResult(new CommandExecutionResult(1, "", "unexpected"));
            if (args.Contains("SERIAL")) return Task.FromResult(new CommandExecutionResult(0, serial ?? "", ""));
            if (args.Contains("SIZE")) return Task.FromResult(new CommandExecutionResult(0, size ?? "", ""));
            return Task.FromResult(new CommandExecutionResult(1, "", "unexpected"));
        };

    [Theory]
    [InlineData(Capacity, true)]
    [InlineData(Capacity * 2, false)]
    public async Task PartitionRecheckUsesConfirmedCapacityAndFreshEnumeration(long actualSize, bool matches)
    {
        const string path = "/dev/sdz";
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<CoreDriveInfo>>(new List<CoreDriveInfo>
            {
                new() { Path = "/dev/sda", IsPhysical = true, IsSystemDisk = true, SerialNumber = "SYS-SYNTHETIC-01" },
                new() { Path = path, IsPhysical = true, IsReady = true, TotalSize = actualSize }
            }));
        var service = new LinuxDiskSanitizationService(diskDetection: detection);
        var target = new SanitizationTargetIdentity(path, Capacity, "", UseEliminationIdentity: true);
        var error = await service.VerifyExpectedTargetAsync(
            path, 0, target, TestContext.Current.CancellationToken, checkCapacity: false);
        if (matches) Assert.Null(error);
        else Assert.NotNull(error);
    }

    [Fact]
    public async Task VerifyExpectedTarget_AcceptsMatchingFreshOsIdentity()
    {
        var service = CreateService(OsSerialRunner("ABC-123"));
        var expected = new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123");

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.Null(error);
    }

    [Fact]
    public async Task VerifyExpectedTarget_RejectsMissingExpectedIdentity()
    {
        var service = CreateService(OsSerialRunner("ABC123"));

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, null, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("potvrzen", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyExpectedTarget_RejectsRenamedPath()
    {
        var service = CreateService(OsSerialRunner("ABC123"));
        var expected = new SanitizationTargetIdentity("/dev/sdb", Capacity, "ABC123");

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("přejmenov", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyExpectedTarget_RejectsCapacityChange()
    {
        var service = CreateService(OsSerialRunner("ABC123"));

        var error = await service.VerifyExpectedTargetAsync(
            "/dev/sda", Capacity, new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123"), CancellationToken.None);

        Assert.Null(error);
        error = await service.VerifyExpectedTargetAsync(
            "/dev/sda", Capacity + 1, new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123"), CancellationToken.None);
        Assert.NotNull(error);
        Assert.Contains("kapacit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyExpectedTarget_RejectsChangedSerial()
    {
        var service = CreateService(OsSerialRunner("OTHER-999"));
        var expected = new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123");

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("změn", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyExpectedTarget_FailsClosedWhenFreshOsIdentityUnavailable()
    {
        var service = CreateService(OsSerialRunner(null));
        var expected = new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123");

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("nelze", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyExpectedTarget_SmartModeUsesFreshSmartIdentity()
    {
        var smart = Substitute.For<ISmartaProvider>();
        smart.GetFreshSmartaDataAsync("/dev/sda", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SmartaData?>(new SmartaData
            {
                SerialNumber = "ABC-123",
                TotalSize = Capacity,
                IsFromCache = false,
                IsDiagnosticInvalid = false
            }));
        var service = CreateService(OsSerialRunner("unused"), smart);
        var expected = new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123", SerialFromSmart: true);

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.Null(error);
        await smart.Received(1).GetFreshSmartaDataAsync("/dev/sda", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true, false, "ABC123")]
    [InlineData(false, false, "OTHER123")]
    public async Task VerifyExpectedTarget_SmartModeRejectsCachedInvalidOrMismatchedSmart(
        bool cached, bool invalid, string serial)
    {
        var smart = Substitute.For<ISmartaProvider>();
        smart.GetFreshSmartaDataAsync("/dev/sda", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SmartaData?>(new SmartaData
            {
                SerialNumber = serial,
                TotalSize = Capacity,
                IsFromCache = cached,
                IsDiagnosticInvalid = invalid
            }));
        var service = CreateService(OsSerialRunner("unused"), smart);
        var expected = new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123", SerialFromSmart: true);

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.NotNull(error);
    }

    [Fact]
    public async Task VerifyExpectedTarget_SmartModeFailsClosedWithoutProvider()
    {
        var service = CreateService(OsSerialRunner("unused"));
        var expected = new SanitizationTargetIdentity("/dev/sda", Capacity, "ABC123", SerialFromSmart: true);

        var error = await service.VerifyExpectedTargetAsync("/dev/sda", Capacity, expected, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("SMART", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SanitizeDisk_WithoutConfirmedIdentityRefusesBeforeRootOrIo()
    {
        var service = new LinuxDiskSanitizationService();

        var result = await service.SanitizeDiskAsync(
            "/dev/sda", Capacity, createPartition: false, format: false,
            expectedTarget: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("potvrzen", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SanitizeDisk_RejectsRenamedTargetPathBeforeRootOrIo()
    {
        var service = new LinuxDiskSanitizationService();

        var result = await service.SanitizeDiskAsync(
            "/dev/sda", Capacity, createPartition: false, format: false,
            expectedTarget: new SanitizationTargetIdentity("/dev/sdb", Capacity, "ABC123"),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("přejmenov", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
