using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

/// <summary>
/// Block-device paths on Windows (e.g. \\.\PhysicalDriveN) are not regular files;
/// File.Exists returns false for them and must never block backup or restore paths.
/// Tests map the synthetic device path to an in-memory stream.
/// </summary>
public sealed class BackupDevicePathTests
{
    [Fact]
    public async Task BackupFromWindowsDevicePathDoesNotDependOnFileExists()
    {
        using var harness = TestHarness.Create();
        string root = BackupTestFixtures.NewDirectory(harness.Root, "backup-device-path");
        string source = BackupTestFixtures.CreateSourceImage(root);
        byte[] data = await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken);
        string targetRoot = BackupTestFixtures.NewDirectory(harness.Root, "backup-device-target");
        const string devicePath = @"\\.\PhysicalDrive9";
        var service = new TuiImageBackupService
        {
            DestinationSafetyCheck = (_, _) => true,
            SourceStreamFactory = path => string.Equals(path, devicePath, StringComparison.Ordinal)
                ? new MemoryStream(data, writable: false)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
        };

        var result = await service.RunAsync(new TuiBackupRequest
        {
            SourcePath = devicePath,
            SourceModel = "Synthetic USB disk",
            TotalSize = data.Length,
            Mode = TuiBackupMode.RawImage,
            TargetRoot = targetRoot,
        }, null, TestContext.Current.CancellationToken);

        Assert.True(result.Verified);
        Assert.Equal(0, result.UnreadableBytes);
        Assert.NotNull(result.ImagePath);
        Assert.Equal(data, await File.ReadAllBytesAsync(result.ImagePath!, TestContext.Current.CancellationToken));
        var manifest = TuiBackupManifest.Read(result.ManifestPath);
        Assert.NotNull(manifest);
        Assert.Equal(devicePath, manifest!.SourceDrive);
        Assert.Equal(result.Sha256, manifest.Sha256);
    }

    [Fact]
    public async Task BackupAbortsImmediatelyWhenUsbDeviceDisappearsInsteadOfZeroFilling()
    {
        using var harness = TestHarness.Create();
        string targetRoot = BackupTestFixtures.NewDirectory(harness.Root, "backup-device-gone");
        const string devicePath = @"\\.\PhysicalDrive9";
        long totalSize = 2 * 1024 * 1024;
        var service = new TuiImageBackupService
        {
            DestinationSafetyCheck = (_, _) => true,
            SourceStreamFactory = path => string.Equals(path, devicePath, StringComparison.Ordinal)
                ? new DisappearingDeviceStream(totalSize)
                : throw new InvalidOperationException("Unexpected source path."),
        };

        var ex = await Assert.ThrowsAsync<IOException>(() => service.RunAsync(new TuiBackupRequest
        {
            SourcePath = devicePath,
            SourceModel = "Synthetic USB disk",
            TotalSize = totalSize,
            Mode = TuiBackupMode.RawImage,
            TargetRoot = targetRoot,
            SourceIsUsb = true,
        }, null, TestContext.Current.CancellationToken));

        Assert.Contains("DeviceDisappeared", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("nečitelných bloků", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(targetRoot, "backup_manifest.json", SearchOption.AllDirectories));
    }

    private sealed class DisappearingDeviceStream(long length) : Stream
    {
        private long _position;
        private int _reads;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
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

            int read = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, read);
            _position += read;
            return read;
        }
    }
}
