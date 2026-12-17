using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

// CA1068: expectedTarget follows the existing CancellationToken parameter for source compatibility.
#pragma warning disable CA1068

internal sealed record CommandExecutionResult(int ExitCode, string StandardOutput, string StandardError);

internal delegate Task<CommandExecutionResult> SanitizationCommandRunnerAsync(
    string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

/// <summary>
/// Linux implementation of disk sanitization service.
/// Uses direct I/O to /dev/sdX devices for secure disk wiping.
/// WARNING: This destroys ALL data on the disk!
/// </summary>
public class LinuxDiskSanitizationService : IDiskSanitizationService
{
    private readonly ILogger<LinuxDiskSanitizationService>? _logger;
    private readonly Func<string, string?> _readTextFile;
    private readonly SanitizationCommandRunnerAsync _runCommand;
    private readonly ISmartaProvider? _smartaProvider;
    private readonly IDiskDetectionService? _diskDetection;
    private const int BUFFER_SIZE = 64 * 1024 * 1024; // 64 MB buffer
    private const int SECTOR_SIZE = 4096; // 4 KB sector alignment for direct I/O

    // Linux direct I/O syscall constants and P/Invoke (bypasses page cache for ~10% perf gain)
    private const int O_RDWR = 0x02;
    private const int O_DIRECT = 0x4000;
    private const int O_SYNC_LINUX = 0x101000;
    private const int O_CLOEXEC = 0x80000;
    private const int O_EXCL_LINUX = 0x80;
    private const int ALIGN_SIZE = 4096;

    private static readonly Regex WholeDiskDeviceRegex = new(
        @"^/dev/(?:sd[a-z]+|hd[a-z]+|vd[a-z]+|xvd[a-z]+|nvme\d+n\d+|mmcblk\d+|dasd[a-z]+)$",
        RegexOptions.CultureInvariant);

    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi, BestFitMapping = false)]
    private static extern int open(string pathname, int flags, int mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern unsafe nint pwrite(int fd, byte* buf, nint count, long offset);

    [DllImport("libc", SetLastError = true)]
    private static extern unsafe nint pread(int fd, byte* buf, nint count, long offset);

    public LinuxDiskSanitizationService(
        ILogger<LinuxDiskSanitizationService>? logger = null,
        ISmartaProvider? smartaProvider = null,
        IDiskDetectionService? diskDetection = null)
        : this(logger, DefaultReadTextFile, DefaultRunCommandAsync, smartaProvider, diskDetection)
    {
    }

    internal LinuxDiskSanitizationService(
        ILogger<LinuxDiskSanitizationService>? logger,
        Func<string, string?> readTextFile,
        SanitizationCommandRunnerAsync runCommand,
        ISmartaProvider? smartaProvider = null,
        IDiskDetectionService? diskDetection = null)
    {
        _logger = logger;
        _readTextFile = readTextFile ?? throw new ArgumentNullException(nameof(readTextFile));
        _runCommand = runCommand ?? throw new ArgumentNullException(nameof(runCommand));
        _smartaProvider = smartaProvider;
        _diskDetection = diskDetection;
    }

    internal static int GetDirectOpenFlags() => O_RDWR | O_DIRECT | O_SYNC_LINUX | O_EXCL_LINUX | O_CLOEXEC;

    public Task<SanitizationResult> SanitizeDiskAsync(
        string devicePath,
        long diskSize,
        bool createPartition = true,
        bool format = true,
        string volumeLabel = "Sanitized",
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        SanitizationTargetIdentity? expectedTarget = null)
        => SanitizeDiskCoreAsync(devicePath, diskSize, createPartition, format, volumeLabel,
            null, progress, cancellationToken, expectedTarget);

    public Task<SanitizationResult> SanitizeDiskPacedAsync(
        string devicePath,
        long diskSize,
        bool createPartition,
        bool format,
        string volumeLabel,
        SanitizationWritePacing pacing,
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        SanitizationTargetIdentity? expectedTarget = null)
    {
        ArgumentNullException.ThrowIfNull(pacing);
        _ = new SanitizationWritePacingController(pacing); // fail before any destructive I/O
        return SanitizeDiskCoreAsync(devicePath, diskSize, createPartition, format, volumeLabel,
            pacing, progress, cancellationToken, expectedTarget);
    }

    private async Task<SanitizationResult> SanitizeDiskCoreAsync(
        string devicePath,
        long diskSize,
        bool createPartition,
        bool format,
        string volumeLabel,
        SanitizationWritePacing? pacing,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken,
        SanitizationTargetIdentity? expectedTarget)
    {
        var result = new SanitizationResult();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            // Normalize device path - ensure it's in /dev/sdX or /dev/nvme format
            var normalizedPath = NormalizeDevicePath(devicePath);

            var targetError = await VerifyExpectedTargetAsync(normalizedPath, diskSize, expectedTarget, cancellationToken);
            if (targetError != null)
            {
                result.ErrorMessage = targetError;
                return result;
            }
            
            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Starting disk sanitization for {DevicePath}", normalizedPath);
            }

            // Verify we have root privileges
            if (!await VerifyRootPrivilegesAsync())
            {
                result.ErrorMessage = "Sanitizace vyžaduje root práva. Spusťte aplikaci s sudo.";
                return result;
            }

            // Verify device exists
            if (!File.Exists(normalizedPath))
            {
                result.ErrorMessage = $"Zařízení neexistuje: {normalizedPath}";
                return result;
            }

            // Phase 1: Unmount all partitions on the device
            progress?.Report(new SanitizationProgress
            {
                Phase = "Odpojování oddílů",
                ProgressPercent = 0
            });

            await UnmountAllPartitionsAsync(normalizedPath, cancellationToken);

            // Re-verify after unmount: the device may have disappeared, been renamed or
            // been replaced during the unmount step. Never continue on stale identity.
            targetError = await VerifyExpectedTargetAsync(normalizedPath, diskSize, expectedTarget, cancellationToken);
            if (targetError != null)
            {
                result.ErrorMessage = targetError;
                return result;
            }

            // Phase 2: Write zeros
            progress?.Report(new SanitizationProgress
            {
                PhaseKind = SanitizationProgressPhase.Write,
                Phase = "Write zeros",
                ProgressPercent = 0,
                TotalBytes = diskSize
            });

            var writeResult = await WriteZerosAsync(normalizedPath, diskSize, pacing, progress, cancellationToken);
            result.ErrorDetails.AddRange(writeResult.ErrorDetails);
            if (!writeResult.Success)
            {
                result.ErrorMessage = writeResult.ErrorMessage;
                return result;
            }

            result.BytesWritten = writeResult.BytesWritten;
            result.WriteSpeedMBps = writeResult.SpeedMBps;
            result.SustainedWriteDropCount = writeResult.DropDetector.HasMeasurements ? writeResult.DropDetector.Count : null;
            result.WriteDuration = writeResult.Duration;
            result.WritePausedDuration = writeResult.PauseDuration;
            result.WritePauseCount = writeResult.PauseCount;
            result.ErrorsDetected += writeResult.Errors;

            // Phase 3: Read and verify
            progress?.Report(new SanitizationProgress
            {
                PhaseKind = SanitizationProgressPhase.ReadVerify,
                Phase = "Read and verify",
                ProgressPercent = 0,
                TotalBytes = diskSize
            });

            var readResult = await ReadAndVerifyAsync(normalizedPath, diskSize, progress, cancellationToken);
            result.ErrorDetails.AddRange(readResult.ErrorDetails);
            if (!readResult.Success)
            {
                result.ErrorMessage = readResult.ErrorMessage;
                return result;
            }

            result.BytesRead = readResult.BytesRead;
            result.ReadSpeedMBps = readResult.SpeedMBps;
            result.SustainedReadDropCount = readResult.DropDetector.HasMeasurements ? readResult.DropDetector.Count : null;
            result.ReadDuration = readResult.Duration;
            result.ErrorsDetected += readResult.Errors;

            // Phase 4: Create GPT partition
            if (createPartition)
            {
                targetError = await VerifyExpectedTargetAsync(normalizedPath, diskSize, expectedTarget, cancellationToken);
                if (targetError != null)
                {
                    result.ErrorMessage = targetError;
                    return result;
                }

                progress?.Report(new SanitizationProgress
                {
                    Phase = "Creating GPT partition",
                    ProgressPercent = 0
                });

                var partitionResult = await CreateGptPartitionAsync(normalizedPath, cancellationToken);
                if (!partitionResult.Success)
                {
                    result.ErrorMessage = partitionResult.ErrorMessage;
                    return result;
                }
                result.PartitionCreated = true;
            }

            // Phase 5: Format (ext4 on Linux)
            if (format && createPartition)
            {
                progress?.Report(new SanitizationProgress
                {
                    Phase = "Formátování ext4",
                    ProgressPercent = 0
                });

                var formatResult = await FormatExt4Async(normalizedPath, volumeLabel, cancellationToken);
                if (!formatResult.Success)
                {
                    result.ErrorMessage = formatResult.ErrorMessage;
                    return result;
                }
                result.Formatted = true;
                result.FileSystem = "ext4";
                result.VolumeLabel = volumeLabel;
            }

            result.Success = true;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Disk sanitization completed successfully for {DevicePath}. Duration: {Duration}",
                    normalizedPath, result.Duration);
            }
        }
        catch (OperationCanceledException)
        {
            result.ErrorMessage = "Operace zrušena uživatelem";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error during disk sanitization for {DevicePath}", devicePath);
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    /// <summary>
    /// Verifies fresh OS/SMART identity of the device against the user-confirmed target.
    /// Called before any destructive phase and again after unmount; never guesses a renamed
    /// device path or accepts missing/cached/mismatched identity evidence.
    /// </summary>
    internal async Task<string?> VerifyExpectedTargetAsync(
        string normalizedPath,
        long diskSize,
        SanitizationTargetIdentity? expectedTarget,
        CancellationToken cancellationToken,
        bool checkCapacity = true)
    {
        if (expectedTarget == null)
        {
            return "Nelze ověřit čerstvou identitu cíle: chybí potvrzená identita disku; sanitizace odmítnuta.";
        }

        if (expectedTarget.Capacity <= 0 || (checkCapacity && diskSize != expectedTarget.Capacity))
        {
            return $"Velikost cíle ({diskSize}) neodpovídá potvrzené kapacitě ({expectedTarget.Capacity}); sanitizace odmítnuta.";
        }

        if (!string.Equals(expectedTarget.Path, normalizedPath, StringComparison.Ordinal))
        {
            return $"Cesta zařízení ({normalizedPath}) neodpovídá potvrzenému cíli ({expectedTarget.Path}); zařízení bylo přejmenováno nebo změněno, vyberte disk znovu a spusťte test.";
        }

        if (expectedTarget.UseEliminationIdentity)
        {
            if (expectedTarget.SerialFromSmart)
            {
                return "Vylučovací identifikace odmítnuta: cíl je vázán na SMART sériové číslo.";
            }

            if (_diskDetection == null)
            {
                return "Vylučovací identifikace cíle není dostupná (chybí služba detekce disků); sanitizace odmítnuta.";
            }

            try
            {
                var drives = await _diskDetection.GetDrivesAsync(cancellationToken);
                return UnidentifiedTargetElimination.Validate(
                    normalizedPath, expectedTarget.Capacity, expectedTarget.Serial, drives);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return $"Nelze čerstvě ověřit vylučovací identitu cíle: {PowerSessionGuard.Describe(ex)}; sanitizace odmítnuta.";
            }
        }

        var expectedSerial = NormalizeIdentitySerial(expectedTarget.Serial);
        if (expectedSerial.Length == 0)
        {
            return "Potvrzený cíl nemá spolehlivé sériové číslo; sanitizace odmítnuta.";
        }

        string? freshSerial;
        long freshCapacity;
        if (expectedTarget.SerialFromSmart)
        {
            if (_smartaProvider == null)
            {
                return "Nelze ověřit čerstvou SMART identitu cíle: poskytovatel SMART není dostupný; sanitizace odmítnuta.";
            }

            SmartaData? fresh;
            try
            {
                fresh = await _smartaProvider.GetFreshSmartaDataAsync(normalizedPath, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return $"Nelze načíst čerstvá SMART data cíle: {ex.Message}; sanitizace odmítnuta.";
            }

            if (fresh == null || fresh.IsFromCache || fresh.IsDiagnosticInvalid)
            {
                return "Čerstvá SMART identita cíle není dostupná (data chybí, jsou z cache nebo nevalidní); sanitizace odmítnuta.";
            }

            freshSerial = fresh.SerialNumber;
            freshCapacity = fresh.TotalSize ?? 0;
        }
        else
        {
            var serialResult = await _runCommand("lsblk", new[] { "-dno", "SERIAL", normalizedPath }, cancellationToken);
            if (serialResult.ExitCode != 0 || string.IsNullOrWhiteSpace(serialResult.StandardOutput))
            {
                return $"Nelze načíst čerstvý OS serial zařízení {normalizedPath}; sanitizace odmítnuta.";
            }

            freshSerial = serialResult.StandardOutput.Trim();
            var sizeResult = await _runCommand("lsblk", new[] { "-dno", "SIZE", "--bytes", normalizedPath }, cancellationToken);
            if (sizeResult.ExitCode != 0 ||
                !long.TryParse(sizeResult.StandardOutput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out freshCapacity))
            {
                return $"Nelze načíst čerstvou velikost zařízení {normalizedPath}; sanitizace odmítnuta.";
            }
        }

        if (freshCapacity != expectedTarget.Capacity)
        {
            return $"Čerstvá velikost zařízení ({freshCapacity}) neodpovídá potvrzené kapacitě ({expectedTarget.Capacity}); sanitizace odmítnuta.";
        }

        if (!string.Equals(NormalizeIdentitySerial(freshSerial), expectedSerial, StringComparison.Ordinal))
        {
            return "Čerstvá identita zařízení se změnila (sériové číslo neodpovídá potvrzenému cíli); sanitizace odmítnuta.";
        }

        return null;
    }

    private static string NormalizeIdentitySerial(string? serialNumber)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(serialNumber.Length);
        foreach (var ch in serialNumber.Trim())
        {
            if (!char.IsWhiteSpace(ch) && ch != '-' && ch != '_')
            {
                builder.Append(char.ToUpperInvariant(ch));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Accepts only an explicit whole-disk /dev path. Never converts Windows paths, partition
    /// names or arbitrary numbers into a guessed Linux block device.
    /// </summary>
    internal static string NormalizeDevicePath(string? devicePath)
    {
        if (string.IsNullOrEmpty(devicePath) || devicePath.Length == 0)
        {
            throw new ArgumentException("Linux device path is required (for example /dev/sda or /dev/nvme0n1).", nameof(devicePath));
        }

        if (!WholeDiskDeviceRegex.IsMatch(devicePath))
        {
            throw new ArgumentException(
                $"Refusing ambiguous or unsupported Linux whole-disk device path '{devicePath}'. Expected /dev/sdX, /dev/nvmeXnY, /dev/vdX, /dev/hdX, /dev/mmcblkN or /dev/dasdX.",
                nameof(devicePath));
        }

        return devicePath;
    }

    private async Task<bool> VerifyRootPrivilegesAsync()
    {
        try
        {
            // Check if running as root (UID 0)
            var psi = new ProcessStartInfo
            {
                FileName = "id",
                Arguments = "-u",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null) return false;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            return output.Trim() == "0";
        }
        catch
        {
            return false;
        }
    }

    internal async Task UnmountAllPartitionsAsync(string devicePath, CancellationToken cancellationToken)
    {
        var mountInfo = _readTextFile("/proc/self/mountinfo");
        if (string.IsNullOrWhiteSpace(mountInfo))
        {
            throw new InvalidOperationException(
                $"Nelze ověřit připojení zařízení {devicePath}: /proc/self/mountinfo není dostupné.");
        }

        foreach (var mountPoint in LinuxMountInfo.ParseMountedTargets(mountInfo, devicePath))
        {
            var result = await _runCommand("umount", new[] { mountPoint }, cancellationToken);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Nelze odpojit {mountPoint} ({devicePath}): {result.StandardError.Trim()}");
            }
        }

        var swaps = _readTextFile("/proc/swaps");
        if (string.IsNullOrWhiteSpace(swaps))
        {
            throw new InvalidOperationException(
                $"Nelze ověřit swap zařízení {devicePath}: /proc/swaps není dostupné.");
        }

        foreach (var swapDevice in LinuxMountInfo.ParseActiveSwaps(swaps, devicePath))
        {
            var result = await _runCommand("swapoff", new[] { swapDevice }, cancellationToken);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Nelze vypnout swap {swapDevice} ({devicePath}): {result.StandardError.Trim()}");
            }
        }

        // Re-check after unmount: if any target remains mounted, fail closed instead of writing.
        var after = _readTextFile("/proc/self/mountinfo");
        if (string.IsNullOrWhiteSpace(after))
        {
            throw new InvalidOperationException(
                $"Nelze ověřit odpojení zařízení {devicePath}: /proc/self/mountinfo není dostupné.");
        }

        var remaining = LinuxMountInfo.ParseMountedTargets(after, devicePath);
        if (remaining.Count > 0)
        {
            throw new InvalidOperationException(
                $"Zařízení {devicePath} zůstává připojeno ({string.Join(", ", remaining)}); sanitizace odmítnuta.");
        }
    }

    internal async Task EnsureDeviceNotMountedAsync(string devicePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var mountInfo = _readTextFile("/proc/self/mountinfo");
        if (string.IsNullOrWhiteSpace(mountInfo))
        {
            throw new IOException($"Nelze ověřit připojení zařízení {devicePath}: /proc/self/mountinfo není dostupné.");
        }

        var mounted = LinuxMountInfo.ParseMountedTargets(mountInfo, devicePath);
        if (mounted.Count > 0)
        {
            throw new IOException(
                $"Zařízení {devicePath} je připojeno ({string.Join(", ", mounted)}); zápis odmítnut.");
        }

        var swaps = _readTextFile("/proc/swaps");
        if (string.IsNullOrWhiteSpace(swaps))
        {
            throw new IOException($"Nelze ověřit swap zařízení {devicePath}: /proc/swaps není dostupné.");
        }

        var activeSwaps = LinuxMountInfo.ParseActiveSwaps(swaps, devicePath);
        if (activeSwaps.Count > 0)
        {
            throw new IOException(
                $"Zařízení {devicePath} je aktivní swap ({string.Join(", ", activeSwaps)}); zápis odmítnut.");
        }
    }

    private static string? DefaultReadTextFile(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<CommandExecutionResult> DefaultRunCommandAsync(
        string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
            {
                psi.ArgumentList.Add(argument);
            }

            using var process = Process.Start(psi);
            if (process == null)
            {
                return new CommandExecutionResult(-1, string.Empty, $"Nelze spustit {fileName}.");
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return new CommandExecutionResult(process.ExitCode, await outputTask, await errorTask);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CommandExecutionResult(-1, string.Empty, ex.Message);
        }
    }

    private async Task<SanitizationPhaseResult> WriteZerosAsync(
        string devicePath,
        long diskSize,
        SanitizationWritePacing? pacing,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Try O_DIRECT | O_SYNC first to bypass Linux page cache overhead (~10% perf gain).
        // Falls back to FileStream write-through if O_DIRECT is not supported.
        try
        {
            return await WriteZerosDirectAsync(devicePath, diskSize, pacing, progress, cancellationToken);
        }
        catch (DirectIoUnsupportedException ex)
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
            {
                _logger.LogWarning(ex, "O_DIRECT write failed, falling back to FileStream write-through for {DevicePath}", devicePath);
            }
            return await WriteZerosFileStreamAsync(devicePath, diskSize, pacing, progress, cancellationToken);
        }
    }

    /// <summary>
    /// Writes zeros using SafeFileHandle + RandomAccess (direct I/O, no .NET buffering),
    /// matching the Windows methodology of write-through raw disk access.
    /// </summary>

    private async Task<SanitizationPhaseResult> WriteZerosDirectAsync(
        string devicePath,
        long diskSize,
        SanitizationWritePacing? pacing,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();
        var stopwatch = Stopwatch.StartNew();
        var writePacing = new SanitizationWritePacingController(pacing);
        long bytesWritten = 0;
        double smoothedSpeed = 0;
        int fd = -1;
        IntPtr alignedBuffer = IntPtr.Zero;

        try
        {
            if (OperatingSystem.IsLinux())
            {
                await EnsureDeviceNotMountedAsync(devicePath, cancellationToken);
            }

            // O_DIRECT requires sector-aligned buffers — use NativeMemory for alignment
            unsafe
            {
                alignedBuffer = (IntPtr)NativeMemory.AlignedAlloc((nuint)BUFFER_SIZE, (nuint)ALIGN_SIZE);
                if (alignedBuffer == IntPtr.Zero)
                {
                    result.ErrorMessage = "Failed to allocate aligned buffer for direct I/O.";
                    return result;
                }
                // Zero the buffer once — all writes use the same zero-filled memory
                new Span<byte>((void*)alignedBuffer, BUFFER_SIZE).Clear();
                fd = open(devicePath, GetDirectOpenFlags(), 0);
                if (fd < 0)
                {
                    var err = Marshal.GetLastPInvokeError();
                    var message = $"Failed to open {devicePath} with O_DIRECT (errno={err}).";
                    if (CanFallbackFromDirectOpenError(err))
                        throw new DirectIoUnsupportedException(message);
                    throw new IOException(message);
                }
            }

            while (bytesWritten < diskSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytesToWrite = writePacing.NextWriteLength(BUFFER_SIZE, bytesWritten, diskSize);

                var chunk = await IoStallMonitor.ExecuteAsync(
                    async ct =>
                    {
                        return await Task.Run(() =>
                        {
                            unsafe
                            {
                                var written = pwrite(fd, (byte*)alignedBuffer, bytesToWrite, bytesWritten);
                                if (written < 0)
                                {
                                    var err = Marshal.GetLastPInvokeError();
                                    throw new IOException($"pwrite failed at offset {bytesWritten} (errno={err})");
                                }
                                return (int)written;
                            }
                        }, ct);
                    },
                    (operationElapsed, stallDuration) => CreateStalledProgress(
                        SanitizationProgressPhase.Write,
                        "Write zeros (O_DIRECT)",
                        bytesWritten,
                        diskSize,
                        result.Errors,
                        stopwatch.Elapsed,
                        operationElapsed,
                        stallDuration),
                    progress,
                    _logger,
                    "Write",
                    bytesWritten,
                    cancellationToken, drainOnCancellation: true);

                if (chunk.Value != bytesToWrite)
                    throw new IOException($"Short direct write at offset {bytesWritten}: {chunk.Value} of {bytesToWrite} bytes.");
                bytesWritten += chunk.Value;

                if (result.Errors >= 10)
                {
                    result.Success = false;
                    result.ErrorMessage = "Test byl ukončen: nalezeno 10 nebo více chyb. Disk je pravděpodobně vadný.";
                    return result;
                }

                var chunkSeconds = chunk.OperationElapsed.TotalSeconds;
                var rawSpeed = chunkSeconds > 0
                    ? bytesToWrite / (1024.0 * 1024.0) / chunkSeconds
                    : 0;
                result.DropDetector.Observe(rawSpeed, chunk.OperationElapsed);
                smoothedSpeed = smoothedSpeed <= 0 ? rawSpeed : (smoothedSpeed * 0.7) + (rawSpeed * 0.3);

                var elapsed = writePacing.ActiveElapsed(stopwatch.Elapsed).TotalSeconds;
                var averageSpeed = elapsed > 0 ? bytesWritten / (1024.0 * 1024.0) / elapsed : 0;
                var remaining = diskSize - bytesWritten;
                var eta = averageSpeed > 0 ? TimeSpan.FromSeconds(remaining / (1024.0 * 1024.0) / averageSpeed) : (TimeSpan?)null;

                progress?.Report(new SanitizationProgress
                {
                    PhaseKind = SanitizationProgressPhase.Write,
                    Phase = "Write zeros",
                    ProgressPercent = (double)bytesWritten / diskSize * 100,
                    BytesProcessed = bytesWritten,
                    TotalBytes = diskSize,
                    CurrentSpeedMBps = smoothedSpeed,
                    Errors = result.Errors,
                    EstimatedTimeRemaining = eta,
                    RawOperationSpeedMBps = rawSpeed,
                    EffectiveSpeedMBps = averageSpeed,
                    CurrentOperationElapsed = chunk.OperationElapsed,
                    StallDuration = chunk.WasStalled ? chunk.StallDuration : null,
                    IsStalled = false,
                    IsWaitingForDevice = false,
                    StatusDetail = chunk.WasStalled ? $"Device responded after stall ({chunk.StallDuration:g})." : null
                });

                await writePacing.PauseIfDueAsync(bytesWritten, diskSize, progress, cancellationToken);
            }

            result.Success = true;
            result.BytesWritten = bytesWritten;
            result.Duration = writePacing.ActiveElapsed(stopwatch.Elapsed);
            result.PauseDuration = writePacing.TotalPaused;
            result.PauseCount = writePacing.PauseCount;
            result.SpeedMBps = result.Duration.TotalSeconds > 0
                ? bytesWritten / (1024.0 * 1024.0) / result.Duration.TotalSeconds
                : 0;
        }
        finally
        {
            if (fd >= 0) _ = close(fd);
            if (alignedBuffer != IntPtr.Zero)
            {
                unsafe { NativeMemory.AlignedFree((void*)alignedBuffer); }
            }
        }
        return result;
    }

    private async Task<SanitizationPhaseResult> WriteZerosFileStreamAsync(
        string devicePath,
        long diskSize,
        SanitizationWritePacing? pacing,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();
        var stopwatch = Stopwatch.StartNew();
        var writePacing = new SanitizationWritePacingController(pacing);
        var buffer = new byte[BUFFER_SIZE];
        long bytesWritten = 0;
        double smoothedSpeed = 0;

        try
        {
            using (var fileHandle = await OpenDeviceHandleAsync(
                devicePath,
                FileMode.Open,
                // Windows opens the raw disk as read/write for both phases. Some Linux
                // block drivers also behave differently for a write-only descriptor.
                FileAccess.ReadWrite,
                FileShare.None,
                FileOptions.WriteThrough | FileOptions.SequentialScan,
                cancellationToken))
            {
                while (bytesWritten < diskSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var bytesToWrite = writePacing.NextWriteLength(BUFFER_SIZE, bytesWritten, diskSize);
                    var chunk = await IoStallMonitor.ExecuteAsync(
                        async ct =>
                        {
                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesToWrite), bytesWritten, ct);
                            return bytesToWrite;
                        },
                        (operationElapsed, stallDuration) => CreateStalledProgress(
                            SanitizationProgressPhase.Write,
                            "Write zeros",
                            bytesWritten,
                            diskSize,
                            result.Errors,
                            stopwatch.Elapsed,
                            operationElapsed,
                            stallDuration),
                        progress,
                        _logger,
                        "Write",
                        bytesWritten,
                        cancellationToken, drainOnCancellation: true);

                    bytesWritten += bytesToWrite;
                    // Uses FileOptions.WriteThrough for write-through semantics.
                    // No explicit flush needed — RandomAccess.WriteAsync with WriteThrough
                    // guarantees data reaches the device before returning.

                    if (result.Errors >= 10)
                    {
                        result.Success = false;
                        result.ErrorMessage = "Test byl ukončen: nalezeno 10 nebo více chyb. Disk je pravděpodobně vadný.";
                        return result;
                    }

                    var chunkSeconds = chunk.OperationElapsed.TotalSeconds;
                    var rawSpeed = chunkSeconds > 0
                        ? bytesToWrite / (1024.0 * 1024.0) / chunkSeconds
                        : 0;
                    result.DropDetector.Observe(rawSpeed, chunk.OperationElapsed);
                    smoothedSpeed = smoothedSpeed <= 0 ? rawSpeed : (smoothedSpeed * 0.7) + (rawSpeed * 0.3);

                    var elapsed = writePacing.ActiveElapsed(stopwatch.Elapsed).TotalSeconds;
                    var averageSpeed = elapsed > 0 ? bytesWritten / (1024.0 * 1024.0) / elapsed : 0;
                    var remaining = diskSize - bytesWritten;
                    var eta = averageSpeed > 0 ? TimeSpan.FromSeconds(remaining / (1024.0 * 1024.0) / averageSpeed) : (TimeSpan?)null;

                    progress?.Report(new SanitizationProgress
                    {
                        PhaseKind = SanitizationProgressPhase.Write,
                        Phase = "Write zeros",
                        ProgressPercent = (double)bytesWritten / diskSize * 100,
                        BytesProcessed = bytesWritten,
                        TotalBytes = diskSize,
                        CurrentSpeedMBps = smoothedSpeed,
                        Errors = result.Errors,
                        EstimatedTimeRemaining = eta,
                        RawOperationSpeedMBps = rawSpeed,
                        EffectiveSpeedMBps = averageSpeed,
                        CurrentOperationElapsed = chunk.OperationElapsed,
                        StallDuration = chunk.WasStalled ? chunk.StallDuration : null,
                        IsStalled = false,
                        IsWaitingForDevice = false,
                        StatusDetail = chunk.WasStalled ? $"Device responded after stall ({chunk.StallDuration:g})." : null
                    });

                    await writePacing.PauseIfDueAsync(bytesWritten, diskSize, progress, cancellationToken);
                }
            }

            result.Success = true;
            result.BytesWritten = bytesWritten;
            result.Duration = writePacing.ActiveElapsed(stopwatch.Elapsed);
            result.PauseDuration = writePacing.TotalPaused;
            result.PauseCount = writePacing.PauseCount;
            result.SpeedMBps = result.Duration.TotalSeconds > 0
                ? bytesWritten / (1024.0 * 1024.0) / result.Duration.TotalSeconds
                : 0;
        }
        catch (Exception ex)
        {
            var deviceDisappeared = IsDeviceDisappearedError(ex);
            result.ErrorMessage = deviceDisappeared ? "Device disappeared during write" : ex.Message;
            result.ErrorDetails.Add(new SanitizationErrorDetail
            {
                Phase = "Write",
                ErrorCode = deviceDisappeared ? "DEVICE_DISAPPEARED" : ex.HResult.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
                Message = result.ErrorMessage,
                Details = ex.GetType().Name,
                OffsetBytes = bytesWritten
            });
            _logger?.LogError(ex, "Error writing zeros to {DevicePath}", devicePath);
        }

        return result;
    }

    private async Task<SanitizationPhaseResult> ReadAndVerifyAsync(
        string devicePath,
        long diskSize,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Use O_DIRECT | O_SYNC for consistent direct I/O measurement with write phase.
        // Falls back to FileStream if O_DIRECT is not supported.
        try
        {
            return await ReadAndVerifyDirectAsync(devicePath, diskSize, progress, cancellationToken);
        }
        catch (DirectIoUnsupportedException ex)
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
            {
                _logger.LogWarning(ex, "O_DIRECT read failed, falling back to FileStream read for {DevicePath}", devicePath);
            }
            return await ReadAndVerifyFileStreamAsync(devicePath, diskSize, progress, cancellationToken);
        }
    }

    /// <summary>
    /// Reads and verifies zeros in one pass, matching the Windows sanitization methodology.
    /// Uses SafeFileHandle + RandomAccess (no .NET buffering) for direct I/O.
    /// </summary>

    private async Task<SanitizationPhaseResult> ReadAndVerifyDirectAsync(
        string devicePath,
        long diskSize,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();
        var stopwatch = Stopwatch.StartNew();
        long bytesRead = 0;
        double smoothedSpeed = 0;
        int fd = -1;
        IntPtr alignedBuffer = IntPtr.Zero;

        try
        {
            if (OperatingSystem.IsLinux())
            {
                await EnsureDeviceNotMountedAsync(devicePath, cancellationToken);
            }

            unsafe
            {
                alignedBuffer = (IntPtr)NativeMemory.AlignedAlloc((nuint)BUFFER_SIZE, (nuint)ALIGN_SIZE);
                if (alignedBuffer == IntPtr.Zero)
                {
                    result.ErrorMessage = "Failed to allocate aligned buffer for direct I/O read.";
                    return result;
                }
                fd = open(devicePath, GetDirectOpenFlags(), 0);
                if (fd < 0)
                {
                    var err = Marshal.GetLastPInvokeError();
                    var message = $"Failed to open {devicePath} with O_DIRECT for read (errno={err}).";
                    if (CanFallbackFromDirectOpenError(err))
                        throw new DirectIoUnsupportedException(message);
                    throw new IOException(message);
                }
            }

            while (bytesRead < diskSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytesToRead = (int)Math.Min(BUFFER_SIZE, diskSize - bytesRead);

                var chunk = await IoStallMonitor.ExecuteAsync(
                    async ct =>
                    {
                        return await Task.Run(() =>
                        {
                            unsafe
                            {
                                var read = pread(fd, (byte*)alignedBuffer, bytesToRead, bytesRead);
                                if (read < 0)
                                {
                                    var err = Marshal.GetLastPInvokeError();
                                    throw new IOException($"pread failed at offset {bytesRead} (errno={err})");
                                }
                                return (int)read;
                            }
                        }, ct);
                    },
                    (operationElapsed, stallDuration) => CreateStalledProgress(
                        SanitizationProgressPhase.ReadVerify,
                        "Read and verify (O_DIRECT)",
                        bytesRead,
                        diskSize,
                        result.Errors,
                        stopwatch.Elapsed,
                        operationElapsed,
                        stallDuration),
                    progress,
                    _logger,
                    "Read",
                    bytesRead,
                    cancellationToken, drainOnCancellation: true);

                var bytesReadThisChunk = chunk.Value;

                // Verify the data is zero
                unsafe
                {
                    var verifySpan = new ReadOnlySpan<byte>((void*)alignedBuffer, bytesReadThisChunk);
                    var nonZeroIndex = verifySpan.IndexOfAnyExcept((byte)0);
                    if (nonZeroIndex >= 0)
                    {
                        result.Errors++;
                        result.ErrorDetails.Add(new SanitizationErrorDetail
                        {
                            Phase = "Read",
                            ErrorCode = "NON_ZERO_DATA",
                            Message = "Verification failed: non-zero data detected.",
                            Details = $"At offset {bytesRead + nonZeroIndex}, expected 0x00 but found 0x{verifySpan[nonZeroIndex]:X2}.",
                            OffsetBytes = bytesRead + nonZeroIndex
                        });
                    }
                }

                bytesRead += bytesReadThisChunk;

                if (result.Errors >= 10)
                {
                    result.Success = false;
                    result.ErrorMessage = "Test byl ukončen: nalezeno 10 nebo více chyb. Disk je pravděpodobně vadný.";
                    return result;
                }

                var chunkSeconds = chunk.OperationElapsed.TotalSeconds;
                var rawSpeed = chunkSeconds > 0
                    ? bytesReadThisChunk / (1024.0 * 1024.0) / chunkSeconds
                    : 0;
                result.DropDetector.Observe(rawSpeed, chunk.OperationElapsed);
                smoothedSpeed = smoothedSpeed <= 0 ? rawSpeed : (smoothedSpeed * 0.7) + (rawSpeed * 0.3);

                var elapsed = stopwatch.Elapsed.TotalSeconds;
                var averageSpeed = elapsed > 0 ? bytesRead / (1024.0 * 1024.0) / elapsed : 0;
                var remaining = diskSize - bytesRead;
                var eta = averageSpeed > 0 ? TimeSpan.FromSeconds(remaining / (1024.0 * 1024.0) / averageSpeed) : (TimeSpan?)null;

                progress?.Report(new SanitizationProgress
                {
                    PhaseKind = SanitizationProgressPhase.ReadVerify,
                    Phase = "Read and verify",
                    ProgressPercent = (double)bytesRead / diskSize * 100,
                    BytesProcessed = bytesRead,
                    TotalBytes = diskSize,
                    CurrentSpeedMBps = smoothedSpeed,
                    Errors = result.Errors,
                    EstimatedTimeRemaining = eta,
                    RawOperationSpeedMBps = rawSpeed,
                    EffectiveSpeedMBps = averageSpeed,
                    CurrentOperationElapsed = chunk.OperationElapsed,
                    StallDuration = chunk.WasStalled ? chunk.StallDuration : null,
                    IsStalled = false,
                    IsWaitingForDevice = false,
                    StatusDetail = chunk.WasStalled ? $"Device responded after stall ({chunk.StallDuration:g})." : null
                });
            }

            result.Success = true;
            result.BytesRead = bytesRead;
            result.Duration = stopwatch.Elapsed;
            result.SpeedMBps = stopwatch.Elapsed.TotalSeconds > 0
                ? bytesRead / (1024.0 * 1024.0) / stopwatch.Elapsed.TotalSeconds
                : 0;
        }
        finally
        {
            if (fd >= 0) _ = close(fd);
            if (alignedBuffer != IntPtr.Zero)
            {
                unsafe { NativeMemory.AlignedFree((void*)alignedBuffer); }
            }
        }
        return result;
    }

    private async Task<SanitizationPhaseResult> ReadAndVerifyFileStreamAsync(
        string devicePath,
        long diskSize,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();
        var stopwatch = Stopwatch.StartNew();
        var buffer = new byte[BUFFER_SIZE];
        long bytesRead = 0;
        double smoothedSpeed = 0;

        try
        {
            using (var fileHandle = await OpenDeviceHandleAsync(
                devicePath,
                FileMode.Open,
                // Match the Windows CreateFile handle: read/write, exclusive and
                // write-through. WriteThrough is harmless for reads but keeps both
                // phases on an identically configured raw-device descriptor.
                FileAccess.ReadWrite,
                FileShare.None,
                FileOptions.WriteThrough | FileOptions.SequentialScan,
                cancellationToken))
            {
                while (bytesRead < diskSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var bytesToRead = (int)Math.Min(BUFFER_SIZE, diskSize - bytesRead);
                    var chunk = await IoStallMonitor.ExecuteAsync(
                        async ct =>
                        {
                            var read = await RandomAccess.ReadAsync(fileHandle, buffer.AsMemory(0, bytesToRead), bytesRead, ct);
                            return read;
                        },
                        (operationElapsed, stallDuration) => CreateStalledProgress(
                            SanitizationProgressPhase.ReadVerify,
                            "Read and verify",
                            bytesRead,
                            diskSize,
                            result.Errors,
                            stopwatch.Elapsed,
                            operationElapsed,
                            stallDuration),
                        progress,
                        _logger,
                        "Read",
                        bytesRead,
                        cancellationToken, drainOnCancellation: true);
                    var bytesReadThisChunk = chunk.Value;

                    if (bytesReadThisChunk != bytesToRead)
                    {
                        result.Errors++;
                        result.ErrorDetails.Add(new SanitizationErrorDetail
                        {
                            Phase = "Read",
                            ErrorCode = "PARTIAL_READ",
                            Message = "Block read did not complete.",
                            Details = $"Přečteno {bytesReadThisChunk} z očekávaných {bytesToRead} bajtů.",
                            OffsetBytes = bytesRead
                        });
                        if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                        {
                            _logger.LogWarning("Read incomplete at offset {Offset}: read {Read} of {Expected}",
                                bytesRead, bytesReadThisChunk, bytesToRead);
                        }
                    }

                    // The O_DIRECT path already has a vectorized zero
                    // check. Give the FileStream fallback the same fast path,
                    // preserving precise corruption counts when necessary.
                    var (nonZeroCount, firstNonZeroOffset) =
                        ZeroBufferVerifier.Inspect(buffer.AsSpan(0, bytesReadThisChunk));

                    if (nonZeroCount > 0)
                    {
                        result.Errors++;
                        result.ErrorDetails.Add(new SanitizationErrorDetail
                        {
                            Phase = "Verify",
                            ErrorCode = "NON_ZERO_DATA",
                            Message = "Ověření našlo nenulová data v přepsaném bloku.",
                            Details = $"Nenulových bajtů: {nonZeroCount}. První odchylka v rámci chunku na offsetu {firstNonZeroOffset}.",
                            OffsetBytes = bytesRead + Math.Max(firstNonZeroOffset, 0)
                        });
                        if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                        {
                            _logger.LogWarning(
                                "Found {NonZeroCount} non-zero bytes in block at offset {Offset}",
                                nonZeroCount,
                                bytesRead + Math.Max(firstNonZeroOffset, 0));
                        }
                    }

                    if (result.Errors >= 10)
                    {
                        result.Success = false;
                        result.ErrorMessage = "Test byl ukončen: nalezeno 10 nebo více chyb. Disk je pravděpodobně vadný.";
                        return result;
                    }

                    bytesRead += bytesReadThisChunk;

                    var chunkSeconds = chunk.OperationElapsed.TotalSeconds;
                    var rawSpeed = chunkSeconds > 0
                        ? bytesReadThisChunk / (1024.0 * 1024.0) / chunkSeconds
                        : 0;
                    result.DropDetector.Observe(rawSpeed, chunk.OperationElapsed);
                    smoothedSpeed = smoothedSpeed <= 0 ? rawSpeed : (smoothedSpeed * 0.7) + (rawSpeed * 0.3);

                    var elapsed = stopwatch.Elapsed.TotalSeconds;
                    var averageSpeed = elapsed > 0 ? bytesRead / (1024.0 * 1024.0) / elapsed : 0;
                    var remaining = diskSize - bytesRead;
                    var eta = averageSpeed > 0 ? TimeSpan.FromSeconds(remaining / (1024.0 * 1024.0) / averageSpeed) : (TimeSpan?)null;

                    progress?.Report(new SanitizationProgress
                    {
                        PhaseKind = SanitizationProgressPhase.ReadVerify,
                        Phase = "Read and verify",
                        ProgressPercent = (double)bytesRead / diskSize * 100,
                        BytesProcessed = bytesRead,
                        TotalBytes = diskSize,
                        CurrentSpeedMBps = smoothedSpeed,
                        Errors = result.Errors,
                        EstimatedTimeRemaining = eta,
                        RawOperationSpeedMBps = rawSpeed,
                        EffectiveSpeedMBps = averageSpeed,
                        CurrentOperationElapsed = chunk.OperationElapsed,
                        StallDuration = chunk.WasStalled ? chunk.StallDuration : null,
                        IsStalled = false,
                        IsWaitingForDevice = false,
                        StatusDetail = chunk.WasStalled ? $"Device responded after stall ({chunk.StallDuration:g})." : null
                    });
                }
            }

            result.Success = true;
            result.BytesRead = bytesRead;
            result.Duration = stopwatch.Elapsed;
            result.SpeedMBps = stopwatch.Elapsed.TotalSeconds > 0
                ? bytesRead / (1024.0 * 1024.0) / stopwatch.Elapsed.TotalSeconds
                : 0;
        }
        catch (Exception ex)
        {
            var deviceDisappeared = IsDeviceDisappearedError(ex);
            result.ErrorMessage = deviceDisappeared ? "Device disappeared during read" : ex.Message;
            result.ErrorDetails.Add(new SanitizationErrorDetail
            {
                Phase = "Read",
                ErrorCode = deviceDisappeared ? "DEVICE_DISAPPEARED" : ex.HResult.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
                Message = result.ErrorMessage,
                Details = ex.GetType().Name,
                OffsetBytes = bytesRead
            });
            _logger?.LogError(ex, "Error reading/verifying {DevicePath}", devicePath);
        }

        return result;
    }

    private static SanitizationProgress CreateStalledProgress(
        SanitizationProgressPhase phaseKind,
        string phase,
        long bytesProcessed,
        long totalBytes,
        int errors,
        TimeSpan phaseElapsed,
        TimeSpan operationElapsed,
        TimeSpan stallDuration)
    {
        var effectiveSpeed = phaseElapsed.TotalSeconds > 0
            ? bytesProcessed / (1024.0 * 1024.0) / phaseElapsed.TotalSeconds
            : 0;

        return new SanitizationProgress
        {
            PhaseKind = phaseKind,
            Phase = phase,
            ProgressPercent = totalBytes > 0 ? (double)bytesProcessed / totalBytes * 100 : 0,
            BytesProcessed = bytesProcessed,
            TotalBytes = totalBytes,
            CurrentSpeedMBps = 0,
            Errors = errors,
            IsStalled = true,
            IsWaitingForDevice = true,
            CurrentOperationElapsed = operationElapsed,
            StallDuration = stallDuration,
            RawOperationSpeedMBps = 0,
            EffectiveSpeedMBps = effectiveSpeed,
            StatusDetail = $"Waiting for device response... stalled for {stallDuration:g}."
        };
    }

    private async Task FlushDeviceAndDropCachesAsync(string devicePath, CancellationToken cancellationToken)
    {
        try { await ExecuteCommandAsync("sync", string.Empty, cancellationToken); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Best-effort flush failed: {ex.Message}"); }
        try { await ExecuteCommandAsync("blockdev", $"--flushbufs \"{devicePath}\"", cancellationToken); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Best-effort flush failed: {ex.Message}"); }
        try { await File.WriteAllTextAsync("/proc/sys/vm/drop_caches", "3\n", cancellationToken); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Best-effort flush failed: {ex.Message}"); }
        try { await ExecuteCommandAsync("udevadm", "settle", cancellationToken); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Best-effort flush failed: {ex.Message}"); }
    }

    private static bool IsDeviceDisappearedError(Exception ex)
    {
        return ex is FileNotFoundException or DirectoryNotFoundException ||
               ex.Message.Contains("No such device", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("No such file", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("device not", StringComparison.OrdinalIgnoreCase);
    }

    // Linux EINVAL / EOPNOTSUPP indicate direct-I/O flags are unsupported.
    // Never reinterpret device disappearance or media I/O failure as a request
    // to reopen the same mutable device path using a different implementation.
    internal static bool CanFallbackFromDirectOpenError(int errno) => errno is 22 or 95;

    private sealed class DirectIoUnsupportedException(string message) : IOException(message) { }

    private async Task<SafeFileHandle> OpenDeviceHandleAsync(
        string devicePath,
        FileMode mode,
        FileAccess access,
        FileShare share,
        FileOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsLinux())
        {
            await EnsureDeviceNotMountedAsync(devicePath, cancellationToken);
        }

        return File.OpenHandle(devicePath, mode, access, share, options);
    }

    private async Task<SanitizationPhaseResult> CreateGptPartitionAsync(
        string devicePath,
        CancellationToken cancellationToken,
        string fileSystem = "ext4")
    {
        var result = new SanitizationPhaseResult();

        try
        {
            await FlushDeviceAndDropCachesAsync(devicePath, cancellationToken);
            await ExecuteCommandAsync("wipefs", $"-a \"{devicePath}\"", cancellationToken);

            // First, use sfdisk (most portable). Omitting size lets sfdisk use all
            // remaining space; this is more compatible with older util-linux builds
            // and small legacy disks than passing size=0.
            var guid = fileSystem is "ntfs" or "vfat"
                ? "EBD0A0A2-B9E5-4433-87C0-68B6B72699C7"
                : "0FC63DAF-8483-4772-8E79-3D69D8477DE4";
            var script = $"label: gpt\nstart=2048, type={guid}\n";

            var sfdiskSuccess = false;
            string? sfdiskError = null;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "sfdisk",
                    Arguments = $"--force \"{devicePath}\"",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process != null)
                {
                    await process.StandardInput.WriteAsync(script);
                    process.StandardInput.Close();

                    var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                    var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                    await process.WaitForExitAsync(cancellationToken);
                    
                    var output = await outputTask;
                    var error = await errorTask;
                    
                    // sfdisk may return non-zero exit code for warnings that are not fatal
                    // Check if the partition table was actually written
                    if (process.ExitCode == 0 || 
                        error.Contains("The partition table has been altered", StringComparison.OrdinalIgnoreCase) ||
                        error.Contains("Syncing disks", StringComparison.OrdinalIgnoreCase))
                    {
                        sfdiskSuccess = true;
                    }
                    else
                    {
                        sfdiskError = $"sfdisk selhal (exit {process.ExitCode}): {error} {output}";
                    }
                }
                else
                {
                    sfdiskError = "Nelze spustit sfdisk";
                }
            }
            catch (Exception sfdiskEx)
            {
                sfdiskError = $"sfdisk vyhodil výjimku: {sfdiskEx.Message}";
            }

            // Fallback to parted if sfdisk failed
            if (!sfdiskSuccess)
            {
                if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                    _logger.LogWarning("sfdisk failed ({Error}), falling back to parted", sfdiskError);

                try
                {
                    var partedPsi = new ProcessStartInfo
                    {
                        FileName = "parted",
                        Arguments = $"-s \"{devicePath}\" mklabel gpt mkpart primary {(fileSystem is "ntfs" or "vfat" ? "ntfs" : "ext4")} 1MiB 100%",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var partedProcess = Process.Start(partedPsi);
                    if (partedProcess != null)
                    {
                        var partedErrorTask = partedProcess.StandardError.ReadToEndAsync(cancellationToken);
                        await partedProcess.WaitForExitAsync(cancellationToken);
                        var partedError = await partedErrorTask;

                        if (partedProcess.ExitCode != 0)
                        {
                            result.ErrorMessage = $"Vytvoření GPT oddílu selhalo (sfdisk i parted). sfdisk: {sfdiskError}. parted (exit {partedProcess.ExitCode}): {partedError}";
                            return result;
                        }

                        sfdiskSuccess = true;
                        if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                            _logger.LogInformation("GPT partition created via parted fallback for {DevicePath}", devicePath);
                    }
                    else
                    {
                        result.ErrorMessage = "Nelze spustit sfdisk ani parted pro vytvoření oddílu.";
                        return result;
                    }
                }
                catch (Exception partedEx)
                {
                    result.ErrorMessage = $"Vytvoření GPT oddílu selhalo. sfdisk: {sfdiskError}. parted: {partedEx.Message}";
                    return result;
                }
            }

            await FlushDeviceAndDropCachesAsync(devicePath, cancellationToken);

            // Notify kernel of partition changes - try partprobe first, fallback to blockdev
            try
            {
                await ExecuteCommandAsync("partprobe", devicePath, cancellationToken);
            }
            catch
            {
                try
                {
                    await ExecuteCommandAsync("blockdev", $"--rereadpt \"{devicePath}\"", cancellationToken);
                }
                catch
                {
                    _logger?.LogWarning("Neither partprobe nor blockdev available for partition table reload");
                }
            }

            await ExecuteCommandAsync("udevadm", "settle", cancellationToken);

            // Wait for partition to appear - use polling with timeout
            var partitionPath = GetPartitionPath(devicePath);
            var partitionAppeared = await WaitForPartitionAsync(partitionPath, TimeSpan.FromSeconds(15), cancellationToken);
            
            if (!partitionAppeared)
            {
                _logger?.LogWarning("Partition {PartitionPath} did not appear within timeout; will retry detection in format step", partitionPath);
                // Don't fail - FormatExt4Async has its own detection logic
            }

            result.Success = true;
            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("GPT partition created successfully for {DevicePath}", devicePath);
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            _logger?.LogError(ex, "Error creating GPT partition on {DevicePath}", devicePath);
        }

        return result;
    }

    /// <summary>
    /// Determines the expected partition path for a given device.
    /// /dev/sda → /dev/sda1, /dev/nvme0n1 → /dev/nvme0n1p1, /dev/mmcblk0 → /dev/mmcblk0p1
    /// </summary>
    private static string GetPartitionPath(string devicePath)
    {
        if (devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase))
            return devicePath + "p1";
        if (devicePath.Contains("mmcblk", StringComparison.OrdinalIgnoreCase))
            return devicePath + "p1";
        // SATA/SCSI/VirtIO: /dev/sda → /dev/sda1, /dev/vda → /dev/vda1
        return devicePath + "1";
    }

    /// <summary>
    /// Polls for a partition device file to appear, with timeout.
    /// </summary>
    private static async Task<bool> WaitForPartitionAsync(string partitionPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            if (File.Exists(partitionPath))
                return true;
            
            await Task.Delay(250, cancellationToken);
        }
        return File.Exists(partitionPath);
    }

    private async Task<SanitizationPhaseResult> FormatExt4Async(
        string devicePath,
        string volumeLabel,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();

        try
        {
            // Determine the partition device name using the shared helper
            string partitionPath = GetPartitionPath(devicePath);

            // Verify partition exists - if not, try to find it via sysfs
            if (!File.Exists(partitionPath))
            {
                var deviceName = Path.GetFileName(devicePath);
                var sysfsPath = $"/sys/block/{deviceName}";
                
                if (Directory.Exists(sysfsPath))
                {
                    // Look for partition directories: sda1, nvme0n1p1, etc.
                    var entries = Directory.GetFileSystemEntries(sysfsPath)
                        .Select(p => Path.GetFileName(p))
                        .Where(n => n.StartsWith(deviceName, StringComparison.Ordinal) && n != deviceName)
                        .OrderBy(n => n)
                        .ToList();

                    if (entries.Count > 0)
                    {
                        partitionPath = "/dev/" + entries[0];
                        if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                            _logger.LogInformation("Found partition via sysfs: {PartitionPath}", partitionPath);
                    }
                }
                
                // If still not found, try lsblk as last resort
                if (!File.Exists(partitionPath))
                {
                    try
                    {
                        var lsblkOutput = await ExecuteCommandAndGetOutputAsync("lsblk", $"-ln -o NAME {devicePath}", cancellationToken);
                        if (!string.IsNullOrWhiteSpace(lsblkOutput))
                        {
                            var lines = lsblkOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                            // First line is the device itself, subsequent lines are partitions
                            if (lines.Length > 1)
                            {
                                partitionPath = "/dev/" + lines[1].Trim();
                            }
                        }
                    }
                    catch
                    {
                        // Ignore lsblk errors
                    }
                }
            }

            if (!File.Exists(partitionPath))
            {
                result.ErrorMessage = $"Oddíl pro formátování nebyl nalezen (očekáván: {partitionPath})";
                _logger?.LogError("Partition not found for formatting: expected {Expected}", partitionPath);
                return result;
            }

            // Format as ext4 with force flag to skip confirmation
            var psi = new ProcessStartInfo
            {
                FileName = "mkfs.ext4",
                Arguments = $"-F -L \"{volumeLabel}\" \"{partitionPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                result.ErrorMessage = "Nelze spustit mkfs.ext4";
                return result;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            
            var output = await outputTask;
            var error = await errorTask;

            if (process.ExitCode != 0)
            {
                result.ErrorMessage = $"mkfs.ext4 selhal (exit {process.ExitCode}): {error}";
                _logger?.LogError("mkfs.ext4 failed for {PartitionPath}: {Error}", partitionPath, error);
                return result;
            }

            result.Success = true;
            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Partition {PartitionPath} formatted as ext4 with label {Label}",
                    partitionPath, volumeLabel);
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            _logger?.LogError(ex, "Error formatting partition");
        }

        return result;
    }

    private async Task<SanitizationPhaseResult> FormatSelectedFileSystemAsync(
        string devicePath,
        string fileSystem,
        string volumeLabel,
        CancellationToken cancellationToken)
    {
        if (fileSystem == "ext4")
            return await FormatExt4Async(devicePath, volumeLabel, cancellationToken);

        var result = new SanitizationPhaseResult();
        try
        {
            var tool = FindExecutable("mkfs." + fileSystem);
            if (tool == null)
            {
                result.ErrorMessage = $"Nástroj mkfs.{fileSystem} chybí.";
                return result;
            }

            var partition = GetPartitionPath(devicePath);
            if (!await WaitForPartitionAsync(partition, TimeSpan.FromSeconds(15), cancellationToken))
            {
                result.ErrorMessage = $"Oddíl nebyl nalezen: {partition}";
                return result;
            }

            var psi = new ProcessStartInfo(tool)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            switch (fileSystem)
            {
                case "ext2":
                case "ext3":
                    psi.ArgumentList.Add("-F");
                    psi.ArgumentList.Add("-L");
                    break;
                case "xfs":
                case "btrfs":
                    psi.ArgumentList.Add("-f");
                    psi.ArgumentList.Add("-L");
                    break;
                case "f2fs":
                    psi.ArgumentList.Add("-f");
                    psi.ArgumentList.Add("-l");
                    break;
                case "vfat":
                    psi.ArgumentList.Add("-F");
                    psi.ArgumentList.Add("32");
                    psi.ArgumentList.Add("-n");
                    break;
                case "ntfs":
                    psi.ArgumentList.Add("-Q");
                    psi.ArgumentList.Add("-L");
                    break;
                default:
                    result.ErrorMessage = $"Nepodporovaný formát: {fileSystem}";
                    return result;
            }
            psi.ArgumentList.Add(volumeLabel);
            psi.ArgumentList.Add(partition);

            using var process = Process.Start(psi);
            if (process == null)
            {
                result.ErrorMessage = $"Nelze spustit mkfs.{fileSystem}.";
                return result;
            }
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            string error = await stderr;
            await stdout;
            if (process.ExitCode != 0)
            {
                result.ErrorMessage = $"mkfs.{fileSystem} selhal ({process.ExitCode}): {error}";
                return result;
            }
            result.Success = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Formatting {Path} as {Format} failed", devicePath, fileSystem);
            result.ErrorMessage = ex.Message;
        }
        return result;
    }

    private async Task<string?> ExecuteCommandAndGetOutputAsync(string command, string arguments, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = command,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null) return null;

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return await outputTask;
        }
        catch
        {
            return null;
        }
    }

    private async Task ExecuteCommandAsync(string command, string arguments, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = command,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process != null)
            {
                await process.WaitForExitAsync(cancellationToken);
            }
        }
        catch
        {
            // Ignore errors for utility commands
        }
    }

    /// <summary>
    /// Detect actual installed formatting tools. NTFS additionally requires ntfs-3g;
    /// missing optional tools are not advertised as available formats.
    /// </summary>
    public Task<IReadOnlyList<string>> GetSupportedFileSystemsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formats = new List<string>();
        foreach (var fs in new[] { "ext4", "ext3", "ext2", "xfs", "btrfs", "f2fs", "vfat" })
        {
            if (FindExecutable("mkfs." + fs) != null)
                formats.Add(fs);
        }
        if (FindExecutable("ntfs-3g") != null && FindExecutable("mkfs.ntfs") != null)
            formats.Add("ntfs");
        return Task.FromResult<IReadOnlyList<string>>(formats);
    }

    private static string? FindExecutable(string command)
    {
        var searchPaths = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(new[] { "/usr/sbin", "/sbin", "/usr/bin", "/bin" })
            .Distinct(StringComparer.Ordinal);
        foreach (var directory in searchPaths)
        {
            var path = Path.Combine(directory, command);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    /// <summary>Original entry point: default Linux formatter is ext4.</summary>
    public Task<SanitizationResult> CreatePartitionAsync(
        string devicePath,
        string volumeLabel = "Tested",
        bool format = true,
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        SanitizationTargetIdentity? expectedTarget = null)
        => CreatePartitionCoreAsync(devicePath, "ext4", volumeLabel, format, progress, cancellationToken, expectedTarget);

    /// <summary>Explicit post-test GPT preparation with an installed file system.</summary>
    public async Task<SanitizationResult> CreatePartitionWithFileSystemAsync(
        string devicePath,
        string fileSystem,
        string volumeLabel = "SCCM",
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        SanitizationTargetIdentity? expectedTarget = null)
    {
        var available = await GetSupportedFileSystemsAsync(cancellationToken);
        if (!available.Contains(fileSystem, StringComparer.OrdinalIgnoreCase))
            return new SanitizationResult { ErrorMessage = $"Souborový systém '{fileSystem}' není dostupný." };
        return await CreatePartitionCoreAsync(devicePath, fileSystem.ToLowerInvariant(), volumeLabel, true, progress, cancellationToken, expectedTarget);
    }

    private async Task<SanitizationResult> CreatePartitionCoreAsync(
        string devicePath,
        string fileSystem,
        string volumeLabel,
        bool format,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken,
        SanitizationTargetIdentity? expectedTarget)
    {
        var result = new SanitizationResult();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var normalizedPath = NormalizeDevicePath(devicePath);
            var targetError = await VerifyExpectedTargetAsync(normalizedPath, 0, expectedTarget, cancellationToken, checkCapacity: false);
            if (targetError != null)
            {
                result.ErrorMessage = targetError;
                return result;
            }

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Creating partition for {DevicePath}", normalizedPath);
            }

            // Verify we have root privileges
            if (!await VerifyRootPrivilegesAsync())
            {
                result.ErrorMessage = "Vytvoření oddílu vyžaduje root práva. Spusťte aplikaci s sudo.";
                return result;
            }

            // Verify device exists
            if (!File.Exists(normalizedPath))
            {
                result.ErrorMessage = $"Zařízení neexistuje: {normalizedPath}";
                return result;
            }

            // Phase 1: Unmount all partitions on the device
            progress?.Report(new SanitizationProgress
            {
                Phase = "Odpojování oddílů",
                ProgressPercent = 0
            });

            await UnmountAllPartitionsAsync(normalizedPath, cancellationToken);

            targetError = await VerifyExpectedTargetAsync(normalizedPath, 0, expectedTarget, cancellationToken, checkCapacity: false);
            if (targetError != null)
            {
                result.ErrorMessage = targetError;
                return result;
            }

            // Phase 2: Create GPT partition
            progress?.Report(new SanitizationProgress
            {
                Phase = "Creating GPT partition",
                ProgressPercent = 50
            });

            var partitionResult = await CreateGptPartitionAsync(normalizedPath, cancellationToken, fileSystem);
            if (!partitionResult.Success)
            {
                result.ErrorMessage = partitionResult.ErrorMessage;
                return result;
            }
            result.PartitionCreated = true;

            // Phase 3: Format selected filesystem
            if (format)
            {
                progress?.Report(new SanitizationProgress
                {
                    Phase = $"Formátování {fileSystem}",
                    ProgressPercent = 80
                });

                var formatResult = await FormatSelectedFileSystemAsync(normalizedPath, fileSystem, volumeLabel, cancellationToken);
                if (!formatResult.Success)
                {
                    result.ErrorMessage = formatResult.ErrorMessage;
                    return result;
                }
                result.Formatted = true;
                result.FileSystem = fileSystem;
                result.VolumeLabel = volumeLabel;
            }

            result.Success = true;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Partition created successfully for {DevicePath}. Duration: {Duration}",
                    normalizedPath, result.Duration);
            }
        }
        catch (OperationCanceledException)
        {
            result.ErrorMessage = "Operace zrušena uživatelem";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error creating partition for {DevicePath}", devicePath);
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    private sealed class SanitizationPhaseResult
    {
        public SustainedSpeedDropDetector DropDetector { get; } = new();
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public long BytesWritten { get; set; }
        public long BytesRead { get; set; }
        public double SpeedMBps { get; set; }
        public TimeSpan Duration { get; set; }
        public TimeSpan PauseDuration { get; set; }
        public int PauseCount { get; set; }
        public int Errors { get; set; }
        public List<SanitizationErrorDetail> ErrorDetails { get; } = new();
    }
}
