using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

[Collection("Seek UI")]
public sealed class SafeDestructiveRestoreIntegrityTests(SeekUiFixture fixture) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("DiskChecker-restore-verify-").FullName;

    [Fact]
    public Task AvaloniaRestoreRejectsChangedBackupBeforeTargetIo()
        => fixture.Session.Dispatch(async () =>
        {
            byte[] data = new byte[64 * 1024 + 17];
            new Random(7).NextBytes(data);
            string image = Path.Combine(_directory, "backup.img");
            await File.WriteAllBytesAsync(image, data, CancellationToken.None);
            string sha = Convert.ToHexString(SHA256.HashData(data));
            using var vm = CreateViewModel();
            SetBackupFields(vm, image, dataOffset: 0, data.Length, sha);

            // Tamper one byte in the image after the backup was marked verified.
            await using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                stream.Position = data.Length / 2;
                int original = stream.ReadByte();
                stream.Position = data.Length / 2;
                stream.WriteByte((byte)(original ^ 0xFF));
            }

            var method = typeof(SafeDestructiveTestViewModel)
                .GetMethod("VerifyBackupImageBeforeRestoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                (Task)method.Invoke(vm, new object[] { CancellationToken.None })!);
            Assert.True(
                ex.Message.Contains("změnil", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("changed", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("corrupted", StringComparison.OrdinalIgnoreCase),
                "Unexpected error message: " + ex.Message);
        }, CancellationToken.None);

    [Fact]
    public Task AvaloniaRestoreAcceptsIntactVerifiedBackupRegion()
        => fixture.Session.Dispatch(async () =>
        {
            byte[] prefix = new byte[512];
            byte[] data = new byte[32 * 1024 + 9];
            new Random(11).NextBytes(prefix);
            new Random(13).NextBytes(data);
            string image = Path.Combine(_directory, "prefixed-backup.img");
            await File.WriteAllBytesAsync(image, prefix.Concat(data).ToArray(), CancellationToken.None);
            string sha = Convert.ToHexString(SHA256.HashData(data));
            using var vm = CreateViewModel();
            SetBackupFields(vm, image, dataOffset: prefix.Length, data.Length, sha);

            var method = typeof(SafeDestructiveTestViewModel)
                .GetMethod("VerifyBackupImageBeforeRestoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(vm, new object[] { CancellationToken.None })!;
            Assert.DoesNotContain("selhalo", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("failed", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }, CancellationToken.None);

    private static SafeDestructiveTestViewModel CreateViewModel() =>
        new(Substitute.For<INavigationService>(), Substitute.For<ISelectedDiskService>(),
            Substitute.For<IDialogService>(), Substitute.For<IDiskSanitizationService>(), null!,
            Substitute.For<ISmartaProvider>(), null!, Substitute.For<IDiskCardRepository>(),
            Substitute.For<ICertificateGenerator>(), null!, Substitute.For<IPowerManagementService>(),
            Substitute.For<IDiskTemperatureMonitor>());

    private static void SetBackupFields(SafeDestructiveTestViewModel vm, string image, long dataOffset, long totalBytes, string sha)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(SafeDestructiveTestViewModel);
        type.GetField("_backupImagePath", flags)!.SetValue(vm, image);
        type.GetField("_backupDataStartOffset", flags)!.SetValue(vm, dataOffset);
        type.GetField("_backupTotalBytes", flags)!.SetValue(vm, totalBytes);
        type.GetField("_backupSha256", flags)!.SetValue(vm, sha);
        type.GetField("_backupVerified", flags)!.SetValue(vm, true);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
