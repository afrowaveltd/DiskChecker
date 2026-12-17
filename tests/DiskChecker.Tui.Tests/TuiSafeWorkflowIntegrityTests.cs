using System;
using System.IO;
using System.Threading.Tasks;
using DiskChecker.TUI.Services;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiSafeWorkflowIntegrityTests
{
    [Fact]
    public async Task RestoreVerifiedAbortsBeforeTargetIoWhenImageChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = Path.Combine(Path.GetTempPath(), "dc-safe-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sourcePath = Path.Combine(root, "source.bin");
            await File.WriteAllBytesAsync(sourcePath, SyntheticBytes(TuiSafeWorkflowService.BlockSize * 2), ct);
            var workflow = new TuiSafeWorkflowService
            {
                SourceStreamFactory = path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            };
            var backup = await workflow.CreateBackupAsync(sourcePath, root, new FileInfo(sourcePath).Length, "Synthetic SSD", null, ct);

            await using (var tamper = new FileStream(backup.ImagePath, FileMode.Open, FileAccess.ReadWrite))
            {
                tamper.Position = backup.TotalBytes / 2;
                int original = tamper.ReadByte();
                tamper.Position = backup.TotalBytes / 2;
                tamper.WriteByte((byte)(original ^ 0xFF));
            }

            bool targetOpened = false;
            workflow.TargetStreamFactory = _ =>
            {
                targetOpened = true;
                throw new InvalidOperationException("Target must not be opened for a changed backup image.");
            };

            string targetPath = Path.Combine(root, "target.bin");
            await Assert.ThrowsAsync<InvalidDataException>(() => workflow.RestoreVerifiedAsync(
                backup.ImagePath, targetPath, backup.TotalBytes, backup.Sha256, null, ct));

            Assert.False(targetOpened);
            Assert.False(File.Exists(targetPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreVerifiedRestoresIntactImageAndPassesChecksum()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = Path.Combine(Path.GetTempPath(), "dc-safe-integrity-ok-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sourcePath = Path.Combine(root, "source.bin");
            byte[] original = SyntheticBytes(TuiSafeWorkflowService.BlockSize * 2);
            await File.WriteAllBytesAsync(sourcePath, original, ct);
            var workflow = new TuiSafeWorkflowService
            {
                SourceStreamFactory = path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                TargetStreamFactory = path => new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)
            };
            var backup = await workflow.CreateBackupAsync(sourcePath, root, original.Length, "Synthetic SSD", null, ct);

            string targetPath = Path.Combine(root, "target.bin");
            var restored = await workflow.RestoreVerifiedAsync(
                backup.ImagePath, targetPath, backup.TotalBytes, backup.Sha256, null, ct);

            Assert.Equal(original.Length, restored.BytesWritten);
            Assert.Equal(original, await File.ReadAllBytesAsync(targetPath, ct));
            Assert.True(await workflow.VerifyRestoreAsync(targetPath, backup.TotalBytes, backup.Sha256, null, ct));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] SyntheticBytes(int count)
    {
        var data = new byte[count];
        for (int i = 0; i < count; i++)
            data[i] = (byte)((i * 31 + 7) % 251);
        return data;
    }
}
