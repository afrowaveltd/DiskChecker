using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace DiskChecker.Tui.Tests;

/// <summary>Backup target independence guards: a safe test must never store its only
/// recovery image on the very disk it is about to overwrite.</summary>
public sealed class BackupDestinationSafetyTests
{
    [Fact]
    public void RegularFileSourceAllowsAnyTargetVolume()
    {
        Assert.True(TuiBackupDestinationSafety.IsIndependent("/tmp/virtual-disk.img", "/tmp/backup"));
        Assert.True(TuiBackupDestinationSafety.IsIndependent(@"C:\fixtures\virtual-disk.img", @"D:\"));
    }

    [Fact]
    public void WindowsPhysicalSourceRequiresAnIndependentBackingDisk()
    {
        Assert.False(TuiBackupDestinationSafety.IsIndependentForDiskNumbers(
            @"\\.\PhysicalDrive2", new uint[] { 0, 2 }));
        Assert.True(TuiBackupDestinationSafety.IsIndependentForDiskNumbers(
            @"\\.\PhysicalDrive2", new uint[] { 0, 1 }));
        Assert.False(TuiBackupDestinationSafety.IsIndependentForDiskNumbers(
            @"\\.\PhysicalDrive2", null));
        Assert.False(TuiBackupDestinationSafety.IsIndependentForDiskNumbers(
            @"\\.\PhysicalDrive2", Array.Empty<uint>()));
        Assert.False(TuiBackupDestinationSafety.IsIndependentForDiskNumbers(
            "/dev/sda", new uint[] { 0 }));
    }

    [Fact]
    public void LinuxMountPointsExcludeTheSourceDiskAndFailClosedWhenSourceIsUnknown()
    {
        const string lsblk = """
        {
          "blockdevices": [
            {
              "name": "/dev/sda", "kname": "/dev/sda", "path": "/dev/sda", "type": "disk",
              "fstype": null, "ro": false, "mountpoints": [null], "maj:min": "8:0",
              "children": [
                {
                  "name": "/dev/sda1", "kname": "/dev/sda1", "path": "/dev/sda1", "type": "part",
                  "fstype": "ext4", "ro": false, "mountpoints": ["/"], "maj:min": "8:1"
                }
              ]
            },
            {
              "name": "/dev/sdb", "kname": "/dev/sdb", "path": "/dev/sdb", "type": "disk",
              "fstype": null, "ro": false, "mountpoints": [null], "maj:min": "8:16",
              "children": [
                {
                  "name": "/dev/sdb1", "kname": "/dev/sdb1", "path": "/dev/sdb1", "type": "part",
                  "fstype": "ntfs", "ro": false, "mountpoints": ["/media/backup"], "maj:min": "8:17"
                }
              ]
            }
          ]
        }
        """;

        var independent = TuiBackupDestinationSafety.GetIndependentLinuxMountPoints(lsblk, "/dev/sda");
        Assert.Contains("/media/backup", independent);
        Assert.DoesNotContain("/", independent);

        Assert.Empty(TuiBackupDestinationSafety.GetIndependentLinuxMountPoints(lsblk, "/dev/sdz"));
    }

    [Fact]
    public async Task SafeScreenRejectsBackupTargetOnTheSamePhysicalDiskBeforeAnyIo()
    {
        var sanitization = new FakeSanitizationService();
        var detection = new FakeDiskDetectionService();
        var seek = new FakeSeekExecutor();
        var power = new FakePowerManagementService();
        using var harness = TestHarness.Create(configure: services =>
        {
            services.RemoveAll<IDiskDetectionService>();
            services.AddSingleton<IDiskDetectionService>(detection);
            services.RemoveAll<IDiskSanitizationService>();
            services.AddSingleton<IDiskSanitizationService>(sanitization);
            services.RemoveAll<ISeekTestExecutor>();
            services.AddSingleton<ISeekTestExecutor>(seek);
            services.RemoveAll<IPowerManagementService>();
            services.AddSingleton<IPowerManagementService>(power);
        });
        string root = BackupTestFixtures.NewDirectory(harness.Root, "same-disk");
        string targetDirectory = BackupTestFixtures.NewDirectory(root, "target");
        var disk = new CoreDriveInfo
        {
            Path = @"\\.\PhysicalDrive0",
            Name = "Synthetic physical disk",
            Model = "Synthetic physical disk",
            SerialNumber = "SN-SAME-DISK",
            TotalSize = 6L * 1024 * 1024,
            IsPhysical = true,
            IsReady = true,
            SupportsSmart = false,
            IsSystemDisk = false,
        };
        detection.Drives.Add(disk);
        harness.Context.Selection.SelectedDisk = disk;
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueChoice("back");

        var screen = new SafeDestructiveScreen
        {
            TargetSafetyCheck = (_, _) => false,
            BackupTargetsOverride = new[]
            {
                new TuiSafeBackupTarget(targetDirectory, "same-disk-target", long.MaxValue / 4, long.MaxValue / 4),
            },
        };

        await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(0, sanitization.SanitizeCalls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(targetDirectory));
        Assert.Contains("fyzickém disku", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
    }
}
