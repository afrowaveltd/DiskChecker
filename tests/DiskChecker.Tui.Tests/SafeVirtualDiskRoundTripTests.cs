using System.Security.Cryptography;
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
/// Backup, restore and safe destructive round-trips over a synthetic MBR virtual disk
/// containing an EFI System (FAT32) partition and an NTFS partition. Everything runs on
/// disposable files; no physical disk or mount is touched.
/// </summary>
public sealed class SafeVirtualDiskRoundTripTests
{
    [Theory]
    [InlineData(TuiBackupMode.RawImage)]
    [InlineData(TuiBackupMode.VhdxImage)]
    public async Task BackupModule_RoundTripPreservesPartitionedVirtualDisk(TuiBackupMode mode)
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "vdisk-module-" + mode);
        string sourcePath = SyntheticVirtualDisk.Create(root);
        string targetRoot = BackupTestFixtures.NewDirectory(harness.Root, "backup-target-" + mode);
        byte[] original = File.ReadAllBytes(sourcePath);
        string originalSha256 = Convert.ToHexString(SHA256.HashData(original));
        SyntheticVirtualDisk.AssertPartitionedDiskIntact(original);
        var token = TestContext.Current.CancellationToken;

        var service = new TuiImageBackupService();
        var backup = await service.RunAsync(new TuiBackupRequest
        {
            SourcePath = sourcePath,
            SourceModel = "Virtual MBR EFI+NTFS",
            TotalSize = original.Length,
            Mode = mode,
            TargetRoot = targetRoot,
        }, null, token);

        Assert.True(backup.Verified);
        Assert.Equal(mode, backup.Mode);
        Assert.Equal(originalSha256, backup.Sha256);
        var manifest = TuiBackupManifest.Read(backup.ManifestPath);
        Assert.NotNull(manifest);
        Assert.Equal(mode == TuiBackupMode.VhdxImage ? "VhdxImage" : "RawImage", manifest!.Mode);
        Assert.Equal(original.Length, manifest.VirtualDiskBytes);
        if (mode == TuiBackupMode.VhdxImage)
        {
            Assert.True(TuiVhdxImageUtility.TryReadInfo(backup.ImagePath!, out var info));
            Assert.Equal(original.Length, info.VirtualDiskSizeBytes);
            Assert.Equal(manifest.DataStartOffset, info.DataStartOffset);
            Assert.Equal(originalSha256,
                Sha256Region(backup.ImagePath!, info.DataStartOffset, original.Length));
        }
        else
        {
            Assert.Equal(0, manifest.DataStartOffset);
            Assert.Equal(originalSha256, BackupTestFixtures.Sha256OfFile(backup.ImagePath!));
        }

        var discovered = TuiImageBackupService.ReadBackup(backup.BackupRoot);
        Assert.NotNull(discovered);
        Assert.Equal(manifest.DataStartOffset, discovered!.DataStartOffset);
        Assert.Equal(original.Length, discovered.TotalBytes);
        Assert.Equal(originalSha256, discovered.Sha256);

        // Simulate the destructive test wiping the whole virtual disk.
        File.WriteAllBytes(sourcePath, new byte[original.Length]);

        var images = TuiImageBackupService.ResolveImagePaths(discovered);
        Assert.Single(images);
        var restore = await service.RestoreAsync(new TuiRestoreRequest
        {
            ImagePaths = images,
            TargetPath = sourcePath,
            TotalBytes = discovered.TotalBytes,
            DataStartOffset = discovered.DataStartOffset,
            ExpectedSha256 = discovered.Sha256,
            UnreadableBytes = discovered.UnreadableBytes,
        }, null, token);

        Assert.True(restore.Verified);
        Assert.Equal(originalSha256, restore.Sha256);
        byte[] restored = File.ReadAllBytes(sourcePath);
        Assert.Equal(original, restored);
        SyntheticVirtualDisk.AssertPartitionedDiskIntact(restored);
    }

    [Theory]
    [InlineData(TuiBackupMode.RawImage)]
    [InlineData(TuiBackupMode.VhdxImage)]
    public async Task SafeDestructiveScreen_RoundTripPreservesPartitionedVirtualDisk(TuiBackupMode format)
    {
        using var harness = CreateHarness(out string root, out string sourcePath, out byte[] original,
            out FakeSanitizationService sanitization, out FakeDiskDetectionService _, format);
        string targetDirectory = BackupTestFixtures.NewDirectory(root, "safe-target-" + format);
        sanitization.CorruptPath = sourcePath;
        var disk = harness.Context.Selection.SelectedDisk!;
        harness.Context.Selection.SelectedDisk = disk;
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        var screen = new SafeDestructiveScreen
        {
            ImageFormat = format,
            BackupTargetsOverride = new[]
            {
                new TuiSafeBackupTarget(targetDirectory, "test-target", long.MaxValue / 4, long.MaxValue / 4),
            },
        };

        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Equal(1, sanitization.SanitizeCalls);
        Assert.Equal(original, File.ReadAllBytes(sourcePath));
        SyntheticVirtualDisk.AssertPartitionedDiskIntact(File.ReadAllBytes(sourcePath));

        string imageName = format == TuiBackupMode.VhdxImage
            ? TuiSafeWorkflowService.VhdxImageFileName
            : TuiSafeWorkflowService.ImageFileName;
        string imagePath = Directory.EnumerateFiles(targetDirectory, imageName, SearchOption.AllDirectories).Single();
        string imageDirectory = Path.GetDirectoryName(imagePath)!;
        string expectedSha256 = Convert.ToHexString(SHA256.HashData(original));

        var manifest = await TuiSafeWorkflowService.ReadManifestAsync(
            Path.Combine(imageDirectory, TuiSafeWorkflowService.ManifestFileName),
            TestContext.Current.CancellationToken);
        Assert.NotNull(manifest);
        Assert.Equal(format == TuiBackupMode.VhdxImage ? "VhdxImage" : "RawImage", manifest!.Mode);
        Assert.Equal(original.Length, manifest.TotalBytes);
        Assert.Equal(original.Length, manifest.VirtualDiskBytes);
        Assert.Equal(expectedSha256, manifest.Sha256);
        Assert.Equal(0, manifest.UnreadableBytes);
        Assert.Equal(imageName, manifest.MountableImage);
        if (format == TuiBackupMode.VhdxImage)
        {
            Assert.True(TuiVhdxImageUtility.TryReadInfo(imagePath, out var info));
            Assert.Equal(original.Length, info.VirtualDiskSizeBytes);
            Assert.Equal(manifest.DataStartOffset, info.DataStartOffset);
            Assert.Equal(expectedSha256, Sha256Region(imagePath, info.DataStartOffset, original.Length));
        }
        else
        {
            Assert.Equal(0, manifest.DataStartOffset);
            Assert.Equal(expectedSha256, BackupTestFixtures.Sha256OfFile(imagePath));
        }

        // The safe backup is a first-class backup-module artifact: discoverable and restorable.
        var discovered = TuiImageBackupService.ReadBackup(imageDirectory);
        Assert.NotNull(discovered);
        Assert.Equal(manifest.Mode, discovered!.Mode);
        Assert.Equal(manifest.DataStartOffset, discovered.DataStartOffset);
        Assert.Equal(manifest.Sha256, discovered.Sha256);
        Assert.Equal(original.Length, discovered.TotalBytes);
        Assert.Single(TuiImageBackupService.ScanBackups(new[] { targetDirectory }),
            entry => entry.BackupRoot == imageDirectory);

        string restoredCopy = Path.Combine(root, "restored-copy-" + format + ".img");
        var moduleRestore = await new TuiImageBackupService().RestoreAsync(new TuiRestoreRequest
        {
            ImagePaths = TuiImageBackupService.ResolveImagePaths(discovered),
            TargetPath = restoredCopy,
            TotalBytes = discovered.TotalBytes,
            DataStartOffset = discovered.DataStartOffset,
            ExpectedSha256 = discovered.Sha256,
            UnreadableBytes = discovered.UnreadableBytes,
        }, null, TestContext.Current.CancellationToken);

        Assert.True(moduleRestore.Verified);
        byte[] restoredCopyBytes = File.ReadAllBytes(restoredCopy);
        Assert.Equal(original, restoredCopyBytes);
        SyntheticVirtualDisk.AssertPartitionedDiskIntact(restoredCopyBytes);
    }

    [Fact]
    public async Task VhdxDestructiveFailureTriggersEmergencyRestoreOfPartitionedDisk()
    {
        using var harness = CreateHarness(out string root, out string sourcePath, out byte[] original,
            out FakeSanitizationService sanitization, out FakeDiskDetectionService _, TuiBackupMode.VhdxImage);
        string targetDirectory = BackupTestFixtures.NewDirectory(root, "safe-emergency-vhdx");
        sanitization.CorruptPath = sourcePath;
        sanitization.ThrowOnSanitize = true;
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        var screen = new SafeDestructiveScreen
        {
            ImageFormat = TuiBackupMode.VhdxImage,
            BackupTargetsOverride = new[]
            {
                new TuiSafeBackupTarget(targetDirectory, "test-target", long.MaxValue / 4, long.MaxValue / 4),
            },
        };

        await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(1, sanitization.SanitizeCalls);
        Assert.Contains("Nouzová obnova", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, File.ReadAllBytes(sourcePath));
        SyntheticVirtualDisk.AssertPartitionedDiskIntact(File.ReadAllBytes(sourcePath));
        string imagePath = Directory.EnumerateFiles(targetDirectory, TuiSafeWorkflowService.VhdxImageFileName,
            SearchOption.AllDirectories).Single();
        Assert.True(TuiVhdxImageUtility.TryReadInfo(imagePath, out var info));
        Assert.Equal(original.Length, info.VirtualDiskSizeBytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)),
            Sha256Region(imagePath, info.DataStartOffset, original.Length));
    }

    [Fact]
    public async Task VhdxBackupOnlyModeCreatesVerifiedImageWithoutDestructivePhase()
    {
        using var harness = CreateHarness(out string root, out string sourcePath, out byte[] original,
            out FakeSanitizationService sanitization, out FakeDiskDetectionService _, TuiBackupMode.VhdxImage);
        string targetDirectory = BackupTestFixtures.NewDirectory(root, "safe-backup-only-vhdx");
        harness.Io.EnqueueChoice("mode");
        harness.Io.EnqueueChoice("backup-only");
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        var screen = new SafeDestructiveScreen
        {
            ImageFormat = TuiBackupMode.VhdxImage,
            BackupTargetsOverride = new[]
            {
                new TuiSafeBackupTarget(targetDirectory, "test-target", long.MaxValue / 4, long.MaxValue / 4),
            },
        };

        await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(0, sanitization.SanitizeCalls);
        Assert.Equal(original, File.ReadAllBytes(sourcePath));
        string imagePath = Directory.EnumerateFiles(targetDirectory, TuiSafeWorkflowService.VhdxImageFileName,
            SearchOption.AllDirectories).Single();
        Assert.True(TuiVhdxImageUtility.TryReadInfo(imagePath, out var info));
        Assert.Equal(original.Length, info.VirtualDiskSizeBytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)),
            Sha256Region(imagePath, info.DataStartOffset, original.Length));
    }

    [Fact]
    public async Task SafeVhdxRestoreVerifiedRejectsTamperedPayloadBeforeTargetIo()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "safe-vhdx-tamper");
        string sourcePath = SyntheticVirtualDisk.Create(root);
        byte[] original = File.ReadAllBytes(sourcePath);
        var token = TestContext.Current.CancellationToken;
        var workflow = new TuiSafeWorkflowService();
        var backup = await workflow.CreateBackupAsync(sourcePath, root, original.Length,
            "Virtual MBR EFI+NTFS", null, TuiBackupMode.VhdxImage, token);

        Assert.True(backup.Manifest.DataStartOffset > 0);
        Assert.True(backup.CanRunDestructivePhase);

        await using (var tamper = new FileStream(backup.ImagePath, FileMode.Open, FileAccess.ReadWrite))
        {
            tamper.Position = backup.Manifest.DataStartOffset + 12345;
            int originalByte = tamper.ReadByte();
            tamper.Position = backup.Manifest.DataStartOffset + 12345;
            tamper.WriteByte((byte)(originalByte ^ 0xFF));
        }

        Assert.False(await workflow.VerifyImageAsync(
            backup.ImagePath, backup.Sha256, backup.TotalBytes, null, backup.Manifest.DataStartOffset, token));

        bool targetOpened = false;
        workflow.TargetStreamFactory = _ =>
        {
            targetOpened = true;
            throw new InvalidOperationException("Target must not be opened for a tampered VHDx image.");
        };

        string targetPath = Path.Combine(root, "target.img");
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.RestoreVerifiedAsync(
            backup.ImagePath, targetPath, backup.TotalBytes, backup.Sha256, null,
            backup.Manifest.DataStartOffset, token));
        Assert.False(targetOpened);
        Assert.False(File.Exists(targetPath));
    }

    [Fact]
    public async Task VerifyRestoreWorksForWindowsDevicePathWithoutFileExists()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "verify-windows-device-path");
        string source = BackupTestFixtures.CreateSourceImage(root);
        byte[] content = await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken);
        string expectedSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
        const string devicePath = @"\\.\PhysicalDrive9";
        var workflow = new TuiSafeWorkflowService
        {
            RegionStreamFactory = path => string.Equals(path, devicePath, StringComparison.Ordinal)
                ? new MemoryStream(content, writable: false)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
        };

        bool verified = await workflow.VerifyRestoreAsync(
            devicePath, content.Length, expectedSha, null, TestContext.Current.CancellationToken);

        Assert.True(verified);
        Assert.False(await workflow.VerifyRestoreAsync(
            devicePath, content.Length, new string('0', 64), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SafeBackupAbortsImmediatelyWhenDeviceDisappearsOrTruncates()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "safe-backup-device-gone");
        string targetDirectory = BackupTestFixtures.NewDirectory(harness.Root, "safe-backup-target");
        string source = BackupTestFixtures.CreateSourceImage(root, sizeBytes: 2 * 1024 * 1024);
        byte[] data = await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken);
        var disappearing = new TuiSafeWorkflowService
        {
            SourceStreamFactory = _ => new DisappearingStream(data),
        };

        var ex = await Assert.ThrowsAsync<IOException>(() => disappearing.CreateBackupAsync(
            source, targetDirectory, data.Length, "Synthetic USB disk", null,
            TuiBackupMode.RawImage, sourceIsUsb: true, TestContext.Current.CancellationToken));

        Assert.Contains("DeviceDisappeared", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("nečitelných bloků", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(targetDirectory, TuiSafeWorkflowService.ManifestFileName, SearchOption.AllDirectories));

        var truncated = new TuiSafeWorkflowService
        {
            SourceStreamFactory = _ => new MemoryStream(data.AsSpan(0, data.Length / 2).ToArray(), writable: false),
        };
        await Assert.ThrowsAsync<IOException>(() => truncated.CreateBackupAsync(
            source, targetDirectory, data.Length, "Short source", null,
            TuiBackupMode.RawImage, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFiles(targetDirectory, TuiSafeWorkflowService.ManifestFileName, SearchOption.AllDirectories));
    }

    private sealed class DisappearingStream(byte[] data) : Stream
    {
        private int _reads;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_reads++ > 0)
            {
                throw new IOException("ReadFile failed", new System.ComponentModel.Win32Exception(1167));
            }

            int length = Math.Min(count, data.Length);
            Array.Copy(data, 0, buffer, offset, length);
            return length;
        }
    }

    [Fact]
    public async Task FormatSelectorSwitchesToVhdxWithoutStartingAnyIo()
    {
        using var harness = CreateHarness(out string root, out _, out _,
            out FakeSanitizationService sanitization, out FakeDiskDetectionService _, TuiBackupMode.RawImage);
        string targetDirectory = BackupTestFixtures.NewDirectory(root, "safe-format-selector");
        harness.Io.EnqueueChoice("format");
        harness.Io.EnqueueChoice("vhdx");
        harness.Io.EnqueueChoice("back");

        var screen = new SafeDestructiveScreen
        {
            BackupTargetsOverride = new[]
            {
                new TuiSafeBackupTarget(targetDirectory, "test-target", long.MaxValue / 4, long.MaxValue / 4),
            },
        };

        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Equal(TuiBackupMode.VhdxImage, screen.ImageFormat);
        Assert.Equal(0, sanitization.SanitizeCalls);
        Assert.Contains("VHDx", harness.Io.Output, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(targetDirectory));
    }

    private static TestHarness CreateHarness(
        out string root,
        out string sourcePath,
        out byte[] original,
        out FakeSanitizationService sanitization,
        out FakeDiskDetectionService detection,
        TuiBackupMode format)
    {
        var sanit = new FakeSanitizationService();
        var det = new FakeDiskDetectionService();
        var smarta = new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() };
        var seek = new FakeSeekExecutor();
        var power = new FakePowerManagementService();
        var harness = TestHarness.Create(configure: services =>
        {
            services.RemoveAll<IDiskSanitizationService>();
            services.AddSingleton<IDiskSanitizationService>(sanit);
            services.RemoveAll<IDiskDetectionService>();
            services.AddSingleton<IDiskDetectionService>(det);
            services.RemoveAll<ISmartaProvider>();
            services.AddSingleton<ISmartaProvider>(smarta);
            services.RemoveAll<ISeekTestExecutor>();
            services.AddSingleton<ISeekTestExecutor>(seek);
            services.RemoveAll<IPowerManagementService>();
            services.AddSingleton<IPowerManagementService>(power);
        });
        sanitization = sanit;
        detection = det;

        root = BackupTestFixtures.NewDirectory(harness.Root, "vdisk-" + format);
        sourcePath = SyntheticVirtualDisk.Create(root);
        original = File.ReadAllBytes(sourcePath);

        var disk = BackupTestFixtures.CreateDisk(sourcePath, original.Length, "Virtual MBR EFI+NTFS");
        disk.SupportsSmart = true;
        detection.Drives.Add(disk);
        harness.Context.Selection.SelectedDisk = disk;
        string certificates = Path.Combine(root, "certificates");
        Directory.CreateDirectory(certificates);
        harness.GetRequiredService<ISettingsService>().SetCertificatePathAsync(certificates).GetAwaiter().GetResult();
        return harness;
    }

    private static string Sha256Region(string path, long offset, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        stream.Position = offset;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        long remaining = length;
        while (remaining > 0)
        {
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            Assert.True(read > 0);
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
