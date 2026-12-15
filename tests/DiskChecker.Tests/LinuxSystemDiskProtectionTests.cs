using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using Xunit;

namespace DiskChecker.Tests;

public sealed class LinuxSystemDiskProtectionTests
{
    private const string MainLsblkJson = """
        {
          "blockdevices": [
            { "name": "sda", "size": "1000000000", "type": "disk", "model": "Test A", "tran": "sata", "rota": "1", "children": [
              { "name": "sda2", "size": "999000000", "type": "part", "mountpoint": null, "fstype": "ext4" }
            ]},
            { "name": "sdb", "size": "1000000000", "type": "disk", "model": "Test B", "tran": "usb", "rota": "1", "children": [] }
          ]
        }
        """;

    private static LinuxDiskDetectionService CreateService(string findmntSource, string? inverseJson)
    {
        return new LinuxDiskDetectionService(null, (fileName, args, _) =>
        {
            if (fileName == "findmnt")
                return Task.FromResult<string?>(findmntSource);
            if (fileName == "lsblk" && args.Contains("-s"))
                return Task.FromResult(inverseJson);
            if (fileName == "lsblk" && args.Any(a => a.Contains("MODEL,SERIAL", StringComparison.Ordinal)))
                return Task.FromResult<string?>(MainLsblkJson);
            if (fileName == "lsblk")
                return Task.FromResult<string?>("""{"blockdevices":[]}""");
            return Task.FromResult<string?>(null);
        });
    }

    [Fact]
    public void ResolveFromInverseLsblk_SimplePartitionRoot_ReturnsWholeDisk()
    {
        const string json = """
            {"blockdevices":[{"name":"sda2","type":"part","children":[{"name":"sda","type":"disk"}]}]}
            """;

        var disks = LinuxSystemDiskResolver.ResolveFromInverseLsblkJson(json);

        Assert.Equal(new[] { "sda" }, disks.OrderBy(x => x));
    }

    [Fact]
    public void ResolveFromInverseLsblk_LvmStack_ReturnsBackingDisk()
    {
        const string json = """
            {"blockdevices":[{"name":"ubuntu--vg-ubuntu--lv","type":"lvm","children":[
              {"name":"sda3","type":"part","children":[{"name":"sda","type":"disk"}]}
            ]}]}
            """;

        var disks = LinuxSystemDiskResolver.ResolveFromInverseLsblkJson(json);

        Assert.Equal(new[] { "sda" }, disks.OrderBy(x => x));
    }

    [Fact]
    public void ResolveFromInverseLsblk_MdRaidArray_ReturnsAllMemberDisks()
    {
        const string json = """
            {"blockdevices":[{"name":"md0","type":"raid1","children":[
              {"name":"sda1","type":"part","children":[{"name":"sda","type":"disk"}]},
              {"name":"sdb1","type":"part","children":[{"name":"sdb","type":"disk"}]}
            ]}]}
            """;

        var disks = LinuxSystemDiskResolver.ResolveFromInverseLsblkJson(json);

        Assert.Equal(new[] { "sda", "sdb" }, disks.OrderBy(x => x));
    }

    [Fact]
    public void ResolveFromInverseLsblk_DmCryptOverLvmOverNvme_ReturnsNvmeDisk()
    {
        const string json = """
            {"blockdevices":[{"name":"dm-0","type":"crypt","children":[
              {"name":"ubuntu--vg-root","type":"lvm","children":[
                {"name":"nvme0n1p3","type":"part","children":[{"name":"nvme0n1","type":"disk"}]}
              ]}
            ]}]}
            """;

        var disks = LinuxSystemDiskResolver.ResolveFromInverseLsblkJson(json);

        Assert.Equal(new[] { "nvme0n1" }, disks.OrderBy(x => x));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"blockdevices":[]}""")]
    [InlineData("""{"blockdevices":[{"name":"dm-0","type":"crypt","children":[]}]}""")]
    public void ResolveFromInverseLsblk_InvalidOrUnresolved_ReturnsEmpty(string? json)
    {
        var disks = LinuxSystemDiskResolver.ResolveFromInverseLsblkJson(json);

        Assert.Empty(disks);
    }

    [Fact]
    public void ResolveFromInverseLsblk_WholeDiskRoot_ReturnsDisk()
    {
        var disks = LinuxSystemDiskResolver.ResolveFromInverseLsblkJson(
            """{"blockdevices":[{"name":"sda","type":"disk"}]}""");

        Assert.Equal(new[] { "sda" }, disks.OrderBy(x => x));
    }

    [Fact]
    public async Task GetDrivesAsync_MarksOnlyDisksBackingRoot()
    {
        const string inverse = """
            {"blockdevices":[{"name":"ubuntu--vg-root","type":"lvm","children":[
              {"name":"sda2","type":"part","children":[{"name":"sda","type":"disk"}]}
            ]}]}
            """;
        var service = CreateService("/dev/mapper/ubuntu--vg-root\n", inverse);

        var drives = await service.GetDrivesAsync(CancellationToken.None);

        var sda = Assert.Single(drives, d => d.Path == "/dev/sda");
        var sdb = Assert.Single(drives, d => d.Path == "/dev/sdb");
        Assert.True(sda.IsSystemDisk);
        Assert.False(sdb.IsSystemDisk);
        Assert.Contains(drives, d => d.Path == "/dev/sdb" && !d.IsSystemDisk);
    }

    [Fact]
    public async Task GetDrivesAsync_ResolvesRootThroughInverseLsblkWithRootSource()
    {
        const string inverse = """{"blockdevices":[{"name":"sdb2","type":"part","children":[{"name":"sdb","type":"disk"}]}]}""";
        string? capturedSource = null;
        var service = new LinuxDiskDetectionService(null, (fileName, args, _) =>
        {
            if (fileName == "findmnt") return Task.FromResult<string?>("/dev/sdb2\n");
            if (fileName == "lsblk" && args.Contains("-s"))
            {
                capturedSource = args[^1];
                return Task.FromResult<string?>(inverse);
            }
            if (fileName == "lsblk" && args.Any(a => a.Contains("MODEL,SERIAL", StringComparison.Ordinal)))
                return Task.FromResult<string?>(MainLsblkJson);
            if (fileName == "lsblk")
                return Task.FromResult<string?>("""{"blockdevices":[]}""");
            return Task.FromResult<string?>(null);
        });

        var drives = await service.GetDrivesAsync(CancellationToken.None);

        Assert.Equal("/dev/sdb2", capturedSource);
        Assert.True(Assert.Single(drives, d => d.Path == "/dev/sdb").IsSystemDisk);
        Assert.False(Assert.Single(drives, d => d.Path == "/dev/sda").IsSystemDisk);
    }

    [Fact]
    public async Task GetDrivesAsync_UnresolvedRoot_ProtectsAllDrivesFailClosed()
    {
        var service = CreateService("/dev/mapper/vg-root\n", null);

        var drives = await service.GetDrivesAsync(CancellationToken.None);

        Assert.NotEmpty(drives);
        Assert.All(drives, d => Assert.True(d.IsSystemDisk));
    }

    [Fact]
    public async Task GetDrivesAsync_MissingFindmnt_ProtectsAllDrivesFailClosed()
    {
        var service = CreateService(string.Empty, """{"blockdevices":[{"name":"sda","type":"disk"}]}""");

        var drives = await service.GetDrivesAsync(CancellationToken.None);

        Assert.NotEmpty(drives);
        Assert.All(drives, d => Assert.True(d.IsSystemDisk));
    }

    [Fact]
    public async Task GetDrivesAsync_ResolvedDiskNotAmongDetectedDrives_ProtectsAllDrivesFailClosed()
    {
        const string inverse = """{"blockdevices":[{"name":"sdc1","type":"part","children":[{"name":"sdc","type":"disk"}]}]}""";
        var service = CreateService("/dev/sdc1\n", inverse);

        var drives = await service.GetDrivesAsync(CancellationToken.None);

        Assert.NotEmpty(drives);
        Assert.All(drives, d => Assert.True(d.IsSystemDisk));
    }
}
