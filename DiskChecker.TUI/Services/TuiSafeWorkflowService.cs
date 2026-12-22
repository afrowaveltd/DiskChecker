using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Operating mode of the safe destructive workflow. Both modes create a verified
/// raw sector image; only <see cref="RawBackupRestore"/> continues with the
/// destructive test and restores the original data afterwards.
/// </summary>
public enum TuiSafeMode
{
    /// <summary>Raw backup, verification, destructive test, restore, verification.</summary>
    RawBackupRestore,

    /// <summary>Verified raw backup only: a rescue copy, the source stays untouched.</summary>
    BackupOnly,
}

/// <summary>
/// Contents of <c>backup_manifest.json</c>. The image is only usable for a restore
/// when the recorded <see cref="Sha256"/> matches a fresh hash of the image.
/// </summary>
public sealed record TuiSafeBackupManifest
{
    /// <summary>Device path of the source that was imaged.</summary>
    public string SourceDrive { get; init; } = string.Empty;

    /// <summary>Human readable model of the source device.</summary>
    public string SourceModel { get; init; } = string.Empty;

    /// <summary>Creation timestamp, ISO 8601 round-trip format.</summary>
    public string BackupDate { get; init; } = string.Empty;

    /// <summary>Image format discriminator: <c>RawImage</c> or <c>VhdxImage</c>.</summary>
    public string Mode { get; init; } = "RawImage";

    /// <summary>Human readable image format label.</summary>
    public string ImageFormat { get; init; } = "Raw mountable IMG";

    /// <summary>Image file name inside the backup folder, when mountable.</summary>
    public string? MountableImage { get; init; }

    /// <summary>Number of bytes stored in the image payload (virtual disk size).</summary>
    public long TotalBytes { get; init; }

    /// <summary>Streaming block size in bytes.</summary>
    public int BlockSize { get; init; }

    /// <summary>Bytes that could not be read and were replaced by zeros.</summary>
    public long UnreadableBytes { get; init; }

    /// <summary>SHA-256 of the complete payload (the virtual disk bytes).</summary>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>Offset of the payload in the image file (fixed VHDx header/metadata).</summary>
    public long DataStartOffset { get; init; }

    /// <summary>Virtual disk size recorded for fixed VHDx images.</summary>
    public long VirtualDiskBytes { get; init; }

    /// <summary>Number of image parts (always one for the safe workflow).</summary>
    public int Parts { get; init; } = 1;

    /// <summary>Image part file names relative to the backup folder.</summary>
    public List<string> PartFiles { get; init; } = new();
}

/// <summary>One progress sample of a streaming copy operation.</summary>
public sealed record TuiSafeTransferProgress(
    long BytesProcessed,
    long TotalBytes,
    double SpeedMbps,
    TimeSpan Elapsed,
    TimeSpan? Eta,
    long UnreadableBytes = 0,
    string? StatusDetail = null)
{
    /// <summary>Completion of the operation in percent.</summary>
    public double Percent => TotalBytes <= 0 ? 0 : Math.Clamp(BytesProcessed * 100d / TotalBytes, 0, 100);
}

/// <summary>Result of a completed raw backup.</summary>
public sealed record TuiSafeBackupResult(
    string ImagePath,
    string ManifestPath,
    TuiSafeBackupManifest Manifest,
    bool Verified)
{
    /// <summary>Bytes stored in the image.</summary>
    public long TotalBytes => Manifest.TotalBytes;

    /// <summary>Bytes that could not be read and were zero filled.</summary>
    public long UnreadableBytes => Manifest.UnreadableBytes;

    /// <summary>SHA-256 recorded in the manifest.</summary>
    public string Sha256 => Manifest.Sha256;

    /// <summary>Payload offset inside the image (non-zero for fixed VHDx).</summary>
    public long DataStartOffset => Manifest.DataStartOffset;

    /// <summary>
    /// A rescue image that contains zero filled gaps is not a lossless backup, so
    /// the destructive phase must never run on top of it.
    /// </summary>
    public bool CanRunDestructivePhase => Manifest.UnreadableBytes == 0;
}

/// <summary>Result of a completed restore.</summary>
public sealed record TuiSafeRestoreResult(string ImagePath, string TargetPath, long BytesWritten);

/// <summary>A volume that can hold the raw backup image.</summary>
public sealed record TuiSafeBackupTarget(string Root, string Label, long FreeBytes, long TotalBytes)
{
    /// <summary>True when the target can hold an image of <paramref name="requiredBytes"/>.</summary>
    public bool HasRoomFor(long requiredBytes) => FreeBytes >= requiredBytes;
}

/// <summary>
/// Streaming engine of the "safe destructive test" screen: raw image backup,
/// SHA-256 verification, restore and restore verification.
/// <para>
/// Every operation works on plain paths (source, target, size), so the complete
/// backup / verify / restore round-trip can be exercised against temporary files
/// without touching a physical disk. The destructive test itself is not part of
/// this service; it stays behind <see cref="DiskChecker.Core.Interfaces.IDiskSanitizationService"/>.
/// </para>
/// </summary>
public sealed class TuiSafeWorkflowService
{
    /// <summary>Streaming block size: 1 MiB, identical to the desktop workflow.</summary>
    public const int BlockSize = 1024 * 1024;

    /// <summary>Abort when this many consecutive blocks cannot be read.</summary>
    public const int MaxConsecutiveUnreadableBlocks = 64;

    /// <summary>File name of the raw sector image.</summary>
    public const string ImageFileName = "disk_image.raw";

    /// <summary>File name of the fixed VHDx image.</summary>
    public const string VhdxImageFileName = "disk_image.vhdx";

    /// <summary>File name of the backup manifest.</summary>
    public const string ManifestFileName = "backup_manifest.json";

    /// <summary>Prefix of the per-run backup folder.</summary>
    public const string BackupFolderPrefix = "DiskChecker_SafeBackup_";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Opens the source device read only. Replaced by tests to simulate unreadable
    /// blocks without a failing physical device.
    /// </summary>
    internal Func<string, Stream> SourceStreamFactory { get; set; } = CreateSourceStream;

    /// <summary>
    /// Opens the restore target for writing. Replaced by tests that do not want to
    /// write into a device path.
    /// </summary>
    internal Func<string, Stream> TargetStreamFactory { get; set; } = CreateTargetStream;

    /// <summary>
    /// Test seam for region verification/hash reads. Production opens a fresh read-only
    /// stream directly; device paths (for example <c>\\.\PhysicalDriveN</c>) must not be
    /// rejected by <see cref="File.Exists"/> before the stream is opened.
    /// </summary>
    internal Func<string, Stream> RegionStreamFactory { get; set; } = static path =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, BlockSize, FileOptions.SequentialScan);

    /// <summary>
    /// Streams the complete source device into a raw image inside a fresh backup
    /// folder below <paramref name="targetDirectory"/> and writes the manifest.
    /// Unreadable blocks are zero filled and counted; the operation aborts when more
    /// than <see cref="MaxConsecutiveUnreadableBlocks"/> blocks in a row fail.
    /// </summary>
    public Task<TuiSafeBackupResult> CreateBackupAsync(
        string sourcePath,
        string targetDirectory,
        long totalBytes,
        string sourceModel = "",
        IProgress<TuiSafeTransferProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        CreateBackupCoreAsync(sourcePath, targetDirectory, totalBytes, sourceModel, progress,
            TuiBackupMode.RawImage, sourceIsUsb: false, cancellationToken);

    /// <summary>Creates a raw or fixed VHDx backup image with a durable manifest.</summary>
    public Task<TuiSafeBackupResult> CreateBackupAsync(
        string sourcePath,
        string targetDirectory,
        long totalBytes,
        string sourceModel,
        IProgress<TuiSafeTransferProgress>? progress,
        TuiBackupMode imageFormat,
        CancellationToken cancellationToken) =>
        CreateBackupCoreAsync(sourcePath, targetDirectory, totalBytes, sourceModel, progress,
            imageFormat, sourceIsUsb: false, cancellationToken);

    /// <summary>Creates a raw or fixed VHDx backup image with USB-aware failure diagnostics.</summary>
    public Task<TuiSafeBackupResult> CreateBackupAsync(
        string sourcePath,
        string targetDirectory,
        long totalBytes,
        string sourceModel,
        IProgress<TuiSafeTransferProgress>? progress,
        TuiBackupMode imageFormat,
        bool sourceIsUsb,
        CancellationToken cancellationToken) =>
        CreateBackupCoreAsync(sourcePath, targetDirectory, totalBytes, sourceModel, progress,
            imageFormat, sourceIsUsb, cancellationToken);

    private async Task<TuiSafeBackupResult> CreateBackupCoreAsync(
        string sourcePath,
        string targetDirectory,
        long totalBytes,
        string sourceModel,
        IProgress<TuiSafeTransferProgress>? progress,
        TuiBackupMode imageFormat,
        bool sourceIsUsb,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(totalBytes);
        if (!TuiBackupDestinationSafety.IsIndependent(sourcePath, targetDirectory))
        {
            throw new InvalidOperationException(
                "Záložní cíl leží na stejném fyzickém disku jako zdrojový disk. Vyberte jiný disk.");
        }
        if (imageFormat == TuiBackupMode.FileLevel)
            throw new NotSupportedException("The safe destructive workflow supports only raw and VHDx disk images.");
        bool vhdx = imageFormat == TuiBackupMode.VhdxImage;
        if (vhdx && (totalBytes <= 0 || totalBytes % 512 != 0))
            throw new ArgumentOutOfRangeException(nameof(totalBytes),
                "Velikost virtuálního disku VHDx musí být kladný násobek 512 B.");

        string folder = CreateBackupFolder(targetDirectory);
        string imageName = vhdx ? VhdxImageFileName : ImageFileName;
        string imagePath = Path.Combine(folder, imageName);
        string manifestPath = Path.Combine(folder, ManifestFileName);

        long dataStartOffset = 0;
        if (vhdx)
        {
            dataStartOffset = TuiVhdxImageUtility.CalculateDataStartOffset(totalBytes);
            await TuiVhdxImageUtility.WriteFixedHeaderAsync(imagePath, totalBytes, cancellationToken)
                .ConfigureAwait(false);
        }

        var buffer = new byte[BlockSize];
        long bytesCopied = 0;
        long unreadableBytes = 0;
        int consecutiveUnreadable = 0;
        var startedAt = Stopwatch.StartNew();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (Stream source = SourceStreamFactory(sourcePath))
        await using (var image = new FileStream(imagePath,
                         vhdx ? FileMode.Open : FileMode.Create,
                         FileAccess.Write, FileShare.Read, BlockSize, FileOptions.SequentialScan))
        {
            while (bytesCopied < totalBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int wanted = (int)Math.Min(BlockSize, totalBytes - bytesCopied);
                int read;
                bool readFailed = false;
                try
                {
                    read = await source.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var diagnosis = DiskFailureClassifier.Classify(ex, sourceIsUsb);
                    if (diagnosis.Kind is DiskFailureKind.DeviceDisappeared or DiskFailureKind.DeviceNotReady
                        or DiskFailureKind.AccessDenied or DiskFailureKind.DeviceBusy
                        or DiskFailureKind.UsbBridgeCommunication or DiskFailureKind.OpenFailed
                        or DiskFailureKind.IoTimeout)
                    {
                        // Do not fabricate zero-filled "recovered" data after the device or USB
                        // bridge vanished; abort immediately and keep the diagnosis.
                        throw new IOException(
                            $"Záloha přerušena ({diagnosis.Kind}): {ex.Message}", ex);
                    }
                    read = 0;
                    readFailed = true;
                }

                if (!readFailed && read <= 0)
                {
                    // End-of-device before the declared size means the source shrank or vanished.
                    throw new IOException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Zdroj skončil předčasně na pozici {TuiFormats.Bytes(bytesCopied)} z {TuiFormats.Bytes(totalBytes)} ({DiskFailureKind.DeviceDisappeared}). Záloha přerušena."));
                }

                if (readFailed)
                {
                    // Unreadable sector: the image stays restorable up to this point,
                    // the gap is preserved as zeros and counted in the manifest.
                    Array.Clear(buffer, 0, wanted);
                    read = wanted;
                    unreadableBytes += wanted;
                    consecutiveUnreadable++;
                    if (consecutiveUnreadable >= MaxConsecutiveUnreadableBlocks)
                    {
                        throw new IOException(string.Create(
                            CultureInfo.InvariantCulture,
                            $"Zdroj nelze číst: {consecutiveUnreadable} nečitelných bloků za sebou na pozici {TuiFormats.Bytes(bytesCopied)}. Záloha přerušena."));
                    }
                }
                else
                {
                    consecutiveUnreadable = 0;
                }

                image.Position = dataStartOffset + bytesCopied;
                await image.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                bytesCopied += read;

                progress?.Report(BuildProgress(bytesCopied, totalBytes, unreadableBytes, startedAt.Elapsed));
            }

            await image.FlushAsync(cancellationToken).ConfigureAwait(false);
            // The image must be durable on the backup volume before any destructive phase starts.
            image.Flush(flushToDisk: true);
        }

        if (vhdx)
            TuiVhdxImageUtility.ValidateFixedImageLength(imagePath, totalBytes);

        var manifest = new TuiSafeBackupManifest
        {
            SourceDrive = sourcePath,
            SourceModel = sourceModel,
            BackupDate = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
            Mode = vhdx ? "VhdxImage" : "RawImage",
            ImageFormat = vhdx ? "VHDx Fixed (mountable)" : "Raw mountable IMG",
            MountableImage = imageName,
            TotalBytes = bytesCopied,
            BlockSize = BlockSize,
            UnreadableBytes = unreadableBytes,
            Sha256 = Convert.ToHexString(hash.GetHashAndReset()),
            DataStartOffset = dataStartOffset,
            VirtualDiskBytes = totalBytes,
            Parts = 1,
            PartFiles = new List<string> { imageName },
        };

        await WriteManifestAsync(manifestPath, manifest, cancellationToken).ConfigureAwait(false);
        return new TuiSafeBackupResult(imagePath, manifestPath, manifest, Verified: false);
    }

    /// <summary>
    /// Recomputes the SHA-256 of the image and compares it with the manifest value.
    /// </summary>
    public Task<bool> VerifyImageAsync(
        string imagePath,
        string expectedSha256,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        VerifyImageCoreAsync(imagePath, expectedSha256, totalBytes, progress, 0, cancellationToken);

    /// <summary>Verifies the payload region of a raw or fixed VHDx image.</summary>
    public Task<bool> VerifyImageAsync(
        string imagePath,
        string expectedSha256,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress,
        long dataStartOffset,
        CancellationToken cancellationToken) =>
        VerifyImageCoreAsync(imagePath, expectedSha256, totalBytes, progress, dataStartOffset, cancellationToken);

    private async Task<bool> VerifyImageCoreAsync(
        string imagePath,
        string expectedSha256,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress,
        long dataStartOffset,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        ArgumentOutOfRangeException.ThrowIfNegative(dataStartOffset);

        if (!File.Exists(imagePath))
        {
            return false;
        }

        if (dataStartOffset > 0 &&
            (!TuiVhdxImageUtility.TryReadInfo(imagePath, out var info) ||
             info.DataStartOffset != dataStartOffset ||
             info.VirtualDiskSizeBytes != totalBytes))
        {
            return false;
        }

        if (new FileInfo(imagePath).Length < checked(dataStartOffset + totalBytes))
        {
            return false;
        }

        string actual = await ComputeRegionSha256CoreAsync(
            imagePath, totalBytes, progress, dataStartOffset, cancellationToken).ConfigureAwait(false);
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Re-verifies the backup image checksum immediately before writing it back to the target,
    /// then performs the restore. A changed or truncated image fails closed before any target
    /// I/O is opened.
    /// </summary>
    public Task<TuiSafeRestoreResult> RestoreVerifiedAsync(
        string imagePath,
        string targetPath,
        long totalBytes,
        string expectedSha256,
        IProgress<TuiSafeTransferProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RestoreVerifiedCoreAsync(imagePath, targetPath, totalBytes, expectedSha256, progress, 0, cancellationToken);

    /// <summary>Verifies the image payload, then restores it (VHDx payload offset aware).</summary>
    public Task<TuiSafeRestoreResult> RestoreVerifiedAsync(
        string imagePath,
        string targetPath,
        long totalBytes,
        string expectedSha256,
        IProgress<TuiSafeTransferProgress>? progress,
        long dataStartOffset,
        CancellationToken cancellationToken) =>
        RestoreVerifiedCoreAsync(imagePath, targetPath, totalBytes, expectedSha256, progress, dataStartOffset, cancellationToken);

    private async Task<TuiSafeRestoreResult> RestoreVerifiedCoreAsync(
        string imagePath,
        string targetPath,
        long totalBytes,
        string expectedSha256,
        IProgress<TuiSafeTransferProgress>? progress,
        long dataStartOffset,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        if (!await VerifyImageCoreAsync(imagePath, expectedSha256, totalBytes, null, dataStartOffset, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new InvalidDataException("Backup image checksum mismatch or truncated image; restore aborted before target I/O.");
        }

        return await RestoreCoreAsync(imagePath, targetPath, totalBytes, progress, dataStartOffset, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Streams the image back onto the target in 1 MiB blocks.
    /// </summary>
    public Task<TuiSafeRestoreResult> RestoreAsync(
        string imagePath,
        string targetPath,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RestoreCoreAsync(imagePath, targetPath, totalBytes, progress, 0, cancellationToken);

    /// <summary>Streams the raw or fixed VHDx payload back onto the target.</summary>
    public Task<TuiSafeRestoreResult> RestoreAsync(
        string imagePath,
        string targetPath,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress,
        long dataStartOffset,
        CancellationToken cancellationToken) =>
        RestoreCoreAsync(imagePath, targetPath, totalBytes, progress, dataStartOffset, cancellationToken);

    private async Task<TuiSafeRestoreResult> RestoreCoreAsync(
        string imagePath,
        string targetPath,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress,
        long dataStartOffset,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentOutOfRangeException.ThrowIfNegative(totalBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(dataStartOffset);

        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("Záložní obraz nebyl nalezen.", imagePath);
        }

        if (dataStartOffset > 0 &&
            (!TuiVhdxImageUtility.TryReadInfo(imagePath, out var info) ||
             info.DataStartOffset != dataStartOffset ||
             info.VirtualDiskSizeBytes != totalBytes))
        {
            throw new InvalidDataException("VHDx image payload does not match the expected offset or virtual disk size.");
        }

        if (new FileInfo(imagePath).Length < checked(dataStartOffset + totalBytes))
        {
            throw new InvalidDataException("Obraz zálohy je kratší než požadovaná obnova.");
        }

        var buffer = new byte[BlockSize];
        long bytesWritten = 0;
        var startedAt = Stopwatch.StartNew();

        await using (var image = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize, FileOptions.SequentialScan))
        await using (Stream target = TargetStreamFactory(targetPath))
        {
            if (dataStartOffset > 0)
            {
                image.Position = dataStartOffset;
            }

            while (bytesWritten < totalBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int wanted = (int)Math.Min(BlockSize, totalBytes - bytesWritten);
                int read = await image.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    throw new EndOfStreamException(
                        $"Obraz je kratší než manifest: obnoveno {TuiFormats.Bytes(bytesWritten)} z {TuiFormats.Bytes(totalBytes)}.");
                }

                await DiskStreamIoWatchdog.RunAsync(() =>
                {
                    target.Write(buffer, 0, read);
                    return read;
                }, "Restore write", bytesWritten, detail => progress?.Report(
                    BuildProgress(bytesWritten, totalBytes, 0, startedAt.Elapsed) with { SpeedMbps = 0, StatusDetail = detail }),
                    cancellationToken).ConfigureAwait(false);
                bytesWritten += read;
                progress?.Report(BuildProgress(bytesWritten, totalBytes, 0, startedAt.Elapsed));
            }

            // Regular file targets must not keep stale bytes beyond the restored image.
            // Block devices are restored in place and never resized.
            if (target is FileStream targetFile && !IsBlockDevicePath(targetPath))
            {
                targetFile.SetLength(bytesWritten);
            }

            await DiskStreamIoWatchdog.RunAsync(() =>
            {
                if (target is FileStream file) file.Flush(flushToDisk: true);
                else target.Flush();
                return true;
            }, "Restore flush", bytesWritten, detail => progress?.Report(
                BuildProgress(bytesWritten, totalBytes, 0, startedAt.Elapsed) with { SpeedMbps = 0, StatusDetail = detail }),
                cancellationToken).ConfigureAwait(false);
        }

        return new TuiSafeRestoreResult(imagePath, targetPath, bytesWritten);
    }

    private static bool IsBlockDevicePath(string path) =>
        path.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\", StringComparison.Ordinal);

    /// <summary>
    /// Verifies the restored region on the target by recomputing its SHA-256.
    /// </summary>
    public async Task<bool> VerifyRestoreAsync(
        string targetPath,
        long totalBytes,
        string expectedSha256,
        IProgress<TuiSafeTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);

        // File.Exists returns false for Windows device paths such as \\.\PhysicalDriveN.
        // Block devices must be opened/read directly so restore verification works on real
        // hardware; only regular-file targets use the existence shortcut.
        if (!IsBlockDevicePath(targetPath) && !File.Exists(targetPath))
        {
            return false;
        }

        string actual = await ComputeRegionSha256Async(targetPath, totalBytes, progress, cancellationToken).ConfigureAwait(false);
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Computes the SHA-256 of the first <paramref name="totalBytes"/> bytes of a file.
    /// </summary>
    public Task<string> ComputeRegionSha256Async(
        string path,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ComputeRegionSha256CoreAsync(path, totalBytes, progress, 0, cancellationToken);

    /// <summary>Computes the SHA-256 of a payload region starting at <paramref name="startOffset"/>.</summary>
    public Task<string> ComputeRegionSha256Async(
        string path,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress,
        long startOffset,
        CancellationToken cancellationToken) =>
        ComputeRegionSha256CoreAsync(path, totalBytes, progress, startOffset, cancellationToken);

    private async Task<string> ComputeRegionSha256CoreAsync(
        string path,
        long totalBytes,
        IProgress<TuiSafeTransferProgress>? progress,
        long startOffset,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(totalBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(startOffset);

        var buffer = new byte[BlockSize];
        long hashed = 0;
        var startedAt = Stopwatch.StartNew();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using Stream stream = RegionStreamFactory(path);
        if (startOffset > 0)
        {
            stream.Position = startOffset;
        }
        while (hashed < totalBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int wanted = (int)Math.Min(BlockSize, totalBytes - hashed);
            int read = await DiskStreamIoWatchdog.RunAsync(() => stream.Read(buffer, 0, wanted),
                "Image/restore verification", hashed, detail => progress?.Report(
                    BuildProgress(hashed, totalBytes, 0, startedAt.Elapsed) with { SpeedMbps = 0, StatusDetail = detail }),
                cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new EndOfStreamException(
                    $"Neočekávaný konec souboru při výpočtu kontrolního součtu ({TuiFormats.Bytes(hashed)} z {TuiFormats.Bytes(totalBytes)}).");
            }

            hash.AppendData(buffer, 0, read);
            hashed += read;
            progress?.Report(BuildProgress(hashed, totalBytes, 0, startedAt.Elapsed));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Creates the per-run backup folder <c>DiskChecker_SafeBackup_yyyyMMdd_HHmmss</c>.
    /// </summary>
    public static string CreateBackupFolder(string targetDirectory, DateTime? timestamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);

        Directory.CreateDirectory(targetDirectory);
        string baseName = BackupFolderPrefix +
                          (timestamp ?? DateTime.Now).ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string candidate = Path.Combine(targetDirectory, baseName);
        int suffix = 1;
        while (Directory.Exists(candidate))
        {
            suffix++;
            candidate = Path.Combine(targetDirectory, baseName + "_" + suffix.ToString(CultureInfo.InvariantCulture));
        }

        Directory.CreateDirectory(candidate);
        return candidate;
    }

    /// <summary>Serializes a manifest for <c>backup_manifest.json</c>.</summary>
    public static string SerializeManifest(TuiSafeBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(manifest, ManifestJsonOptions);
    }

    /// <summary>Parses the contents of <c>backup_manifest.json</c>.</summary>
    public static TuiSafeBackupManifest? DeserializeManifest(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TuiSafeBackupManifest>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Writes <c>backup_manifest.json</c> next to the image.</summary>
    public static async Task WriteManifestAsync(
        string manifestPath,
        TuiSafeBackupManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentNullException.ThrowIfNull(manifest);

        byte[] payload = System.Text.Encoding.UTF8.GetBytes(SerializeManifest(manifest));
        await using var stream = new FileStream(
            manifestPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Reads <c>backup_manifest.json</c>, returning <c>null</c> when it is unusable.</summary>
    public static async Task<TuiSafeBackupManifest?> ReadManifestAsync(
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);

        if (!File.Exists(manifestPath))
        {
            return null;
        }

        string json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        return DeserializeManifest(json);
    }

    /// <summary>Discovers volumes that could hold the backup image.</summary>
    public static IReadOnlyList<TuiSafeBackupTarget> DiscoverTargets(string? excludedPath = null) =>
        TuiImageBackupService.GetWritableTargets(excludedPath)
            .Select(target => new TuiSafeBackupTarget(target.Root, target.Label, target.FreeBytes, target.TotalBytes))
            .ToArray();

    private static TuiSafeTransferProgress BuildProgress(long processed, long total, long unreadableBytes, TimeSpan elapsed)
    {
        double seconds = elapsed.TotalSeconds;
        double bytesPerSecond = seconds > 0.5 ? processed / seconds : 0;
        double speedMbps = bytesPerSecond / (1024d * 1024d);
        TimeSpan? eta = bytesPerSecond > 0 && total > processed
            ? TimeSpan.FromSeconds((total - processed) / bytesPerSecond)
            : null;

        return new TuiSafeTransferProgress(processed, total, speedMbps, elapsed, eta, unreadableBytes);
    }

    private static Stream CreateSourceStream(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize, FileOptions.SequentialScan);

    private static Stream CreateTargetStream(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, 1, FileOptions.SequentialScan | FileOptions.WriteThrough);
}
