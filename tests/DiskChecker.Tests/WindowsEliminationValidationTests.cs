using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class WindowsEliminationValidationTests
{
    private const string TargetPath = @"\\.\PHYSICALDRIVE2";
    private const long Capacity = 2_000_398_934_016;

    private static CoreDriveInfo Disk(string path, string? serial, bool system = false) => new()
    {
        Path = path,
        TotalSize = Capacity,
        SerialNumber = serial,
        OsSerialNumber = serial,
        IsPhysical = true,
        IsReady = true,
        IsSystemDisk = system
    };

    private static SanitizationTargetIdentity Target() => new(
        TargetPath, Capacity, "", SerialFromSmart: false, OsSerial: null, UseEliminationIdentity: true);

    [Fact]
    public async Task EliminationValidationAcceptsTargetAmongThreeIdentifiedDisks()
    {
        var drives = new List<CoreDriveInfo>
        {
            Disk(@"\\.\PHYSICALDRIVE0", "SYS-SERIAL-1234", system: true),
            Disk(@"\\.\PHYSICALDRIVE1", "DATA-SERIAL-1234"),
            Disk(TargetPath, null)
        };
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CoreDriveInfo>>(drives));
        var service = new WindowsDiskSanitizationService(null, null, null, detection);

        var error = await service.ValidateExpectedTargetAsync(
            TargetPath, Target(), TestContext.Current.CancellationToken);

        Assert.Null(error);
    }

    [Fact]
    public async Task EliminationValidationAcceptsSystemDiskAndOneUnidentifiedTarget()
    {
        var drives = new List<CoreDriveInfo>
        {
            Disk(@"\\.\PHYSICALDRIVE0", "SYS-SERIAL-1234", system: true),
            Disk(TargetPath, null)
        };
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CoreDriveInfo>>(drives));
        var service = new WindowsDiskSanitizationService(null, null, null, detection);

        var error = await service.ValidateExpectedTargetAsync(
            TargetPath, Target(), TestContext.Current.CancellationToken);

        Assert.Null(error);
    }

    [Fact]
    public async Task EliminationValidationRefusesSingleDiskOnly()
    {
        var drives = new List<CoreDriveInfo>
        {
            Disk(TargetPath, null)
        };
        var detection = Substitute.For<IDiskDetectionService>();
        detection.GetDrivesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CoreDriveInfo>>(drives));
        var service = new WindowsDiskSanitizationService(null, null, null, detection);

        var error = await service.ValidateExpectedTargetAsync(
            TargetPath, Target(), TestContext.Current.CancellationToken);

        Assert.NotNull(error);
        Assert.Contains("2", error);
    }

    [Fact]
    public async Task EliminationValidationRefusesWhenDetectionServiceIsUnavailable()
    {
        var service = new WindowsDiskSanitizationService();

        var error = await service.ValidateExpectedTargetAsync(
            TargetPath, Target(), TestContext.Current.CancellationToken);

        Assert.NotNull(error);
        Assert.Contains("detekce", error, StringComparison.OrdinalIgnoreCase);
    }
}
