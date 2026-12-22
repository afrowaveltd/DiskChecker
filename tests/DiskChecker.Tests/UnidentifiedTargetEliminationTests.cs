using System.Collections.Generic;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class UnidentifiedTargetEliminationTests
{
    private const long Capacity = 2_000_398_934_016;

    private static CoreDriveInfo Disk(string path, string? serial, long capacity = Capacity,
        bool isSystem = false) => new()
    {
        Path = path,
        Name = "Test Disk",
        TotalSize = capacity,
        SerialNumber = serial,
        OsSerialNumber = serial,
        IsPhysical = true,
        IsReady = true,
        IsSystemDisk = isSystem
    };

    private static List<CoreDriveInfo> ValidSet() =>
    [
        Disk("/dev/sda", "SYS-SERIAL-1234", isSystem: true),
        Disk("/dev/sdb", "DATA-SERIAL-1234"),
        Disk("/dev/sdc", "USB DISK")
    ];

    [Fact]
    public void SingleUnidentifiedTargetAmongIdentifiedPeersIsAccepted()
    {
        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "USB DISK", ValidSet());

        Assert.Null(error);
    }

    [Fact]
    public void TwoPhysicalDisksWithIdentifiedPeerAreAccepted()
    {
        var drives = new List<CoreDriveInfo>
        {
            Disk("/dev/sda", "SYS-SERIAL-1234", isSystem: true),
            Disk("/dev/sdb", null)
        };

        var error = UnidentifiedTargetElimination.Validate("/dev/sdb", Capacity, "", drives);

        Assert.Null(error);
    }

    [Fact]
    public void SinglePhysicalDiskRefusesElimination()
    {
        var drives = new List<CoreDriveInfo>
        {
            Disk("/dev/sdb", null)
        };

        var error = UnidentifiedTargetElimination.Validate("/dev/sdb", Capacity, "", drives);

        Assert.NotNull(error);
        Assert.Contains("2", error);
    }

    [Fact]
    public void TwoUnidentifiedDisksMakeEliminationAmbiguous()
    {
        var drives = ValidSet();
        drives[1].SerialNumber = null;
        drives[1].OsSerialNumber = null;

        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "USB DISK", drives);

        Assert.NotNull(error);
        Assert.Contains("jednozna", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DuplicatePeerSerialsRefuseElimination()
    {
        var drives = ValidSet();
        drives[1].SerialNumber = "SYS-SERIAL-1234";
        drives[1].OsSerialNumber = "SYS-SERIAL-1234";

        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "USB DISK", drives);

        Assert.NotNull(error);
        Assert.Contains("jedine", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TargetThatGainedReliableSerialRefusesElimination()
    {
        var drives = ValidSet();
        drives[2].SerialNumber = "NOW-RELIABLE-1234";
        drives[2].OsSerialNumber = "NOW-RELIABLE-1234";

        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "USB DISK", drives);

        Assert.NotNull(error);
        Assert.Contains("změnil", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChangedRawPlaceholderSerialRefusesElimination()
    {
        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "00000000", ValidSet());

        Assert.NotNull(error);
        Assert.Contains("změnil", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CapacityChangeRefusesElimination()
    {
        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity - 1, "USB DISK", ValidSet());

        Assert.NotNull(error);
        Assert.Contains("kapacita", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SystemDiskRefusesElimination()
    {
        var drives = ValidSet();
        drives[2].IsSystemDisk = true;

        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "USB DISK", drives);

        Assert.NotNull(error);
        Assert.Contains("systém", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NullDriveListRefusesEliminationFailClosed()
    {
        var error = UnidentifiedTargetElimination.Validate("/dev/sdc", Capacity, "", null);

        Assert.NotNull(error);
    }
}
