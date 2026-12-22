using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Hardware.Sanitization;

namespace DiskChecker.TUI.Services;

/// <summary>Backup strategy offered by the terminal backup screen.</summary>
public enum TuiBackupMode
{
    /// <summary>Copy a chosen directory tree to the target volume.</summary>
    FileLevel = 0,

    /// <summary>Byte-for-byte sector image of the whole device.</summary>
    RawImage = 1,

    /// <summary>Fixed VHDx image of the whole device.</summary>
    VhdxImage = 2,
}

/// <summary>Provides localized text for the progress output produced by the image service.</summary>
/// <param name="key">Locale key.</param>
/// <param name="args">Optional format arguments.</param>
public delegate string TuiLocalizer(string key, params object[] args);

/// <summary>A writable volume that can receive a backup.</summary>
public sealed record TuiBackupTarget(string Root, string Label, long FreeBytes, long TotalBytes)
{
    /// <summary>True when <paramref name="requiredBytes"/> fits while keeping the system reserve.</summary>
    public bool Fits(long requiredBytes, long reserveBytes) => FreeBytes - reserveBytes >= requiredBytes;

    /// <summary>Free space usable for a backup once the system reserve is kept.</summary>
    public long UsableBytes(long reserveBytes) => Math.Max(0, FreeBytes - reserveBytes);
}

/// <summary>Everything the image service needs to create a backup.</summary>
public sealed class TuiBackupRequest
{
    /// <summary>Device node or image source path (opened read-only, never for write).</summary>
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>Human readable source model shown in the manifest.</summary>
    public string SourceModel { get; init; } = string.Empty;

    /// <summary>Number of bytes to read; zero means "the length of <see cref="SourcePath"/>".</summary>
    public long TotalSize { get; init; }

    /// <summary>Backup strategy.</summary>
    public TuiBackupMode Mode { get; init; } = TuiBackupMode.RawImage;

    /// <summary>Directory on the target volume that receives the backup folder.</summary>
    public string TargetRoot { get; init; } = string.Empty;

    /// <summary>Source directory copied in <see cref="TuiBackupMode.FileLevel"/> mode.</summary>
    public string? SourceDirectory { get; init; }

    /// <summary>Estimated payload of the file level copy; used for progress only.</summary>
    public long EstimatedBytes { get; init; }

    /// <summary>True when the source disk is connected through USB (enables bridge diagnostics).</summary>
    public bool SourceIsUsb { get; init; }
}

/// <summary>Outcome of a completed backup.</summary>
public sealed class TuiBackupResult
{
    public string BackupRoot { get; init; } = string.Empty;

    public string ManifestPath { get; init; } = string.Empty;

    public string? ImagePath { get; init; }

    public long TotalBytes { get; init; }

    public long UnreadableBytes { get; init; }

    public int Parts { get; init; } = 1;

    public TuiBackupMode Mode { get; init; }

    public bool Mountable { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>True when the written image was read back and matched the streamed SHA-256.</summary>
    public bool Verified { get; init; }
}

/// <summary>Request to write an image back onto a target disk or file.</summary>
public sealed class TuiRestoreRequest
{
    /// <summary>Image part files in write order; the VHDx header is skipped by <see cref="DataStartOffset"/>.</summary>
    public IReadOnlyList<string> ImagePaths { get; init; } = Array.Empty<string>();

    /// <summary>Destination device path or regular file.</summary>
    public string TargetPath { get; init; } = string.Empty;

    /// <summary>Number of payload bytes to write.</summary>
    public long TotalBytes { get; init; }

    /// <summary>Offset inside the first part image where the payload starts (VHDx header/metadata).</summary>
    public long DataStartOffset { get; init; }

    /// <summary>Expected payload checksum from the manifest, when present.</summary>
    public string? ExpectedSha256 { get; init; }

    /// <summary>Bytes that the rescue backup could not recover from the original source.</summary>
    public long UnreadableBytes { get; init; }

    /// <summary>
    /// Confirmed physical target disk for a guarded restore to a device. Null means a
    /// regular-file target. Physical devices require this, a <see cref="VerifyTarget"/>
    /// callback, a manifest checksum and a lossless image; system disks are refused.
    /// </summary>
    public CoreDriveInfo? TargetDisk { get; init; }

    /// <summary>
    /// Fail-closed identity check executed before opening the physical target and again
    /// after the write before read-back verification.
    /// </summary>
    public Func<CancellationToken, Task>? VerifyTarget { get; init; }
}

/// <summary>Outcome of a restore.</summary>
public sealed class TuiRestoreResult
{
    public long BytesWritten { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>True only after read-back matches the manifest and no source bytes were missing.</summary>
    public bool Verified { get; init; }

    /// <summary>True when the originating rescue image included unreadable source ranges.</summary>
    public bool Partial { get; init; }

    public string? Message { get; init; }
}

/// <summary>Contents of <c>backup_manifest.json</c>.</summary>
public sealed class TuiBackupManifest
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public string? SourceDrive { get; set; }

    public string? SourceModel { get; set; }

    public string BackupDate { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public string ImageFormat { get; set; } = string.Empty;

    public string? MountableImage { get; set; }

    public long TotalBytes { get; set; }

    public int BlockSize { get; set; } = TuiImageBackupService.BlockSize;

    public long UnreadableBytes { get; set; }

    public int Parts { get; set; } = 1;

    public List<string> PartFiles { get; set; } = new();

    public string? Sha256 { get; set; }

    public long DataStartOffset { get; set; }

    public long VirtualDiskBytes { get; set; }

    public List<string> Folders { get; set; } = new();

    public List<string> Files { get; set; } = new();

    public string? Note { get; set; }

    /// <summary>Serializes the manifest next to the image.</summary>
    public void Write(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, WriteOptions));
        using var stream = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(payload, 0, payload.Length);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Reads a manifest, returning null when the file is missing or malformed.</summary>
    public static TuiBackupManifest? Read(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            return JsonSerializer.Deserialize<TuiBackupManifest>(File.ReadAllText(path), ReadOptions);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>A backup folder discovered on a visible volume.</summary>
public sealed record TuiDiscoveredBackup(
    string ManifestPath,
    string BackupRoot,
    string SourceDrive,
    string SourceModel,
    string BackupDate,
    string Mode,
    long TotalBytes,
    int Parts,
    long UnreadableBytes,
    string? Sha256,
    long DataStartOffset,
    string? ImagePath);

/// <summary>
/// Streaming backup and restore of whole disks in the terminal UI. The source device is
/// always opened read-only with <see cref="FileShare.Read"/>; the only writer is
/// <see cref="RestoreAsync"/>, which the restore screen guards with a double confirmation.
/// </summary>
public sealed class TuiImageBackupService
{
    /// <summary>I/O block size shared with the desktop application.</summary>
    public const int BlockSize = 1024 * 1024;

    /// <summary>Free space deliberately kept on the target volume (4 GiB).</summary>
    public const long SystemReserveBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>A device that returns more unreadable blocks in a row than this is considered broken.</summary>
    public const int MaxConsecutiveUnreadableBlocks = 64;

    private static readonly TuiLocalizer DefaultLocalizer = (key, _) => key;

    private readonly TuiLocalizer _localize;

    public TuiImageBackupService(TuiLocalizer? localize = null) => _localize = localize ?? DefaultLocalizer;

    /// <summary>Volume <c>Root</c> where backups are written by default.</summary>
    public static string BackupFolderPrefix(TuiBackupMode mode) => mode switch
    {
        TuiBackupMode.VhdxImage => "DiskChecker_VhdxBackup",
        TuiBackupMode.RawImage => "DiskChecker_RawBackup",
        _ => "DiskChecker_Backup",
    };

    /// <summary>Bytes a backup of <paramref name="sourceBytes"/> needs on the target volume.</summary>
    public static long GetRequiredBytes(long sourceBytes, TuiBackupMode mode)
    {
        if (sourceBytes <= 0)
        {
            return 0;
        }

        return mode == TuiBackupMode.VhdxImage
            ? TuiVhdxImageUtility.CalculateRequiredFileBytes(sourceBytes)
            : sourceBytes;
    }

    /// <summary>Writable volumes offered as backup targets (ready, not optical, not the source).</summary>
    public static IReadOnlyList<TuiBackupTarget> GetWritableTargets(string? excludedRoot = null)
    {
        var targets = new List<TuiBackupTarget>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType == DriveType.CDRom || drive.AvailableFreeSpace <= 0)
                {
                    continue;
                }

                string root = drive.RootDirectory.FullName;
                if (!string.IsNullOrEmpty(excludedRoot) &&
                    root.StartsWith(excludedRoot, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // A physical source must never be backed up onto a volume on the same disk.
                if (!string.IsNullOrEmpty(excludedRoot) &&
                    !TuiBackupDestinationSafety.IsIndependent(excludedRoot, root))
                {
                    continue;
                }

                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? root : $"{root} ({drive.VolumeLabel})";
                targets.Add(new TuiBackupTarget(root, label, drive.AvailableFreeSpace, drive.TotalSize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A removable target may disappear during discovery; skip it.
            }
        }

        return targets.OrderByDescending(target => target.FreeBytes).ToArray();
    }

    /// <summary>Free bytes available for <paramref name="path"/>, or null when it cannot be determined.</summary>
    public static long? GetFreeSpaceAt(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string? candidate;
        try
        {
            candidate = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        for (int depth = 0; depth < 24 && !string.IsNullOrEmpty(candidate); depth++)
        {
            try
            {
                var drive = new DriveInfo(candidate);
                if (drive.IsReady)
                {
                    return drive.AvailableFreeSpace;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // Not a mount point: fall through to the parent directory.
            }

            string trimmed = candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0)
            {
                break;
            }

            string? parent = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, candidate, StringComparison.Ordinal))
            {
                break;
            }

            candidate = parent;
        }

        return null;
    }

    /// <summary>Throws when <paramref name="requiredBytes"/> does not fit on the target volume.</summary>
    public static void EnsureSpace(string targetRoot, long requiredBytes)
    {
        long? free = GetFreeSpaceAt(targetRoot);
        if (free is null || requiredBytes <= 0)
        {
            return;
        }

        long usable = free.Value - SystemReserveBytes;
        if (usable >= requiredBytes)
        {
            return;
        }

        throw new IOException(
            $"Na cílovém disku není dost místa. Potřeba {TuiFormats.DecimalSize(requiredBytes)}, " +
            $"k dispozici {TuiFormats.DecimalSize(usable)} po odečtení rezervy " +
            $"{TuiFormats.DecimalSize(SystemReserveBytes)}.");
    }

    /// <summary>Finds backups in <c>DiskChecker_*Backup_*</c> folders containing a manifest.</summary>
    public static IReadOnlyList<TuiDiscoveredBackup> ScanBackups(IEnumerable<string>? roots = null)
    {
        var searchRoots = roots?.Where(root => !string.IsNullOrWhiteSpace(root)).ToArray()
            ?? DefaultScanRoots();

        var found = new List<TuiDiscoveredBackup>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string root in searchRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            IEnumerable<string> candidates;
            try
            {
                candidates = Directory.GetDirectories(root, "DiskChecker_*Backup_*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }

            foreach (string dir in candidates)
            {
                var backup = ReadBackup(dir);
                if (backup is not null && seen.Add(backup.ManifestPath))
                {
                    found.Add(backup);
                }
            }
        }

        return found
            .OrderByDescending(backup => backup.BackupDate, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reads one backup folder; returns null when it holds no usable manifest.</summary>
    public static TuiDiscoveredBackup? ReadBackup(string backupRoot)
    {
        if (string.IsNullOrWhiteSpace(backupRoot))
        {
            return null;
        }

        string manifestPath = Path.Combine(backupRoot, "backup_manifest.json");
        var manifest = TuiBackupManifest.Read(manifestPath);
        if (manifest is null)
        {
            return null;
        }

        string? imagePath = ResolveImagePath(backupRoot, manifest);
        return new TuiDiscoveredBackup(
            manifestPath,
            backupRoot,
            manifest.SourceDrive ?? "?",
            manifest.SourceModel ?? "?",
            manifest.BackupDate,
            manifest.Mode,
            manifest.TotalBytes > 0 ? manifest.TotalBytes : manifest.VirtualDiskBytes,
            manifest.Parts,
            manifest.UnreadableBytes,
            manifest.Sha256,
            manifest.DataStartOffset,
            imagePath);
    }

    /// <summary>Image part files of a discovered backup, in write order.</summary>
    public static IReadOnlyList<string> ResolveImagePaths(TuiDiscoveredBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (string.IsNullOrEmpty(backup.ImagePath) || !File.Exists(backup.ImagePath))
        {
            return Array.Empty<string>();
        }

        return new[] { backup.ImagePath };
    }

    /// <summary>Creates a backup according to <paramref name="request"/>.</summary>
    public async Task<TuiBackupResult> RunAsync(TuiBackupRequest request, TuiProgress? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Mode switch
        {
            TuiBackupMode.FileLevel => await RunFileLevelAsync(request, progress, cancellationToken).ConfigureAwait(false),
            TuiBackupMode.VhdxImage => await RunImageAsync(request, isVhdx: true, progress, cancellationToken).ConfigureAwait(false),
            _ => await RunImageAsync(request, isVhdx: false, progress, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>
    /// Restores an image to a regular file through a verified staging file.
    /// Physical devices remain disabled until identity, mount and size validation is implemented.
    /// </summary>
    public async Task<TuiRestoreResult> RestoreAsync(TuiRestoreRequest request, TuiProgress? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TargetPath);
        ArgumentOutOfRangeException.ThrowIfNegative(request.TotalBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(request.DataStartOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(request.UnreadableBytes);

        // A typed /dev or PhysicalDrive path is not a sufficient identity: direct device
        // restore is allowed only through the guarded path below with a confirmed TargetDisk.
        if (IsBlockDeviceTarget(request.TargetPath) && request.TargetDisk is null)
        {
            throw new NotSupportedException(
                "Direct restore to a physical disk requires a confirmed target disk identity. " +
                "Choose the physical target from the detected disk list so its identity can be verified.");
        }

        if (request.ImagePaths.Count == 0)
        {
            throw new FileNotFoundException("Obraz zálohy nebyl nalezen.");
        }

        // Missing parts must never be silently omitted, even if earlier parts exist.
        var parts = request.ImagePaths.ToArray();
        foreach (string part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || !File.Exists(part))
            {
                throw new FileNotFoundException("Chybí část záložního obrazu.", part);
            }
        }

        var targetPath = Path.GetFullPath(request.TargetPath);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var resolvedTarget = ResolveExistingPath(targetPath);
        if (parts.Any(part => comparer.Equals(resolvedTarget, ResolveExistingPath(part))))
        {
            throw new InvalidOperationException("Obraz zálohy nesmí být současně cílem obnovy.");
        }

        // A nonzero payload offset is permitted only for a verified fixed VHDX.
        if (request.DataStartOffset == 0 &&
            parts.Any(part => string.Equals(Path.GetExtension(part), ".vhdx", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("VHDX nelze obnovit jako prostý RAW soubor bez validace.");
        }

        long? virtualDiskBytes = null;
        if (request.DataStartOffset > 0)
        {
            if (parts.Length != 1 ||
                !TuiVhdxImageUtility.TryReadInfo(parts[0], out var info) ||
                info.DataStartOffset != request.DataStartOffset ||
                (request.TotalBytes > 0 && info.VirtualDiskSizeBytes != request.TotalBytes))
            {
                throw new InvalidDataException("Obraz VHDX neprošel validací nebo neodpovídá manifestu.");
            }

            virtualDiskBytes = info.VirtualDiskSizeBytes;
        }

        long available = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            long offset = i == 0 ? request.DataStartOffset : 0;
            long size = new FileInfo(parts[i]).Length;
            if (offset > size)
            {
                throw new InvalidDataException("Začátek dat leží za koncem záložního obrazu.");
            }

            available = checked(available + size - offset);
        }

        long totalBytes = request.TotalBytes > 0 ? request.TotalBytes : virtualDiskBytes ?? available;
        if (totalBytes <= 0 || available < totalBytes)
        {
            throw new InvalidDataException("Záložní obraz je kratší než požadovaná obnova.");
        }

        if (request.TargetDisk is not null)
        {
            return await RestoreToDeviceAsync(request, targetPath, parts, totalBytes, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        string directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("Cílový adresář není platný.");
        Directory.CreateDirectory(directory);
        string stagingPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.restore-{Guid.NewGuid():N}.tmp");

        long written = 0;
        string writtenSha256;
        var startedUtc = DateTime.UtcNow;
        var buffer = new byte[BlockSize];

        try
        {
            if (progress is not null)
            {
                progress.Phase = _localize("Tui.Restore.Phase.Writing");
            }

            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using var target = new FileStream(
                    stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    BlockSize, FileOptions.SequentialScan);

                for (int index = 0; index < parts.Length && written < totalBytes; index++)
                {
                    using var source = new FileStream(
                        parts[index], FileMode.Open, FileAccess.Read, FileShare.Read,
                        BlockSize, FileOptions.SequentialScan);
                    if (index == 0)
                    {
                        source.Position = request.DataStartOffset;
                    }

                    while (written < totalBytes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int wanted = (int)Math.Min(BlockSize, totalBytes - written);
                        int read = await source.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, read);
                        written += read;
                        Report(progress, written, totalBytes, startedUtc, "Tui.Restore.Metric.Blocks", written / BlockSize, totalBytes / BlockSize);
                    }
                }

                if (written != totalBytes)
                {
                    throw new EndOfStreamException($"Obraz byl během obnovy zkrácen ({written}/{totalBytes} B).");
                }

                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                target.Flush(flushToDisk: true);
                writtenSha256 = Convert.ToHexString(hash.GetHashAndReset());
            }

            // Verify what the destination filesystem can actually read, not merely
            // the bytes submitted to WriteAsync. Any mismatch preserves the old target.
            string readbackSha256 = await HashStagedFileAsync(stagingPath, totalBytes, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(readbackSha256, writtenSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Kontrolní součet zpětně přečteného cíle se liší od zapsaných dat.");
            }

            bool hasManifestHash = !string.IsNullOrWhiteSpace(request.ExpectedSha256);
            if (hasManifestHash &&
                !string.Equals(readbackSha256, request.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("SHA-256 obnovených dat neodpovídá manifestu. Původní cíl zůstal zachován.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagingPath, targetPath, overwrite: true);

            bool partial = request.UnreadableBytes > 0;
            bool verified = hasManifestHash && !partial;
            string message = partial
                ? _localize("Tui.Restore.Log.Partial", request.UnreadableBytes)
                : verified
                    ? _localize("Tui.Restore.Log.Verified")
                    : _localize("Tui.Restore.Log.NoChecksum");

            if (progress is not null)
            {
                progress.Percent = 100;
                progress.Phase = _localize("Tui.Restore.Phase.Done");
                progress.Detail = TuiFormats.DecimalSize(written);
                progress.AddLog(_localize("Tui.Restore.Log.Done", TuiFormats.DecimalSize(written)));
                progress.AddLog(message);
                progress.UpdateFromElapsed(startedUtc);
            }

            return new TuiRestoreResult
            {
                BytesWritten = written,
                Sha256 = readbackSha256,
                Verified = verified,
                Partial = partial,
                Message = message,
            };
        }
        finally
        {
            // A failed or cancelled restore must not overwrite the original target.
            if (File.Exists(stagingPath))
            {
                File.Delete(stagingPath);
            }
        }
    }

    /// <summary>
    /// Guarded restore directly onto a confirmed physical device: verifies the manifest
    /// checksum over the image payload before opening the target, requires a lossless image,
    /// refuses system disks and undersized targets, re-verifies the target identity before
    /// and after writing, streams with I/O watchdog, flushes to disk, and verifies the full
    /// restored payload by read-back SHA-256.
    /// </summary>
    private async Task<TuiRestoreResult> RestoreToDeviceAsync(
        TuiRestoreRequest request,
        string targetPath,
        IReadOnlyList<string> parts,
        long totalBytes,
        TuiProgress? progress,
        CancellationToken cancellationToken)
    {
        var targetDisk = request.TargetDisk!;
        if (string.IsNullOrWhiteSpace(request.ExpectedSha256))
        {
            throw new InvalidDataException(
                "Obnova na fyzický disk vyžaduje kontrolní součet SHA-256 z manifestu.");
        }
        if (request.UnreadableBytes > 0)
        {
            throw new InvalidDataException(
                "Obraz zálohy obsahuje nečitelné bloky; obnova na fyzický disk není bezpečná.");
        }
        if (request.VerifyTarget is null)
        {
            throw new InvalidOperationException(
                "Obnova na fyzický disk vyžaduje ověření identity cílového disku.");
        }

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.IsNullOrWhiteSpace(targetDisk.Path) ||
            !string.Equals(targetDisk.Path, targetPath, pathComparison))
        {
            throw new InvalidOperationException("Cíl obnovy neodpovídá potvrzenému fyzickému disku.");
        }
        if (!targetDisk.IsPhysical || !targetDisk.IsReady)
        {
            throw new InvalidOperationException("Cílový fyzický disk není dostupný.");
        }
        if (targetDisk.IsSystemDisk)
        {
            throw new InvalidOperationException("Na systémový disk nelze v této aplikaci obnovovat.");
        }
        if (targetDisk.TotalSize <= 0 || targetDisk.TotalSize < totalBytes)
        {
            throw new IOException(
                $"Cílový disk je menší než obraz zálohy ({targetDisk.TotalSize} B < {totalBytes} B).");
        }

        if (progress is not null)
        {
            progress.Phase = _localize("Tui.Restore.Phase.VerifyingImage");
        }

        // Verify the complete image payload before touching the target device.
        string imageSha256 = await ComputePayloadSha256Async(
            parts, request.DataStartOffset, totalBytes, progress, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(imageSha256, request.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "SHA-256 obrazu zálohy neodpovídá manifestu. Cílový disk nebyl změněn.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        await request.VerifyTarget(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        long written = 0;
        var startedUtc = DateTime.UtcNow;
        var buffer = new byte[BlockSize];

        if (progress is not null)
        {
            progress.Phase = _localize("Tui.Restore.Phase.Writing");
        }

        // Physical device: FileMode.Open only (never create), no truncation, write-through.
        using (var target = new FileStream(
                   targetPath, FileMode.Open, FileAccess.Write, FileShare.Read,
                   BlockSize, FileOptions.SequentialScan | FileOptions.WriteThrough))
        {
            for (int index = 0; index < parts.Count && written < totalBytes; index++)
            {
                using var source = new FileStream(
                    parts[index], FileMode.Open, FileAccess.Read, FileShare.Read,
                    BlockSize, FileOptions.SequentialScan);
                if (index == 0)
                {
                    source.Position = request.DataStartOffset;
                }

                while (written < totalBytes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int wanted = (int)Math.Min(BlockSize, totalBytes - written);
                    int read = await source.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await DiskStreamIoWatchdog.RunAsync(() =>
                    {
                        target.Write(buffer, 0, read);
                        return read;
                    }, "Restore write", written, _ => { }, cancellationToken).ConfigureAwait(false);

                    written += read;
                    Report(progress, written, totalBytes, startedUtc, "Tui.Restore.Metric.Blocks",
                        written / BlockSize, totalBytes / BlockSize);
                }
            }

            if (written != totalBytes)
            {
                throw new EndOfStreamException($"Obraz byl během obnovy zkrácen ({written}/{totalBytes} B).");
            }

            await DiskStreamIoWatchdog.RunAsync(() =>
            {
                target.Flush(flushToDisk: true);
                return true;
            }, "Restore flush", written, _ => { }, cancellationToken).ConfigureAwait(false);
        }

        await request.VerifyTarget(cancellationToken).ConfigureAwait(false);
        string readbackSha256 = await HashStagedFileAsync(targetPath, totalBytes, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(readbackSha256, imageSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "Ověření obnoveného fyzického disku selhalo: SHA-256 nesouhlasí. Obraz zálohy zůstal zachován.");
        }

        if (progress is not null)
        {
            progress.Percent = 100;
            progress.Phase = _localize("Tui.Restore.Phase.Done");
            progress.Detail = TuiFormats.DecimalSize(written);
            progress.AddLog(_localize("Tui.Restore.Log.Done", TuiFormats.DecimalSize(written)));
            progress.AddLog(_localize("Tui.Restore.Log.Verified"));
            progress.UpdateFromElapsed(startedUtc);
        }

        return new TuiRestoreResult
        {
            BytesWritten = written,
            Sha256 = readbackSha256,
            Verified = true,
            Partial = false,
            Message = _localize("Tui.Restore.Log.Verified"),
        };
    }

    /// <summary>Hashes the image payload region(s) without modifying any target.</summary>
    private async Task<string> ComputePayloadSha256Async(
        IReadOnlyList<string> parts,
        long dataStartOffset,
        long totalBytes,
        TuiProgress? progress,
        CancellationToken cancellationToken)
    {
        var startedUtc = DateTime.UtcNow;
        var buffer = new byte[BlockSize];
        long processed = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int index = 0; index < parts.Count && processed < totalBytes; index++)
        {
            using var source = new FileStream(
                parts[index], FileMode.Open, FileAccess.Read, FileShare.Read,
                BlockSize, FileOptions.SequentialScan);
            if (index == 0)
            {
                source.Position = dataStartOffset;
            }

            while (processed < totalBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int wanted = (int)Math.Min(BlockSize, totalBytes - processed);
                int read = await source.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
                processed += read;
                Report(progress, processed, totalBytes, startedUtc, "Tui.Restore.Metric.Blocks",
                    processed / BlockSize, totalBytes / BlockSize);
            }
        }

        if (processed != totalBytes)
        {
            throw new InvalidDataException("Záložní obraz je kratší než požadovaná obnova.");
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Resolves file and ancestor-directory symlinks before comparing paths.</summary>
    private static string ResolveExistingPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            fullPath = Path.Combine(ResolveDirectoryLinks(parent), Path.GetFileName(fullPath));
        }

        if (File.Exists(fullPath) && new FileInfo(fullPath).ResolveLinkTarget(returnFinalTarget: true) is { } link)
        {
            return ResolveExistingPath(link.FullName);
        }

        return fullPath;
    }

    /// <summary>Canonicalizes each existing parent directory, including symlinked ancestors.</summary>
    private static string ResolveDirectoryLinks(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent) || parent == fullPath)
        {
            return fullPath;
        }

        string resolvedPath = Path.Combine(ResolveDirectoryLinks(parent), Path.GetFileName(fullPath));
        var directory = new DirectoryInfo(resolvedPath);
        if (directory.Exists && directory.ResolveLinkTarget(returnFinalTarget: true) is { } link)
        {
            return Path.GetFullPath(link.FullName);
        }

        return resolvedPath;
    }

    /// <summary>Hashes exactly the restored payload from a fresh read-only stream.</summary>
    private async Task<string> HashStagedFileAsync(string path, long length, CancellationToken cancellationToken)
    {
        await using Stream source = ReadbackStreamFactory(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BlockSize];
        long readTotal = 0;
        while (readTotal < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int wanted = (int)Math.Min(buffer.Length, length - readTotal);
            int read = await source.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new EndOfStreamException("Zpětné čtení cíle skončilo předčasně.");
            }

            hash.AppendData(buffer, 0, read);
            readTotal += read;
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Test seam for deterministic read-back fault injection. Production always opens
    /// the staged regular file read-only through a fresh file handle.
    /// </summary>
    internal Func<string, Stream> ReadbackStreamFactory { get; set; } =
        static path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BlockSize, FileOptions.SequentialScan);

    /// <summary>
    /// Source device stream seam. Production opens a read-only unbuffered-friendly stream;
    /// block-device paths are never pre-validated with <see cref="File.Exists"/>.
    /// </summary>
    internal Func<string, Stream> SourceStreamFactory { get; set; } =
        static path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BlockSize, FileOptions.SequentialScan);

    /// <summary>Independence check seam for synthetic device-path tests.</summary>
    internal Func<string, string, bool> DestinationSafetyCheck { get; set; } =
        TuiBackupDestinationSafety.IsIndependent;

    private static IReadOnlyList<string> DefaultScanRoots()
    {
        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.IsReady && drive.DriveType != DriveType.CDRom)
                {
                    roots.Add(drive.RootDirectory.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Unreadable volumes are simply not searched.
            }
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home))
        {
            roots.Add(home);
        }

        return roots;
    }

    private static string? ResolveImagePath(string backupRoot, TuiBackupManifest manifest)
    {
        if (!string.IsNullOrWhiteSpace(manifest.MountableImage))
        {
            if (File.Exists(manifest.MountableImage))
            {
                return manifest.MountableImage;
            }

            string local = Path.Combine(backupRoot, Path.GetFileName(manifest.MountableImage));
            if (File.Exists(local))
            {
                return local;
            }
        }

        foreach (string name in new[] { "disk_image.img", "disk_image.vhdx", "disk_image.raw" })
        {
            string candidate = Path.Combine(backupRoot, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (string pattern in new[] { "disk_image.img.part*", "disk_image.vhdx.part*" })
        {
            try
            {
                var parts = Directory.GetFiles(backupRoot, pattern, SearchOption.TopDirectoryOnly);
                if (parts.Length > 0)
                {
                    return parts.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).First();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore unreadable part folders.
            }
        }

        return null;
    }

    private static bool IsBlockDeviceTarget(string path) =>
        path.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\", StringComparison.Ordinal);

    private async Task<TuiBackupResult> RunImageAsync(
        TuiBackupRequest request,
        bool isVhdx,
        TuiProgress? progress,
        CancellationToken cancellationToken)
    {
        bool isVirtualOrRegular = !IsBlockDeviceTarget(request.SourcePath);
        if (string.IsNullOrWhiteSpace(request.SourcePath) ||
            (isVirtualOrRegular && !File.Exists(request.SourcePath)))
        {
            throw new FileNotFoundException("Zdrojový disk nebyl nalezen.", request.SourcePath);
        }

        if (!DestinationSafetyCheck(request.SourcePath, request.TargetRoot))
        {
            throw new InvalidOperationException(
                "Záložní cíl leží na stejném fyzickém disku jako zdrojový disk. Vyberte jiný disk.");
        }

        long totalSize = request.TotalSize;
        if (totalSize <= 0)
        {
            if (!isVirtualOrRegular)
            {
                throw new InvalidOperationException("Zdrojový disk hlásí nulovou velikost — zálohu nelze vytvořit.");
            }
            totalSize = new FileInfo(request.SourcePath).Length;
        }
        if (totalSize <= 0)
        {
            throw new InvalidOperationException("Zdrojový disk hlásí nulovou velikost — zálohu nelze vytvořit.");
        }

        EnsureSpace(request.TargetRoot, GetRequiredBytes(totalSize, isVhdx ? TuiBackupMode.VhdxImage : TuiBackupMode.RawImage));

        string backupRoot = Path.Combine(
            request.TargetRoot,
            BackupFolderPrefix(isVhdx ? TuiBackupMode.VhdxImage : TuiBackupMode.RawImage) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(backupRoot);

        string imagePath = Path.Combine(backupRoot, isVhdx ? "disk_image.vhdx" : "disk_image.img");
        long dataStartOffset = 0;
        if (isVhdx)
        {
            dataStartOffset = TuiVhdxImageUtility.CalculateDataStartOffset(totalSize);
            await TuiVhdxImageUtility.WriteFixedHeaderAsync(imagePath, totalSize, cancellationToken).ConfigureAwait(false);
        }

        if (progress is not null)
        {
            progress.Phase = _localize("Tui.Backup.Phase.Streaming");
            progress.Detail = request.SourcePath;
        }

        var startedUtc = DateTime.UtcNow;
        var buffer = new byte[BlockSize];
        long bytesRead = 0;
        long unreadableBytes = 0;
        int consecutiveErrors = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // The source device is opened read-only: the backup path never writes to it.
        using (var device = SourceStreamFactory(request.SourcePath))
        using (var image = new FileStream(
                   imagePath,
                   isVhdx ? FileMode.Open : FileMode.Create,
                   FileAccess.ReadWrite,
                   FileShare.Read,
                   BlockSize,
                   FileOptions.SequentialScan))
        {
            while (bytesRead < totalSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int toRead = (int)Math.Min(BlockSize, totalSize - bytesRead);
                int readNow = 0;
                bool readable = true;

                try
                {
                    readNow = await device.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var diagnosis = DiskFailureClassifier.Classify(ex, request.SourceIsUsb);
                    if (diagnosis.Kind is DiskFailureKind.DeviceDisappeared or DiskFailureKind.DeviceNotReady
                        or DiskFailureKind.AccessDenied or DiskFailureKind.DeviceBusy
                        or DiskFailureKind.UsbBridgeCommunication)
                    {
                        // Never fabricate zero-filled "readable" data after the device or its
                        // USB bridge vanished; abort immediately and keep the diagnosis.
                        throw new IOException(
                            $"Záloha přerušena ({diagnosis.Kind}): {ex.Message}", ex);
                    }
                    readable = false;
                }

                if (!readable || readNow == 0)
                {
                    Array.Clear(buffer, 0, toRead);
                    readNow = toRead;
                    unreadableBytes += toRead;
                    consecutiveErrors++;

                    if (consecutiveErrors == 1 && progress is not null)
                    {
                        progress.AddLog(_localize("Tui.Backup.Log.Unreadable", TuiFormats.DecimalSize(bytesRead)));
                    }

                    if (consecutiveErrors >= MaxConsecutiveUnreadableBlocks)
                    {
                        throw new IOException(
                            $"Příliš mnoho nečitelných bloků za sebou ({consecutiveErrors}) — disk je pravděpodobně vážně poškozen. Záloha přerušena.");
                    }
                }
                else
                {
                    consecutiveErrors = 0;
                }

                image.Position = dataStartOffset + bytesRead;
                await image.WriteAsync(buffer.AsMemory(0, readNow), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, readNow);

                bytesRead += readNow;
                Report(progress, bytesRead, totalSize, startedUtc, "Tui.Backup.Metric.Blocks", bytesRead / BlockSize, totalSize / BlockSize, unreadableBytes);
            }

            await image.FlushAsync(cancellationToken).ConfigureAwait(false);
            // Ensure the backup payload is durable on the target volume before verification.
            image.Flush(flushToDisk: true);
        }

        if (isVhdx)
        {
            TuiVhdxImageUtility.ValidateFixedImageLength(imagePath, totalSize);
        }

        string sha256 = Convert.ToHexString(hash.GetHashAndReset());

        if (progress is not null)
        {
            progress.Phase = _localize("Tui.Backup.Phase.Verifying");
            progress.Detail = imagePath;
        }

        bool verified = await VerifyImageAsync(imagePath, dataStartOffset, totalSize, sha256, cancellationToken).ConfigureAwait(false);
        if (progress is not null)
        {
            progress.AddLog(verified ? _localize("Tui.Backup.Log.Verified") : _localize("Tui.Backup.Log.VerifyMismatch"));
        }

        var manifest = new TuiBackupManifest
        {
            SourceDrive = request.SourcePath,
            SourceModel = request.SourceModel,
            BackupDate = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
            Mode = isVhdx ? "VhdxImage" : "RawImage",
            ImageFormat = isVhdx ? "VHDx Fixed (mountable)" : "Raw mountable IMG",
            MountableImage = imagePath,
            TotalBytes = bytesRead,
            BlockSize = BlockSize,
            UnreadableBytes = unreadableBytes,
            Parts = 1,
            PartFiles = new List<string> { Path.GetFileName(imagePath) },
            Sha256 = sha256,
            DataStartOffset = dataStartOffset,
            VirtualDiskBytes = totalSize,
            Note = isVhdx
                ? "Fixed VHDx obraz disku. Připojení: qemu-nbd -c /dev/nbd0 disk_image.vhdx"
                : "Soubor disk_image.img je byte-for-byte obraz disku.",
        };

        string manifestPath = Path.Combine(backupRoot, "backup_manifest.json");
        manifest.Write(manifestPath);

        if (progress is not null)
        {
            progress.Percent = 100;
            progress.Phase = _localize("Tui.Backup.Phase.Done");
            progress.Detail = imagePath;
            progress.AddLog(_localize("Tui.Backup.Log.Done", TuiFormats.DecimalSize(bytesRead)));
            progress.UpdateFromElapsed(startedUtc);
        }

        return new TuiBackupResult
        {
            BackupRoot = backupRoot,
            ManifestPath = manifestPath,
            ImagePath = imagePath,
            TotalBytes = bytesRead,
            UnreadableBytes = unreadableBytes,
            Parts = 1,
            Mode = isVhdx ? TuiBackupMode.VhdxImage : TuiBackupMode.RawImage,
            Mountable = true,
            Sha256 = sha256,
            Verified = verified,
        };
    }

    private async Task<TuiBackupResult> RunFileLevelAsync(
        TuiBackupRequest request,
        TuiProgress? progress,
        CancellationToken cancellationToken)
    {
        string sourceDirectory = request.SourceDirectory ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            throw new DirectoryNotFoundException("Zdrojová složka pro souborovou zálohu nebyla nalezena: " + sourceDirectory);
        }

        string backupRoot = Path.Combine(
            request.TargetRoot,
            BackupFolderPrefix(TuiBackupMode.FileLevel) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(backupRoot);

        var files = Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories);
        long totalBytes = request.EstimatedBytes > 0
            ? request.EstimatedBytes
            : files.Sum(file => new FileInfo(file).Length);

        EnsureSpace(request.TargetRoot, totalBytes);

        if (progress is not null)
        {
            progress.Phase = _localize("Tui.Backup.Phase.Files");
            progress.Detail = sourceDirectory;
        }

        var startedUtc = DateTime.UtcNow;
        var buffer = new byte[BlockSize];
        long copied = 0;

        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relative = Path.GetRelativePath(sourceDirectory, file);
            string destination = Path.Combine(backupRoot, relative);
            string? directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize, FileOptions.SequentialScan);
            using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, BlockSize, FileOptions.SequentialScan);

            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copied += read;
                Report(progress, copied, totalBytes, startedUtc, "Tui.Backup.Metric.Files", copied / BlockSize, totalBytes / BlockSize);
            }
        }

        string manifestPath = Path.Combine(backupRoot, "backup_manifest.json");
        var manifest = new TuiBackupManifest
        {
            SourceDrive = request.SourcePath,
            SourceModel = request.SourceModel,
            BackupDate = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
            Mode = "FileLevel",
            ImageFormat = "File level copy",
            MountableImage = null,
            TotalBytes = copied,
            BlockSize = BlockSize,
            UnreadableBytes = 0,
            Parts = 1,
            PartFiles = new List<string>(),
            Folders = new List<string> { sourceDirectory },
            Files = files.Select(file => Path.GetRelativePath(sourceDirectory, file)).ToList(),
            Sha256 = null,
            Note = "Souborová záloha složky " + sourceDirectory,
        };
        manifest.Write(manifestPath);

        if (progress is not null)
        {
            progress.Percent = 100;
            progress.Phase = _localize("Tui.Backup.Phase.Done");
            progress.Detail = backupRoot;
            progress.AddLog(_localize("Tui.Backup.Log.Done", TuiFormats.DecimalSize(copied)));
            progress.UpdateFromElapsed(startedUtc);
        }

        return new TuiBackupResult
        {
            BackupRoot = backupRoot,
            ManifestPath = manifestPath,
            ImagePath = null,
            TotalBytes = copied,
            UnreadableBytes = 0,
            Parts = 1,
            Mode = TuiBackupMode.FileLevel,
            Mountable = false,
            Sha256 = null,
            Verified = true,
        };
    }

    private static async Task<bool> VerifyImageAsync(
        string imagePath,
        long dataStartOffset,
        long totalBytes,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[BlockSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize, FileOptions.SequentialScan);
            if (dataStartOffset > 0)
            {
                stream.Position = dataStartOffset;
            }

            long remaining = totalBytes;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(BlockSize, remaining);
                int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }

                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        string actual = Convert.ToHexString(hash.GetHashAndReset());
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    private void Report(
        TuiProgress? progress,
        long processedBytes,
        long totalBytes,
        DateTime startedUtc,
        string blockLabelKey,
        long blocksDone,
        long blocksTotal,
        long unreadableBytes = 0)
    {
        if (progress is null)
        {
            return;
        }

        double percent = totalBytes > 0 ? processedBytes * 100d / totalBytes : 0;
        var elapsed = DateTime.UtcNow - startedUtc;
        double megabytesPerSecond = elapsed.TotalSeconds > 0.2
            ? processedBytes / (1024d * 1024d) / elapsed.TotalSeconds
            : double.NaN;

        progress.Percent = percent;
        progress.SpeedText = TuiFormats.Speed(megabytesPerSecond);
        progress.Detail = TuiFormats.DecimalSize(processedBytes) + " / " + TuiFormats.DecimalSize(totalBytes);
        progress.SetMetric(_localize(blockLabelKey), $"{blocksDone} / {Math.Max(blocksTotal, 1)}");
        if (unreadableBytes > 0)
        {
            progress.Errors = (int)Math.Min(int.MaxValue, unreadableBytes / BlockSize + 1);
        }

        progress.UpdateFromElapsed(startedUtc);
    }
}