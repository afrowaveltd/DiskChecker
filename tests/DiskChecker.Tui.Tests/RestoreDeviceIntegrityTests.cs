using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace DiskChecker.Tui.Tests;

/// <summary>
/// Guarded physical-device restore and integrity gates. All "devices" are disposable
/// regular files used only through the guarded device path; no physical disk is touched.
/// </summary>
public sealed class RestoreDeviceIntegrityTests
{
    [Fact]
    public async Task GuardedPhysicalRestoreWritesVerifiesAndRechecksIdentity()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-ok");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-ok");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize, "Synthetic target disk");
        int verifyCalls = 0;

        var result = await new TuiImageBackupService().RestoreAsync(new TuiRestoreRequest
        {
            ImagePaths = new[] { backup.ImagePath! },
            TargetPath = target,
            TotalBytes = backup.TotalBytes,
            ExpectedSha256 = backup.Sha256,
            TargetDisk = disk,
            VerifyTarget = _ =>
            {
                verifyCalls++;
                return Task.CompletedTask;
            },
        }, null, TestContext.Current.CancellationToken);

        Assert.True(result.Verified);
        Assert.False(result.Partial);
        Assert.Equal(2, verifyCalls);
        Assert.Equal(BackupTestFixtures.SmallImageSize, result.BytesWritten);
        Assert.Equal(BackupTestFixtures.Sha256OfFile(source), result.Sha256);
        Assert.Equal(BackupTestFixtures.Sha256OfFile(source), BackupTestFixtures.Sha256OfFile(target));
    }

    [Fact]
    public async Task PhysicalRestoreVhdxRestoresPayloadAndVerifies()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-vhdx");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-vhdx");
        var backup = await BackupTestFixtures.CreateVhdxBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        var manifest = TuiBackupManifest.Read(backup.ManifestPath);
        Assert.NotNull(manifest);
        string target = CreateTargetFile(root, "device-vhdx.img", BackupTestFixtures.SmallImageSize);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);

        var result = await new TuiImageBackupService().RestoreAsync(new TuiRestoreRequest
        {
            ImagePaths = new[] { backup.ImagePath! },
            TargetPath = target,
            TotalBytes = manifest!.TotalBytes,
            DataStartOffset = manifest.DataStartOffset,
            ExpectedSha256 = manifest.Sha256,
            TargetDisk = disk,
            VerifyTarget = _ => Task.CompletedTask,
        }, null, TestContext.Current.CancellationToken);

        Assert.True(result.Verified);
        Assert.Equal(BackupTestFixtures.Sha256OfFile(source), BackupTestFixtures.Sha256OfFile(target));
    }

    [Fact]
    public async Task PhysicalRestoreRefusesMissingIdentityGuardBeforeTargetIo()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-no-guard");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-no-guard");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        byte[] originalTarget = File.ReadAllBytes(target);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = backup.Sha256,
                TargetDisk = disk,
            }, null, TestContext.Current.CancellationToken));

        Assert.Equal(originalTarget, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PhysicalRestoreRefusesSystemDiskBeforeTargetIo()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-system");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-system");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        byte[] originalTarget = File.ReadAllBytes(target);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);
        disk.IsSystemDisk = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = backup.Sha256,
                TargetDisk = disk,
                VerifyTarget = _ => Task.CompletedTask,
            }, null, TestContext.Current.CancellationToken));

        Assert.Equal(originalTarget, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PhysicalRestoreRefusesUndersizedTargetBeforeTargetIo()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-small");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-small");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        byte[] originalTarget = File.ReadAllBytes(target);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize - 512);

        await Assert.ThrowsAsync<IOException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = backup.Sha256,
                TargetDisk = disk,
                VerifyTarget = _ => Task.CompletedTask,
            }, null, TestContext.Current.CancellationToken));

        Assert.Equal(originalTarget, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PhysicalRestoreRefusesPartialOrChecksumlessImage()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-integrity");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-integrity");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        byte[] originalTarget = File.ReadAllBytes(target);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);

        await Assert.ThrowsAsync<InvalidDataException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = backup.Sha256,
                UnreadableBytes = 512,
                TargetDisk = disk,
                VerifyTarget = _ => Task.CompletedTask,
            }, null, TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<InvalidDataException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = null,
                TargetDisk = disk,
                VerifyTarget = _ => Task.CompletedTask,
            }, null, TestContext.Current.CancellationToken));

        Assert.Equal(originalTarget, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PhysicalRestoreFailsClosedWhenIdentityChangesBeforeWrite()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-swap");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-swap");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        byte[] originalTarget = File.ReadAllBytes(target);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);
        int verifyCalls = 0;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = backup.Sha256,
                TargetDisk = disk,
                VerifyTarget = _ =>
                {
                    verifyCalls++;
                    throw new InvalidOperationException("serial number changed");
                },
            }, null, TestContext.Current.CancellationToken));

        Assert.Contains("serial number changed", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, verifyCalls);
        Assert.Equal(originalTarget, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PhysicalRestoreRejectsTamperedImageBeforeTargetIo()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-tamper");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-tamper");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        await using (var tamper = new FileStream(backup.ImagePath!, FileMode.Open, FileAccess.ReadWrite))
        {
            tamper.Position = 12345;
            int originalByte = tamper.ReadByte();
            tamper.Position = 12345;
            tamper.WriteByte((byte)(originalByte ^ 0xFF));
        }
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        byte[] originalTarget = File.ReadAllBytes(target);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);
        int verifyCalls = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => new TuiImageBackupService().RestoreAsync(
            new TuiRestoreRequest
            {
                ImagePaths = new[] { backup.ImagePath! },
                TargetPath = target,
                TotalBytes = backup.TotalBytes,
                ExpectedSha256 = backup.Sha256,
                TargetDisk = disk,
                VerifyTarget = _ =>
                {
                    verifyCalls++;
                    return Task.CompletedTask;
                },
            }, null, TestContext.Current.CancellationToken));

        Assert.Equal(0, verifyCalls);
        Assert.Equal(originalTarget, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PhysicalRestoreReadbackMismatchIsReportedAsFailure()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "device-restore-readback");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-readback");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "device.img", BackupTestFixtures.SmallImageSize);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize);
        var service = new TuiImageBackupService
        {
            ReadbackStreamFactory = _ => new MemoryStream(new byte[BackupTestFixtures.SmallImageSize], writable: false),
        };

        await Assert.ThrowsAsync<IOException>(() => service.RestoreAsync(new TuiRestoreRequest
        {
            ImagePaths = new[] { backup.ImagePath! },
            TargetPath = target,
            TotalBytes = backup.TotalBytes,
            ExpectedSha256 = backup.Sha256,
            TargetDisk = disk,
            VerifyTarget = _ => Task.CompletedTask,
        }, null, TestContext.Current.CancellationToken));

        Assert.Equal(BackupTestFixtures.Sha256OfFile(source), BackupTestFixtures.Sha256OfFile(backup.ImagePath!));
    }

    [Fact]
    public async Task RestoreScreenRestoresOntoSelectedPhysicalDiskWithIdentityGuard()
    {
        var detection = new FakeDiskDetectionService();
        using var harness = TestHarness.Create(configure: services =>
        {
            services.RemoveAll<IDiskDetectionService>();
            services.AddSingleton<IDiskDetectionService>(detection);
        });
        string root = BackupTestFixtures.NewDirectory(harness.Root, "screen-device");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-screen");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string target = CreateTargetFile(root, "physical-disk.img", BackupTestFixtures.SmallImageSize);
        var disk = BackupTestFixtures.CreateDisk(target, BackupTestFixtures.SmallImageSize, "Synthetic physical disk");
        detection.Drives.Add(disk);

        harness.Io.EnqueueChoice(backup.BackupRoot);
        harness.Io.EnqueueChoice(target);
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice(TuiKeys.Back);

        var screen = new RestoreScreen { ScanRoots = new[] { backupParent } };
        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Equal(BackupTestFixtures.Sha256OfFile(source), BackupTestFixtures.Sha256OfFile(target));
        Assert.True(harness.Io.Contains("PŘEPSÁN") || harness.Io.Contains("OVERWRITTEN") || harness.Io.Contains("Obnova dokončena"));
    }

    [Fact]
    public async Task RestoreScreenRefusesSystemDiskAndUndersizedPhysicalTarget()
    {
        var detection = new FakeDiskDetectionService();
        using var harness = TestHarness.Create(configure: services =>
        {
            services.RemoveAll<IDiskDetectionService>();
            services.AddSingleton<IDiskDetectionService>(detection);
        });
        string root = BackupTestFixtures.NewDirectory(harness.Root, "screen-guards");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-guards");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);
        string systemTarget = CreateTargetFile(root, "system-disk.img", BackupTestFixtures.SmallImageSize);
        string smallTarget = CreateTargetFile(root, "small-disk.img", BackupTestFixtures.SmallImageSize);
        byte[] systemOriginal = File.ReadAllBytes(systemTarget);
        byte[] smallOriginal = File.ReadAllBytes(smallTarget);
        var systemDisk = BackupTestFixtures.CreateDisk(systemTarget, BackupTestFixtures.SmallImageSize, "System disk");
        systemDisk.IsSystemDisk = true;
        var smallDisk = BackupTestFixtures.CreateDisk(smallTarget, BackupTestFixtures.SmallImageSize - 1024, "Small disk");
        detection.Drives.Add(systemDisk);
        detection.Drives.Add(smallDisk);

        harness.Io.EnqueueChoice(backup.BackupRoot);
        harness.Io.EnqueueChoice(systemTarget);
        harness.Io.EnqueueChoice(backup.BackupRoot);
        harness.Io.EnqueueChoice(smallTarget);
        harness.Io.EnqueueChoice(TuiKeys.Back);

        var screen = new RestoreScreen { ScanRoots = new[] { backupParent } };
        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Equal(systemOriginal, File.ReadAllBytes(systemTarget));
        Assert.Equal(smallOriginal, File.ReadAllBytes(smallTarget));
    }

    [Fact]
    public async Task RestoreScreenRefusesTypedBlockDeviceWithoutDetectedIdentity()
    {
        var detection = new FakeDiskDetectionService();
        using var harness = TestHarness.Create(configure: services =>
        {
            services.RemoveAll<IDiskDetectionService>();
            services.AddSingleton<IDiskDetectionService>(detection);
        });
        string root = BackupTestFixtures.NewDirectory(harness.Root, "screen-typed-device");
        string source = BackupTestFixtures.CreateSourceImage(root);
        string backupParent = BackupTestFixtures.NewDirectory(harness.Root, "backups-typed-device");
        var backup = await BackupTestFixtures.CreateRawBackupAsync(backupParent, source, BackupTestFixtures.SmallImageSize);

        harness.Io.EnqueueChoice(backup.BackupRoot);
        harness.Io.EnqueueChoice(RestoreScreen.ActionCustomTarget);
        harness.Io.EnqueueAsk("/dev/sdz");
        harness.Io.EnqueueChoice(TuiKeys.Back);

        var screen = new RestoreScreen { ScanRoots = new[] { backupParent } };
        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.True(harness.Io.Contains("identit") || harness.Io.Contains("identity"));
    }

    private static string CreateTargetFile(string root, string name, long size)
    {
        string directory = BackupTestFixtures.NewDirectory(root, "targets");
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }
}
