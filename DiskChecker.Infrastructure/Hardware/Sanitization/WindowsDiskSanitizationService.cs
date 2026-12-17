using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

// CA1068: expectedTarget follows the existing CancellationToken parameter for source compatibility.
#pragma warning disable CA1068

/// <summary>
/// Windows implementation of disk sanitization service.
/// Uses Win32 API for raw disk access.
/// WARNING: This destroys ALL data on the disk!
/// </summary>
public class WindowsDiskSanitizationService : IDiskSanitizationService
{
    private readonly ILogger<WindowsDiskSanitizationService>? _logger;
    private readonly ISettingsService? _settingsService;
    private readonly ISmartaProvider? _smartaProvider;
    private readonly SanitizationCommandRunnerAsync _runInspectionCommand;
    private readonly IDiskDetectionService? _diskDetection;
    private const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x70140;
    private const int BUFFER_SIZE = 64 * 1024 * 1024; // 64 MB buffer
    private const int DefaultUsbRecoveryMaxRetries = 2;
    private const int InitialRawOpenMaxRetries = 6;
    private const int InitialRawOpenDelayMs = 400;

    private static readonly Regex PhysicalDrivePathRegex = new(
        @"^\\\\\.\\PHYSICALDRIVE(\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public WindowsDiskSanitizationService(
        ILogger<WindowsDiskSanitizationService>? logger = null,
        ISettingsService? settingsService = null,
        ISmartaProvider? smartaProvider = null,
        IDiskDetectionService? diskDetection = null)
        : this(logger, settingsService, smartaProvider, RunInspectionCommandAsync, diskDetection)
    {
    }

    internal WindowsDiskSanitizationService(
        ILogger<WindowsDiskSanitizationService>? logger,
        ISettingsService? settingsService,
        ISmartaProvider? smartaProvider,
        SanitizationCommandRunnerAsync runInspectionCommand,
        IDiskDetectionService? diskDetection = null)
    {
        _logger = logger;
        _settingsService = settingsService;
        _smartaProvider = smartaProvider;
        _runInspectionCommand = runInspectionCommand ?? throw new ArgumentNullException(nameof(runInspectionCommand));
        _diskDetection = diskDetection;
    }

    /// <summary>
    /// Perform full disk sanitization: write zeros, read/verify, partition, format.
    /// WARNING: This destroys ALL data on the disk!
    /// </summary>
    public Task<SanitizationResult> SanitizeDiskAsync(
        string devicePath,
        long diskSize,
        bool createPartition = true,
        bool format = true,
        string volumeLabel = "SCCM",
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget = null)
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
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget = null)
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
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget)
    {
        var result = new SanitizationResult();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            if (!TryNormalizeVolumeLabel(volumeLabel, out volumeLabel, out var labelError))
            {
                result.ErrorMessage = labelError;
                return result;
            }

            // Phase 0: Verify administrator privileges
            progress?.Report(new SanitizationProgress
            {
                Phase = "Kontrola oprávnění",
                ProgressPercent = 0
            });

            if (!await VerifyAdministratorPrivilegesAsync())
            {
                result.ErrorMessage = "Sanitizace vyžaduje správcovská práva. Spusťte aplikaci jako správce.";
                return result;
            }

            if (expectedTarget is { UseEliminationIdentity: true })
            {
                var eliminationError = await ValidateEliminationIdentityAsync(
                    devicePath, diskSize, expectedTarget, cancellationToken);
                if (eliminationError != null)
                {
                    result.ErrorMessage = eliminationError;
                    return result;
                }
            }

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Starting disk sanitization for {DevicePath}", devicePath);
            }

            // Fresh media identity must be captured before the exclusive raw handle.
            // Failure disables reopening, not ordinary same-handle testing.
            DiskChecker.Core.Models.SmartaData? originalSmart = null;
            if (_smartaProvider != null)
            {
                try { originalSmart = await _smartaProvider.GetFreshSmartaDataAsync(devicePath, cancellationToken); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _logger?.LogWarning(ex, "USB reconnect identity unavailable."); }
            }
            bool reopened = false;

            // Phase 1: Dismount all volumes on the disk
            progress?.Report(new SanitizationProgress
            {
                Phase = "Odpojování svazků",
                ProgressPercent = 0
            });

            var parsedDriveNumber = ParsePhysicalDriveNumber(devicePath);
            if (parsedDriveNumber == null)
            {
                result.ErrorMessage = $"Neplatná cesta fyzického disku: {devicePath}";
                return result;
            }
            var driveNumber = parsedDriveNumber.Value.ToString(CultureInfo.InvariantCulture);
            var dismountResult = await DismountAllVolumesAsync(driveNumber, cancellationToken);
            result.ErrorDetails.AddRange(dismountResult.ErrorDetails);
            if (!dismountResult.Success)
            {
                result.ErrorMessage = dismountResult.ErrorMessage;
                return result;
            }

            var startupHandshake = await EnsureRawIoReadyAsync(devicePath, driveNumber, progress, cancellationToken);
            result.ErrorDetails.AddRange(startupHandshake.ErrorDetails);
            if (!startupHandshake.Success)
            {
                result.ErrorMessage = startupHandshake.ErrorMessage;
                return result;
            }

            // Keep the exact same device handle across the write/read boundary.
            // Reopening a PhysicalDrive number after a disconnect can target another disk.
            using (var rawHandle = CreateFileExclusive(devicePath))
            {
                if (rawHandle.IsInvalid)
                    throw CreateIoException(Marshal.GetLastWin32Error(), "CreateFile");
                var usbDescriptor = (await IoStallMonitor.ExecuteAsync(
                    token => WindowsSynchronousIo.RunAsync(() => WindowsUsbReadRecovery.QueryDescriptor(rawHandle), token),
                    (elapsed, stall) => CreateStalledProgress(SanitizationProgressPhase.Other, "USB recovery identity",
                        0, diskSize, 0, elapsed, elapsed, stall),
                    progress, _logger, "USB recovery identity", 0, cancellationToken,
                    operationTimeout: TimeSpan.FromSeconds(15), drainOnCancellation: true)).Value;

                // Fail closed before the first write: the open handle must expose a reliable
                // media identity matching fresh SMART data and the requested capacity.
                var expectedError = EvaluateExpectedTarget(devicePath, diskSize, expectedTarget, usbDescriptor, originalSmart);
                if (expectedError != null)
                {
                    result.ErrorMessage = expectedError;
                    return result;
                }

                var identityError = EvaluateInitialIdentity(usbDescriptor, originalSmart, diskSize, expectedTarget);
                if (identityError != null)
                {
                    result.ErrorMessage = identityError;
                    return result;
                }

                if ((originalSmart == null || originalSmart.IsFromCache || originalSmart.IsDiagnosticInvalid) &&
                    expectedTarget is { SerialFromSmart: false })
                {
                    if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.LogWarning(
                            "SMART identity is unavailable for {DevicePath}; sanitization is bound by reliable OS serial and capacity only.",
                            devicePath);
                    }
                }

                // WMI can report a slightly smaller capacity than the open handle for the
                // same USB bridge (observed ~2.5 MiB on WDC USB-SATA). The descriptor
                // capacity was verified to cover the confirmed target within tolerance;
                // sanitize the complete handle extent so the tail is not left unwiped.
                if (usbDescriptor != null && usbDescriptor.Capacity > diskSize)
                {
                    if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                    {
                        _logger.LogInformation(
                            "Using open-handle capacity {HandleCapacity} instead of reported target capacity {TargetCapacity}",
                            usbDescriptor.Capacity, diskSize);
                    }
                    diskSize = usbDescriptor.Capacity;
                }

                var isUsb = usbDescriptor is { IsUsb: true };
                var reopenIdentity = usbDescriptor is { IsUsb: true } &&
                    originalSmart is { IsFromCache: false, IsDiagnosticInvalid: false }
                    ? UsbReadIdentity.Bind(usbDescriptor.Serial, usbDescriptor.Capacity,
                        originalSmart.SerialNumber, originalSmart.TotalSize, diskSize)
                    : null;

                // Phase 2: Write zeros
                progress?.Report(new SanitizationProgress
                {
                    PhaseKind = SanitizationProgressPhase.Write,
                    Phase = "Write zeros",
                    ProgressPercent = 0,
                    TotalBytes = diskSize
                });

                var writeResult = await WriteZerosAsync(rawHandle, diskSize, pacing, progress, cancellationToken);
                result.ErrorDetails.AddRange(writeResult.ErrorDetails);


                result.BytesWritten = writeResult.BytesWritten;
                result.WriteSpeedMBps = writeResult.SpeedMBps;
                result.SustainedWriteDropCount = writeResult.DropDetector.HasMeasurements ? writeResult.DropDetector.Count : null;
                result.WriteDuration = writeResult.Duration;
                result.WritePausedDuration = writeResult.PauseDuration;
                result.WritePauseCount = writeResult.PauseCount;
                result.ErrorsDetected += writeResult.Errors;
                if (!writeResult.Success)
                {
                    result.ErrorMessage = writeResult.ErrorMessage;
                    return result;
                }

                // Phase 3: Read and verify
                progress?.Report(new SanitizationProgress
                {
                    PhaseKind = SanitizationProgressPhase.ReadVerify,
                    Phase = "Read and verify",
                    ProgressPercent = 0,
                    TotalBytes = diskSize
                });

                var readResult = await ReadAndVerifyAsync(rawHandle, devicePath, diskSize, isUsb,
                    reopenIdentity, progress, cancellationToken);
                reopened = readResult.Reopened;
                result.ErrorDetails.AddRange(readResult.ErrorDetails);


                result.BytesRead = readResult.BytesRead;
                result.ReadSpeedMBps = readResult.SpeedMBps;
                result.SustainedReadDropCount = readResult.DropDetector.HasMeasurements ? readResult.DropDetector.Count : null;
                result.ReadDuration = readResult.Duration;
                result.ErrorsDetected += readResult.Errors;
                if (!readResult.Success)
                {
                    result.ErrorMessage = readResult.ErrorMessage;
                    return result;
                }

            }

            // A reconnected handle is read-only. Path-based partitioning is a
            // separate destructive operation and requires fresh caller confirmation.
            if (reopened && createPartition)
            {
                result.ErrorMessage = "Read verification completed after USB reconnect. Confirm partition creation separately.";
                return result;
            }

            // Phase 4: Create GPT partition
            if (createPartition)
            {
                progress?.Report(new SanitizationProgress
                {
                    Phase = "Vytváření GPT oddílu",
                    ProgressPercent = 0
                });

                var partitionResult = await CreateGptPartitionAsync(devicePath, cancellationToken, format, volumeLabel);
                result.ErrorDetails.AddRange(partitionResult.ErrorDetails);
                if (!partitionResult.Success)
                {
                    result.ErrorMessage = partitionResult.ErrorMessage;
                    return result;
                }
                result.PartitionCreated = true;
                result.Formatted = partitionResult.PartitionFormatted; // Set if diskpart formatted it
                if (result.Formatted)
                {
                    result.FileSystem = "NTFS";
                    result.VolumeLabel = volumeLabel;
                }
            }

            // Phase 5: Format NTFS (only if not already formatted by diskpart)
            if (format && createPartition && !result.Formatted)
            {
                progress?.Report(new SanitizationProgress
                {
                    Phase = "Formátování NTFS",
                    ProgressPercent = 0
                });

                var formatResult = await FormatNtfsAsync(devicePath, volumeLabel, cancellationToken);
                result.ErrorDetails.AddRange(formatResult.ErrorDetails);
                if (!formatResult.Success)
                {
                    // Non-critical error - sanitization itself was successful
                    _logger?.LogWarning("Formatting failed, but partition was created: {Error}", formatResult.ErrorMessage);
                    result.ErrorMessage = formatResult.ErrorMessage;
                    return result;
                }
                result.Formatted = true;
                result.FileSystem = "NTFS";
                result.VolumeLabel = volumeLabel;
            }
            else if (format && createPartition && result.Formatted)
            {
                // Already formatted by diskpart, just log it
                _logger?.LogInformation("Skipping separate format step - partition was already formatted by diskpart");
            }

            result.Success = true;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Disk sanitization completed successfully for {DevicePath}. Duration: {Duration}",
                    devicePath, result.Duration);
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

    internal static bool TryNormalizeVolumeLabel(string? input, out string normalized, out string? error)
    {
        const string forbidden = "\"/\\:;,*?<>|+=[]";
        var label = string.IsNullOrWhiteSpace(input) ? "SCCM" : input.Trim();
        if (label.Length > 32)
        {
            normalized = string.Empty;
            error = "Štítek svazku může mít nejvýše 32 znaků.";
            return false;
        }

        foreach (var ch in label)
        {
            if (char.IsControl(ch) || forbidden.Contains(ch))
            {
                normalized = string.Empty;
                error = "Štítek svazku obsahuje nepovolený znak; použijte písmena, číslice, mezery a -_.().";
                return false;
            }
        }

        normalized = label;
        error = null;
        return true;
    }

    internal static string BuildDiskpartPartitionScript(int driveNumber, bool format, string normalizedLabel)
    {
        var drive = driveNumber.ToString(CultureInfo.InvariantCulture);
        return $@"select disk {drive}
online disk
attributes disk clear readonly
clean
convert gpt
create partition primary" +
               (format ? $"\nformat quick fs=ntfs label=\"{normalizedLabel}\"\nassign" : string.Empty);
    }

    internal static ProcessStartInfo BuildFormatStartInfo(char volumeLetter, string normalizedLabel)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "format.com",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add($"{volumeLetter}:");
        psi.ArgumentList.Add("/FS:NTFS");
        psi.ArgumentList.Add($"/V:{normalizedLabel}");
        psi.ArgumentList.Add("/Q");
        psi.ArgumentList.Add("/Y");
        return psi;
    }

    /// <summary>
    /// Validates the caller-confirmed target snapshot against the open handle descriptor and
    /// fresh SMART data. Missing snapshot, path/capacity/serial mismatch refuses the operation.
    /// </summary>
    internal static string? EvaluateExpectedTarget(
        string devicePath,
        long diskSize,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget,
        WindowsUsbReadRecovery.Descriptor? descriptor,
        DiskChecker.Core.Models.SmartaData? freshSmart)
    {
        if (expectedTarget == null)
        {
            return "Potvrzená identita cíle chybí; operace odmítnuta.";
        }

        if (!string.Equals(expectedTarget.Path, devicePath, StringComparison.OrdinalIgnoreCase))
        {
            return $"Cesta zařízení ({devicePath}) neodpovídá potvrzenému cíli ({expectedTarget.Path}); operace odmítnuta.";
        }

        if (diskSize <= 0 || expectedTarget.Capacity != diskSize)
        {
            return $"Velikost cíle ({diskSize}) neodpovídá potvrzené kapacitě ({expectedTarget.Capacity}); operace odmítnuta.";
        }

        if (expectedTarget.UseEliminationIdentity)
        {
            return expectedTarget.SerialFromSmart
                ? "Vylučovací identifikace cíle nemůže být založena na SMART; operace odmítnuta."
                : null;
        }

        var expectedSerial = DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.Serial);
        if (expectedSerial.Length == 0)
        {
            return "Potvrzený cíl nemá spolehlivé sériové číslo; operace odmítnuta.";
        }

        if (expectedTarget.SerialFromSmart &&
            (freshSmart == null || freshSmart.IsFromCache || freshSmart.IsDiagnosticInvalid))
        {
            return "Čerstvá SMART identita cíle není dostupná; operace odmítnuta.";
        }

        var freshSerial = expectedTarget.SerialFromSmart ? freshSmart?.SerialNumber : descriptor?.Serial;
        if (string.IsNullOrWhiteSpace(freshSerial))
        {
            return "Čerstvou identitu cíle nelze načíst (chybí sériové číslo); operace odmítnuta.";
        }

        if (!string.Equals(
                DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(freshSerial),
                expectedSerial,
                StringComparison.Ordinal))
        {
            return "Čerstvá identita zařízení se změnila (sériové číslo neodpovídá potvrzenému cíli); operace odmítnuta.";
        }

        return null;
    }

    private async Task<string?> ValidateEliminationIdentityAsync(
        string devicePath,
        long diskSize,
        DiskChecker.Core.Models.SanitizationTargetIdentity expectedTarget,
        CancellationToken cancellationToken)
    {
        if (expectedTarget.SerialFromSmart)
        {
            return "Vylučovací identifikace odmítnuta: cíl je vázán na SMART sériové číslo.";
        }

        if (expectedTarget.Capacity <= 0 || diskSize != expectedTarget.Capacity ||
            !string.Equals(expectedTarget.Path, devicePath, StringComparison.OrdinalIgnoreCase))
        {
            return "Vylučovací identifikace odmítnuta: cesta nebo kapacita cíle neodpovídá potvrzenému cíli.";
        }

        if (_diskDetection == null)
        {
            return "Vylučovací identifikace cíle není dostupná (chybí služba detekce disků); operace odmítnuta.";
        }

        try
        {
            var drives = await _diskDetection.GetDrivesAsync(cancellationToken);
            return UnidentifiedTargetElimination.Validate(
                devicePath, diskSize, expectedTarget.Serial, drives);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return "Nelze čerstvě ověřit vylučovací identitu cíle: " +
                   PowerSessionGuard.Describe(ex) + "; operace odmítnuta.";
        }
    }

    internal async Task<string?> ValidateExpectedTargetAsync(
        string devicePath,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget,
        CancellationToken cancellationToken)
    {
        if (expectedTarget == null)
        {
            return "Potvrzená identita cíle chybí; operace odmítnuta.";
        }

        if (!string.Equals(expectedTarget.Path, devicePath, StringComparison.OrdinalIgnoreCase))
        {
            return $"Cesta zařízení ({devicePath}) neodpovídá potvrzenému cíli ({expectedTarget.Path}); operace odmítnuta.";
        }

        if (expectedTarget.Capacity <= 0)
        {
            return "Potvrzený cíl nemá platnou kapacitu; operace odmítnuta.";
        }

        if (expectedTarget.UseEliminationIdentity)
        {
            return await ValidateEliminationIdentityAsync(
                devicePath, expectedTarget.Capacity, expectedTarget, cancellationToken);
        }

        var expectedSerial = DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.Serial);
        if (expectedSerial.Length == 0)
        {
            return "Potvrzený cíl nemá spolehlivé sériové číslo; operace odmítnuta.";
        }

        if (!expectedTarget.SerialFromSmart)
        {
            return null;
        }

        if (_smartaProvider == null)
        {
            return "Nelze ověřit čerstvou SMART identitu cíle: poskytovatel SMART není dostupný; operace odmítnuta.";
        }

        try
        {
            var fresh = await _smartaProvider.GetFreshSmartaDataAsync(devicePath, cancellationToken);
            if (fresh == null || fresh.IsFromCache || fresh.IsDiagnosticInvalid)
            {
                return "Čerstvá SMART identita cíle není dostupná; operace odmítnuta.";
            }

            if (!UsbReadIdentity.CapacitiesMatch(fresh.TotalSize ?? 0, expectedTarget.Capacity))
            {
                return "Čerstvá velikost zařízení neodpovídá potvrzené kapacitě; operace odmítnuta.";
            }

            if (!string.Equals(
                    DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(fresh.SerialNumber),
                    expectedSerial,
                    StringComparison.Ordinal))
            {
                return "Čerstvá identita zařízení se změnila (sériové číslo neodpovídá potvrzenému cíli); operace odmítnuta.";
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"Nelze načíst čerstvá SMART data cíle: {ex.Message}; operace odmítnuta.";
        }

        return null;
    }

    /// <summary>
    /// Evaluates the open handle identity against fresh SMART data before any write.
    /// Returns null only when both identities are present, reliable and match the requested
    /// capacity; any mismatch or missing evidence refuses the operation (fail closed).
    /// </summary>
    internal static string? EvaluateInitialIdentity(
        WindowsUsbReadRecovery.Descriptor? descriptor,
        DiskChecker.Core.Models.SmartaData? freshSmart,
        long diskSize)
        => EvaluateInitialIdentity(descriptor, freshSmart, diskSize, expectedTarget: null);

    /// <summary>
    /// Evaluates the open handle identity against fresh SMART data before any write.
    /// For USB bridges the descriptor may expose the bridge/OS serial while SMART exposes
    /// the media serial; in that case the handle is still bound to the confirmed target
    /// through the captured OS serial (or the target's own OS serial) and capacity, while
    /// serial equality with SMART remains mandatory for non-USB devices and USB reconnect.
    /// </summary>
    internal static string? EvaluateInitialIdentity(
        WindowsUsbReadRecovery.Descriptor? descriptor,
        DiskChecker.Core.Models.SmartaData? freshSmart,
        long diskSize,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget)
    {
        if (descriptor == null)
        {
            return "Počáteční identitu disku nelze ověřit (handle neposkytl sériové číslo/velikost); zápis odmítnut.";
        }

        if (diskSize <= 0 || descriptor.Capacity < diskSize ||
            !UsbReadIdentity.CapacitiesMatch(descriptor.Capacity, diskSize))
        {
            return $"Počáteční identitu disku nelze ověřit: velikost handle ({descriptor.Capacity}) neodpovídá cíli ({diskSize}); zápis odmítnut.";
        }

        if (expectedTarget is { UseEliminationIdentity: true })
        {
            if (expectedTarget.SerialFromSmart)
            {
                return "Počáteční identitu disku nelze ověřit: vylučovací identita nemůže být založena na SMART; zápis odmítnut.";
            }

            if (UsbReadIdentity.IsReliableSerial(descriptor.Serial))
            {
                return "Počáteční identitu disku nelze ověřit: handle nyní poskytuje spolehlivé sériové číslo, " +
                       "ale cíl byl potvrzen vylučovací metodou; zápis odmítnut.";
            }

            var expectedRaw =
                DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.Serial);
            var actualRaw = UsbReadIdentity.Normalize(descriptor.Serial);
            if (expectedRaw.Length > 0 && actualRaw != expectedRaw)
            {
                return "Počáteční identitu disku nelze ověřit: nespolehlivé sériové číslo handle se změnilo; zápis odmítnut.";
            }

            return null;
        }

        if (freshSmart == null || freshSmart.IsFromCache || freshSmart.IsDiagnosticInvalid)
        {
            return EvaluateOsOnlyIdentityWithoutSmart(descriptor, expectedTarget);
        }

        if (!UsbReadIdentity.CapacitiesMatch(freshSmart.TotalSize ?? 0, descriptor.Capacity))
        {
            return "Počáteční identitu disku nelze ověřit: velikost čerstvých SMART dat neodpovídá velikosti handle; zápis odmítnut.";
        }

        var descriptorSerial = UsbReadIdentity.Normalize(descriptor.Serial);
        var smartSerial = UsbReadIdentity.Normalize(freshSmart.SerialNumber);
        if (!UsbReadIdentity.IsReliableSerial(descriptor.Serial) ||
            !UsbReadIdentity.IsReliableSerial(freshSmart.SerialNumber))
        {
            return "Počáteční identita disku neodpovídá čerstvým SMART datům (sériové číslo); zápis odmítnut.";
        }

        if (descriptorSerial != smartSerial)
        {
            if (!descriptor.IsUsb || expectedTarget == null)
            {
                return "Počáteční identita disku neodpovídá čerstvým SMART datům (sériové číslo); zápis odmítnut.";
            }

            var expectedSerial =
                DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.Serial);
            if (expectedTarget.SerialFromSmart)
            {
                if (smartSerial != expectedSerial)
                {
                    return "Počáteční identita disku neodpovídá čerstvým SMART datům (sériové číslo); zápis odmítnut.";
                }

                var expectedOs =
                    DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.OsSerial);
                if (expectedOs.Length == 0 || descriptorSerial != expectedOs)
                {
                    return "Počáteční identitu disku nelze ověřit: sériové číslo handle neodpovídá OS identitě potvrzeného cíle; zápis odmítnut.";
                }
            }
            else if (descriptorSerial != expectedSerial)
            {
                return "Počáteční identita disku neodpovídá čerstvým SMART datům (sériové číslo); zápis odmítnut.";
            }
        }

        return null;
    }

    /// <summary>
    /// Hardware without SMART (old drives or USB bridges blocking SMART) cannot be bound
    /// through a media serial. Such a target is accepted only when it was confirmed via a
    /// reliable OS/bus serial, the open handle exposes the same reliable serial and its
    /// capacity matches the confirmed target (checked by the caller). SMART-derived targets
    /// without fresh SMART data remain refused.
    /// </summary>
    private static string? EvaluateOsOnlyIdentityWithoutSmart(
        WindowsUsbReadRecovery.Descriptor descriptor,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget)
    {
        if (expectedTarget == null)
        {
            return "Počáteční identitu disku nelze ověřit: čerstvá SMART data nejsou dostupná; zápis odmítnut.";
        }

        if (expectedTarget.SerialFromSmart)
        {
            return "Počáteční identitu disku nelze ověřit: cíl byl potvrzen podle SMART sériového čísla, ale čerstvá SMART data nejsou dostupná; zápis odmítnut.";
        }

        var descriptorSerial = UsbReadIdentity.Normalize(descriptor.Serial);
        var expectedSerial =
            DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.Serial);
        var expectedOs =
            DiskChecker.Core.Models.SanitizationTargetIdentity.NormalizeSerial(expectedTarget.OsSerial);
        if (!UsbReadIdentity.IsReliableSerial(descriptor.Serial) ||
            expectedSerial.Length == 0 || descriptorSerial != expectedSerial ||
            (expectedOs.Length > 0 && descriptorSerial != expectedOs))
        {
            return "Počáteční identitu disku nelze ověřit bez SMART: sériové číslo handle neodpovídá potvrzené OS identitě cíle; zápis odmítnut.";
        }

        return null;
    }

    /// <summary>
    /// Verify that the process is running with administrator privileges.
    /// Uses Windows API directly for reliable detection.
    /// </summary>
#pragma warning disable CA1416 // Platform compatibility - this is Windows-only code
    private bool IsRunningAsAdministrator()
    {
        try
        {
            // Use Windows API directly - much more reliable than PowerShell
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to verify administrator privileges");
            return false;
        }
    }
#pragma warning restore CA1416

    /// <summary>
    /// Verify that the process is running with administrator privileges.
    /// </summary>
    private Task<bool> VerifyAdministratorPrivilegesAsync()
    {
        return Task.FromResult(IsRunningAsAdministrator());
    }

    /// <summary>
    /// Dismount all volumes on the specified disk using diskpart.
    /// </summary>
    private async Task<SanitizationPhaseResult> DismountAllVolumesAsync(
        string driveNumber,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();

        try
        {
            // Use diskpart to offline the disk and clear read-only attributes
            var diskpartScript = $@"select disk {driveNumber}
attributes disk clear readonly
offline disk";

            var tempScriptPath = Path.Combine(Path.GetTempPath(), $"diskpart_dismount_{Guid.NewGuid():N}.txt");
            try
            {
                await File.WriteAllTextAsync(tempScriptPath, diskpartScript, cancellationToken);

                var psi = new ProcessStartInfo
                {
                    FileName = "diskpart.exe",
                    Arguments = $"/s \"{tempScriptPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                    // NOTE: Removed Verb = "runas" - app should already be running as admin
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    result.ErrorMessage = "Nelze spustit diskpart pro odpojení svazků";
                    return result;
                }

                var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
                var error = await process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);

                if (process.ExitCode != 0)
                {
                    // Log warning but continue - we'll try to open the disk anyway
                    _logger?.LogWarning("diskpart offline warning (ExitCode={ExitCode}): {Error}",
                        process.ExitCode, error);
                }

                result.Success = true;
                if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Disk {DriveNumber} was offlined for exclusive raw I/O access.", driveNumber);
                }
            }
            finally
            {
                try { File.Delete(tempScriptPath); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Temp script cleanup failed: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to dismount volumes on disk {DriveNumber}", driveNumber);
            result.ErrorMessage = $"Nepodařilo se odpojit svazky: {ex.Message}";
        }

        return result;
    }

    private async Task<SanitizationPhaseResult> EnsureRawIoReadyAsync(
        string devicePath,
        string driveNumber,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(devicePath);
        ArgumentNullException.ThrowIfNull(driveNumber);

        var result = new SanitizationPhaseResult();
        var physicalPath = $@"\\.\PhysicalDrive{driveNumber}";

        for (var attempt = 1; attempt <= InitialRawOpenMaxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new SanitizationProgress
            {
                Phase = "Inicializace raw I/O",
                ProgressPercent = 0,
                StatusDetail = $"Kontroluji dostupnost raw přístupu: pokus {attempt}/{InitialRawOpenMaxRetries}."
            });

            await RefreshDiskPropertiesAsync(physicalPath, cancellationToken);
            await Task.Delay(InitialRawOpenDelayMs * attempt, cancellationToken);

            using var handle = CreateFileExclusive(physicalPath);
            if (handle != null && !handle.IsInvalid)
            {
                result.Success = true;
                return result;
            }

            var error = Marshal.GetLastWin32Error();
            var message = $"Raw open handshake selhal pro {physicalPath}. Chyba: {error} ({GetWin32ErrorMessage(error)}).";
            result.ErrorDetails.Add(new SanitizationErrorDetail
            {
                Phase = "StartupHandshake",
                ErrorCode = $"RAW_OPEN_{error}",
                Message = "Po odpojení svazků ještě není připraven výhradní raw přístup.",
                Details = message,
                OffsetBytes = 0
            });

            if (!IsTransientStartupError(error) || attempt >= InitialRawOpenMaxRetries)
            {
                result.ErrorMessage = message;
                return result;
            }
        }

        result.ErrorMessage = $"Disk {devicePath} nebyl připraven pro raw I/O ani po opakovaných pokusech.";
        return result;
    }

    private async Task RefreshDiskPropertiesAsync(string physicalPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(physicalPath);

        await Task.Run(() =>
        {
            using var handle = Win32DiskInterop.CreateFile(
                physicalPath,
                Win32DiskInterop.GENERIC_READ,
                Win32DiskInterop.FILE_SHARE_READ | Win32DiskInterop.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32DiskInterop.OPEN_EXISTING,
                Win32DiskInterop.FILE_ATTRIBUTE_NORMAL,
                IntPtr.Zero);

            if (handle == null || handle.IsInvalid)
            {
                return;
            }

            _ = Win32DiskInterop.DeviceIoControl(
                handle,
                IOCTL_DISK_UPDATE_PROPERTIES,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);
        }, cancellationToken);
    }

    private static bool IsTransientStartupError(int win32Error)
    {
        return win32Error is 5 or 21 or 32 or 87 or 1117;
    }

    private static bool IsDeviceDisappearedError(Exception ex)
    {
        var code = ex.InnerException is Win32Exception native ? native.NativeErrorCode : ex.HResult & 0xFFFF;
        return code is 21 or 1167 ||
               ex.Message.Contains("device is not connected", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("no such device", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<SanitizationPhaseResult> WriteZerosAsync(
        SafeFileHandle handle,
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

            // Write zeros in chunks
            while (bytesWritten < diskSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var bytesToWrite = writePacing.NextWriteLength(BUFFER_SIZE, bytesWritten, diskSize);
                var chunk = await IoStallMonitor.ExecuteAsync(
                    ioToken => ExecuteIoWithUsbRecoveryAsync(
                        () => WriteFileAsync(handle, buffer, bytesToWrite, bytesWritten, ioToken),
                        phase: "Write",
                        bytesWritten,
                        progress,
                        result,
                        ioToken),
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
                    cancellationToken,
                    drainOnCancellation: true);
                var bytesWrittenThisChunk = chunk.Value;

                // Guard against infinite loop: if the device returns 0 bytes
                // (e.g. stuck sector that returns immediately without data),
                // skip the block and continue testing the rest of the disk.
                if (bytesWrittenThisChunk == 0)
                {
                    result.Errors++;
                    result.ErrorDetails.Add(new SanitizationErrorDetail
                    {
                        Phase = "Write",
                        ErrorCode = "ZERO_BYTE_WRITE",
                        Message = "Zapis vratil 0 bajtu -- sektor mozna nereaguje.",
                        Details = $"Na offsetu {bytesWritten} disk neprovedl zadny zapis. Preskakuji blok {bytesToWrite} bajtu.",
                        OffsetBytes = bytesWritten
                    });

                    if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.LogWarning("Zero-byte write at offset {Offset}: skipping block of {BlockSize} bytes",
                            bytesWritten, bytesToWrite);
                    }

                    if (result.Errors >= 10)
                    {
                        result.Success = false;
                        result.ErrorMessage = "Test byl ukoncen: nalezeno 10 nebo vice chyb. Disk je pravdepodobne vadny.";
                        return result;
                    }

                    // Skip this block to prevent infinite loop
                    bytesWritten += bytesToWrite;
                    continue;
                }

                if (bytesWrittenThisChunk != bytesToWrite)
                {
                    result.Errors++;
                    result.ErrorDetails.Add(new SanitizationErrorDetail
                    {
                        Phase = "Write",
                        ErrorCode = "PARTIAL_WRITE",
                        Message = "Zápis neproběhl v plné délce bloku.",
                        Details = $"Zapsáno {bytesWrittenThisChunk} z očekávaných {bytesToWrite} bajtů.",
                        OffsetBytes = bytesWritten
                    });
                     if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                     {
                         _logger.LogWarning("Write incomplete at offset {Offset}: wrote {Written} of {Expected}",
                             bytesWritten, bytesWrittenThisChunk, bytesToWrite);
                     }
                }

                if (result.Errors >= 10)
                {
                    result.Success = false;
                    result.ErrorMessage = "Test byl ukončen: nalezeno 10 nebo více chyb. Disk je pravděpodobně vadný.";
                    return result;
                }

                bytesWritten += bytesWrittenThisChunk;
                // The handle uses FILE_FLAG_WRITE_THROUGH. FlushFileBuffers on a raw USB disk can
                // block indefinitely after the final write and prevent the read phase from starting.

                var chunkSeconds = chunk.OperationElapsed.TotalSeconds;
                var rawSpeed = chunkSeconds > 0
                    ? bytesWrittenThisChunk / (1024.0 * 1024.0) / chunkSeconds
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
        catch (OperationCanceledException) { throw; }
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
            result.BytesWritten = bytesWritten;
            result.Duration = writePacing.ActiveElapsed(stopwatch.Elapsed);
            _logger?.LogError(ex, "Error writing zeros to disk");
        }

        return result;
    }

    private async Task<SanitizationPhaseResult> ReadAndVerifyAsync(
        SafeFileHandle handle,
        string devicePath,
        long diskSize,
        bool isUsb,
        UsbReadIdentity? reopenIdentity,
        IProgress<SanitizationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();
        var stopwatch = Stopwatch.StartNew();
        var buffer = new byte[BUFFER_SIZE];
        long bytesRead = 0;
        double smoothedSpeed = 0;
        SafeFileHandle? replacement = null;
        var currentHandle = handle;
        var resetAttempts = 0;
        bool resetAccepted = false;

        try
        {

            var recoveryRetries = await GetUsbRecoveryMaxRetriesAsync(cancellationToken);
            // Read and verify all zeros
            while (bytesRead < diskSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var bytesToRead = (int)Math.Min(BUFFER_SIZE, diskSize - bytesRead);
                var chunk = await ReadTransitionRecovery.ExecuteAsync(
                    bytesRead,
                    token =>
                    {
                        resetAccepted = false;
                        var allowReset = bytesRead == 0 && isUsb && replacement == null && resetAttempts < recoveryRetries;
                        return IoStallMonitor.ExecuteAsync(
                            ioToken => bytesRead == 0 && isUsb
                                ? ReadFileAsync(currentHandle, buffer, bytesToRead, bytesRead, ioToken)
                                : ExecuteIoWithUsbRecoveryAsync(
                                    () => ReadFileAsync(currentHandle, buffer, bytesToRead, bytesRead, ioToken),
                                    "Read", bytesRead, progress, result, ioToken),
                            (elapsed, stall) => CreateStalledProgress(SanitizationProgressPhase.ReadVerify,
                                "Read and verify", bytesRead, diskSize, result.Errors, stopwatch.Elapsed, elapsed, stall),
                            progress, _logger, "Read", bytesRead, token,
                            operationTimeout: bytesRead == 0 ? TimeSpan.FromSeconds(60) : null,
                            drainOnCancellation: true,
                            timeoutRecovery: allowReset ? async resetToken =>
                            {
                                resetAttempts++;
                                resetAccepted = await WindowsSynchronousIo.RunAsync(
                                    () => WindowsUsbReadRecovery.ResetOriginal(currentHandle), resetToken);
                            } : null,
                            usbReadTransition: bytesRead == 0 && isUsb);
                    },
                    async token =>
                    {
                        if (!resetAccepted) return false;
                        result.ErrorDetails.Add(new SanitizationErrorDetail
                        {
                            Phase = "ReadTransition", ErrorCode = "USB_TRANSITION_RECOVERY",
                            Message = "Device-scoped USB reset accepted; retrying the original handle.", OffsetBytes = 0
                        });
                        await Task.Delay(TimeSpan.FromSeconds(2), token);
                        return true;
                    },
                    recoveryRetries, cancellationToken,
                    additionalFailure: ex => isUsb && ex is IOException io
                        && (IsUsbCommunicationIssue(io) || IsDeviceDisappearedError(io)),
                    reconnect: isUsb ? async token =>
                    {
                        // Both the read and reset have drained. Never close or
                        // replace the original handle while either is in flight.
                        if (reopenIdentity == null)
                            throw new IOException("USB reconnect refused: the original handle did not expose a reliable media serial matching fresh SMART and capacity. Restart the test after reconnecting.");
                        handle.Dispose();
                        replacement = await WaitForUsbReconnectAsync(devicePath, reopenIdentity,
                            diskSize, stopwatch, progress, token);
                        currentHandle = replacement;
                        result.Reopened = true;
                        result.ErrorDetails.Add(new SanitizationErrorDetail
                        {
                            Phase = "ReadTransition", ErrorCode = "USB_RECONNECTED",
                            Message = "Original media identity verified on a new read-only handle; read verification resumed at byte zero.",
                            OffsetBytes = 0
                        });
                        ReportRecovery(SanitizationRecoveryState.ResumingRead, diskSize, stopwatch, progress);
                        return true;
                    } : null);
                var bytesReadThisChunk = chunk.Value;

                // Guard against infinite loop: if the device returns 0 bytes,
                // skip the block and continue testing the rest of the disk.
                if (bytesReadThisChunk == 0)
                {
                    result.Errors++;
                    result.ErrorDetails.Add(new SanitizationErrorDetail
                    {
                        Phase = "Read",
                        ErrorCode = "ZERO_BYTE_READ",
                        Message = "Cteni vratilo 0 bajtu -- sektor mozna nereaguje.",
                        Details = $"Na offsetu {bytesRead} disk nevratil zadna data. Preskakuji blok {bytesToRead} bajtu.",
                        OffsetBytes = bytesRead
                    });

                    if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.LogWarning("Zero-byte read at offset {Offset}: skipping block of {BlockSize} bytes",
                            bytesRead, bytesToRead);
                    }

                    if (result.Errors >= 10)
                    {
                        result.Success = false;
                        result.ErrorMessage = "Test byl ukoncen: nalezeno 10 nebo vice chyb. Disk je pravdepodobne vadny.";
                        return result;
                    }

                    // Skip this block to prevent infinite loop
                    bytesRead += bytesToRead;
                    continue;
                }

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

                 // Verify all zeros
                // Almost every successfully sanitized block is all zero.
                // Use the optimized span search instead of a scalar scan of
                // every byte, while preserving exact counts for bad blocks.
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

            result.Success = true;
            result.BytesRead = bytesRead;
            result.Duration = stopwatch.Elapsed;
            result.SpeedMBps = stopwatch.Elapsed.TotalSeconds > 0
                ? bytesRead / (1024.0 * 1024.0) / stopwatch.Elapsed.TotalSeconds
                : 0;
        }
        catch (OperationCanceledException) { throw; }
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
            result.BytesRead = bytesRead;
            result.Duration = stopwatch.Elapsed;
            _logger?.LogError(ex, "Error reading/verifying disk");
         }
        finally { replacement?.Dispose(); }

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

    private async Task<SanitizationPhaseResult> CreateGptPartitionAsync(
        string devicePath,
        CancellationToken cancellationToken,
        bool format = true,
        string volumeLabel = "SCCM")
    {
        var result = new SanitizationPhaseResult();

        try
        {
            var parsedDriveNumber = ParsePhysicalDriveNumber(devicePath);
            if (parsedDriveNumber == null)
            {
                result.ErrorMessage = $"Neplatná cesta fyzického disku: {devicePath}";
                return result;
            }
            if (!TryNormalizeVolumeLabel(volumeLabel, out var normalizedLabel, out var labelError))
            {
                result.ErrorMessage = labelError;
                return result;
            }
            var driveNumber = parsedDriveNumber.Value.ToString(CultureInfo.InvariantCulture);

            // Respect format=false: writing a partition table must not silently
            // format the volume. When formatting, apply the validated requested label.
            var diskpartScript = BuildDiskpartPartitionScript(parsedDriveNumber.Value, format, normalizedLabel);

            var tempScriptPath = Path.Combine(Path.GetTempPath(), $"diskpart_{Guid.NewGuid():N}.txt");
            try
            {
                await File.WriteAllTextAsync(tempScriptPath, diskpartScript, cancellationToken);

                var psi = new ProcessStartInfo
                {
                    FileName = "diskpart.exe",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("/s");
                psi.ArgumentList.Add(tempScriptPath);

                using var process = Process.Start(psi);
                if (process == null)
                {
                    result.ErrorMessage = "Nelze spustit diskpart";
                    return result;
                }

                // Read output and wait for exit in parallel to avoid deadlock
                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);

                var output = await outputTask;
                var error = await errorTask;

                if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("diskpart partition output:\n{Output}", output);
                }

                if (process.ExitCode != 0 && !output.Contains("successfully", StringComparison.OrdinalIgnoreCase))
                {
                    result.ErrorMessage = $"diskpart selhal (exit {process.ExitCode}): {error}";
                    return result;
                }

                result.Success = true;
                result.PartitionFormatted = format;
                if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                {
                    if (format)
                        _logger.LogInformation("GPT/NTFS formatted for disk {DriveNumber}", driveNumber);
                    else
                        _logger.LogInformation("GPT partition created (unformatted) for disk {DriveNumber}", driveNumber);
                }
            }
            finally
            {
                try { File.Delete(tempScriptPath); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Temp script cleanup failed: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            _logger?.LogError(ex, "Error creating GPT partition");
        }

        return result;
    }

    private async Task<SanitizationPhaseResult> FormatNtfsAsync(
        string devicePath,
        string volumeLabel,
        CancellationToken cancellationToken)
    {
        var result = new SanitizationPhaseResult();

        try
        {
            var parsedDriveNumber = ParsePhysicalDriveNumber(devicePath);
            if (parsedDriveNumber == null)
            {
                result.ErrorMessage = $"Neplatná cesta fyzického disku: {devicePath}";
                return result;
            }
            var driveNumber = parsedDriveNumber.Value;

            // First, ensure the partition has a drive letter assigned
            // diskpart create partition primary doesn't always assign a letter automatically
            var assignScript = $@"select disk {driveNumber}
select partition 1
assign";

            var tempScriptPath = Path.Combine(Path.GetTempPath(), $"diskpart_assign_{Guid.NewGuid():N}.txt");
            try
            {
                await File.WriteAllTextAsync(tempScriptPath, assignScript, cancellationToken);

                var psiAssign = new ProcessStartInfo
                {
                    FileName = "diskpart.exe",
                    Arguments = $"/s \"{tempScriptPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var processAssign = Process.Start(psiAssign);
                if (processAssign != null)
                {
                    // Read output and wait for exit in parallel to avoid deadlock
                    var assignOutputTask = processAssign.StandardOutput.ReadToEndAsync(cancellationToken);
                    var assignErrorTask = processAssign.StandardError.ReadToEndAsync(cancellationToken);
                    await processAssign.WaitForExitAsync(cancellationToken);

                    var assignOutput = await assignOutputTask;
                    var assignError = await assignErrorTask;

                    if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                    {
                        _logger.LogInformation("diskpart assign output: {Output}, error: {Error}", assignOutput, assignError);
                    }
                }
            }
            finally
            {
                try { File.Delete(tempScriptPath); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Sanitization] Temp script cleanup failed: {ex.Message}"); }
            }

            // Wait for the volume to be recognized by Windows
            await Task.Delay(3000, cancellationToken);

            // Find the newly created volume - try multiple methods
            var volumeLetter = await FindNewVolumeAsync(driveNumber, cancellationToken);

            if (volumeLetter == null)
            {
                // If we still can't find it, try to refresh disk information and wait longer
                _logger?.LogWarning("Could not find volume immediately, attempting refresh...");

                // Force disk rescan
                var rescanProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = "diskpart.exe",
                    Arguments = "/s -", // Interactive mode to run rescan
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                if (rescanProcess != null)
                {
                    await rescanProcess.StandardInput.WriteLineAsync("rescan");
                    await rescanProcess.StandardInput.WriteLineAsync("exit");
                    rescanProcess.StandardInput.Close();
                    await rescanProcess.WaitForExitAsync(cancellationToken);
                }

                await Task.Delay(2000, cancellationToken);
                volumeLetter = await FindNewVolumeAsync(driveNumber, cancellationToken);
            }

            if (volumeLetter == null)
            {
                // Volume letter assignment failed, but partition was created successfully
                // This is not a critical error - the disk is sanitized and has a partition
                _logger?.LogWarning("Could not find volume letter, but partition exists. Manual formatting may be required.");
                result.Success = true; // Mark as success - sanitization itself is complete
                result.ErrorMessage = "Oddíl vytvořen, ale nepodařilo se přiřadit písmeno. Zkuste manuálně přiřadit písmeno ve Správci disků.";
                return result;
            }

            if (!await VerifyVolumeBelongsToDiskAsync(volumeLetter, driveNumber, cancellationToken))
            {
                result.ErrorMessage = $"Svazek {volumeLetter}: nepatří disku {driveNumber}; formátování odmítnuto.";
                return result;
            }

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Found volume letter: {VolumeLetter}", volumeLetter);
            }

            // Format as NTFS using a validated label and ArgumentList (never a command string).
            if (volumeLetter.Length != 1 || !char.IsLetter(volumeLetter[0]))
            {
                result.ErrorMessage = $"Neplatné písmeno svazku: {volumeLetter}";
                return result;
            }
            var psi = BuildFormatStartInfo(char.ToUpperInvariant(volumeLetter[0]), volumeLabel);

            using var process = Process.Start(psi);
            if (process == null)
            {
                result.ErrorMessage = "Nelze spustit format";
                return result;
            }

            // Read output and wait for exit in parallel to avoid deadlock
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var output = await outputTask;
            var error = await errorTask;

            if (process.ExitCode != 0)
            {
                result.ErrorMessage = $"Format selhal: {error}";
                return result;
            }

            result.Success = true;
            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Volume {VolumeLetter} formatted as NTFS with label {Label}",
                    volumeLetter, volumeLabel);
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            _logger?.LogError(ex, "Error formatting partition");
        }

        return result;
    }

    internal static int? ParsePhysicalDriveNumber(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return null;
        }

        var match = PhysicalDrivePathRegex.Match(devicePath);
        return match.Success &&
               int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    internal static string BuildVolumeLookupScript(int driveNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(driveNumber);

        return $@"
$disk = Get-Disk -Number {driveNumber} -ErrorAction SilentlyContinue
if ($disk -and $disk.PartitionStyle -eq 'GPT') {{
    $partitions = Get-Partition -DiskNumber {driveNumber} -ErrorAction SilentlyContinue
    foreach ($part in $partitions) {{
        if ($part.DriveLetter -and $part.DriveLetter -ne '') {{
            Write-Output $part.DriveLetter
        }}
    }}
}}";
    }

    internal static string BuildVolumeMembershipScript(char volumeLetter)
    {
        if (!IsAsciiDriveLetter(volumeLetter))
        {
            throw new ArgumentOutOfRangeException(nameof(volumeLetter), volumeLetter, "Volume drive letter must be A-Z.");
        }

        var letter = char.ToUpperInvariant(volumeLetter);
        return $"$p = Get-Partition -DriveLetter '{letter}' -ErrorAction SilentlyContinue; if ($p) {{ $p.DiskNumber }}";
    }

    internal static string? ParseSingleVolumeLetter(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var letters = new HashSet<char>();
        foreach (var rawLine in output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length != 1)
            {
                return null;
            }

            var letter = char.ToUpperInvariant(line[0]);
            if (!IsAsciiDriveLetter(letter))
            {
                return null;
            }

            letters.Add(letter);
        }

        return letters.Count == 1 ? letters.First().ToString() : null;
    }

    internal static int? ParseSingleDiskNumber(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var numbers = new HashSet<int>();
        foreach (var rawLine in output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (!int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return null;
            }

            numbers.Add(number);
        }

        return numbers.Count == 1 ? numbers.First() : null;
    }

    private static bool IsAsciiDriveLetter(char value)
    {
        var upper = char.ToUpperInvariant(value);
        return upper is >= 'A' and <= 'Z';
    }

    internal async Task<string?> FindNewVolumeAsync(int driveNumber, CancellationToken cancellationToken)
    {
        if (driveNumber < 0)
        {
            return null;
        }

        try
        {
            var script = BuildVolumeLookupScript(driveNumber);
            var result = await _runInspectionCommand(
                "powershell.exe",
                new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script },
                cancellationToken);

            if (result.ExitCode != 0)
            {
                if (_logger != null && _logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(
                        "FindNewVolume PowerShell failed (exit {ExitCode}): {Error}",
                        result.ExitCode, result.StandardError);
                }

                return null;
            }

            // Only a single, unambiguous drive letter returned by the disk-scoped
            // Win32 partition query is accepted. Never scan diskpart "list volume"
            // output for RAW volumes: that could belong to another disk.
            return ParseSingleVolumeLetter(result.StandardOutput);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error finding new volume");
            return null;
        }
    }

    internal async Task<bool> VerifyVolumeBelongsToDiskAsync(
        string? volumeLetter, int driveNumber, CancellationToken cancellationToken)
    {
        if (driveNumber < 0 || string.IsNullOrWhiteSpace(volumeLetter))
        {
            return false;
        }

        var trimmed = volumeLetter.Trim();
        if (trimmed.Length != 1 || !IsAsciiDriveLetter(trimmed[0]))
        {
            return false;
        }

        try
        {
            var script = BuildVolumeMembershipScript(trimmed[0]);
            var result = await _runInspectionCommand(
                "powershell.exe",
                new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script },
                cancellationToken);

            if (result.ExitCode != 0)
            {
                return false;
            }

            return ParseSingleDiskNumber(result.StandardOutput) == driveNumber;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error verifying volume ownership before formatting.");
            return false;
        }
    }

    private static async Task<CommandExecutionResult> RunInspectionCommandAsync(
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

    /// <summary>
    /// Create file handle with exclusive access (no sharing) for raw disk operations.
    /// </summary>
    private SafeFileHandle CreateFileExclusive(string path)
    {
        return Win32DiskInterop.CreateFile(
            path,
            Win32DiskInterop.GENERIC_READ | Win32DiskInterop.GENERIC_WRITE,
            0, // No sharing - exclusive access
            IntPtr.Zero,
            Win32DiskInterop.OPEN_EXISTING,
            Win32DiskInterop.FILE_ATTRIBUTE_NORMAL | Win32DiskInterop.FILE_FLAG_WRITE_THROUGH,
            IntPtr.Zero);
    }

    private static void SeekToOffset(SafeFileHandle handle, long offset)
    {
        if (!Win32DiskInterop.SetFilePointerEx(handle.DangerousGetHandle(), offset, out var actual, 0))
            throw CreateIoException(Marshal.GetLastWin32Error(), "SetFilePointerEx");
        if (actual != offset)
            throw new IOException("The raw disk handle did not seek to the requested offset.");
    }

    private async Task<int> WriteFileAsync(SafeFileHandle handle, byte[] buffer, int bytesToWrite, long offset, CancellationToken cancellationToken)
    {
        return await WindowsSynchronousIo.RunAsync(() =>
        {
            // Each attempt uses the intended byte offset even after short/zero I/O.
            SeekToOffset(handle, offset);
            // Use GCHandle to safely pin the buffer for the duration of the write
            var bufferHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var bufferPtr = bufferHandle.AddrOfPinnedObject();
                if (!Win32DiskInterop.WriteFile(handle.DangerousGetHandle(),
                    bufferPtr,
                    (uint)bytesToWrite,
                    out var bytesWritten,
                    IntPtr.Zero))
                {
                    var error = Marshal.GetLastWin32Error();
                    // Don't throw on partial writes - return what was actually written
                    if (error == 0 && bytesWritten > 0)
                    {
                        return (int)bytesWritten;
                    }
                    throw CreateIoException(error, "WriteFile");
                }
                return (int)bytesWritten;
            }
            finally
            {
                bufferHandle.Free();
            }
        }, cancellationToken);
    }

    private async Task<int> ReadFileAsync(SafeFileHandle handle, byte[] buffer, int bytesToRead, long offset, CancellationToken cancellationToken)
    {
        return await WindowsSynchronousIo.RunAsync(() =>
        {
            // Each attempt uses the intended byte offset even after short/zero I/O.
            SeekToOffset(handle, offset);
            // Use GCHandle to safely pin the buffer for the duration of the read
            var bufferHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var bufferPtr = bufferHandle.AddrOfPinnedObject();
                if (!Win32DiskInterop.ReadFile(handle.DangerousGetHandle(),
                    bufferPtr,
                    (uint)bytesToRead,
                    out var bytesRead,
                    IntPtr.Zero))
                {
                    var error = Marshal.GetLastWin32Error();
                    // Don't throw on partial reads - return what was actually read
                    if (error == 0 && bytesRead > 0)
                    {
                        return (int)bytesRead;
                    }
                    throw CreateIoException(error, "ReadFile");
                }
                return (int)bytesRead;
            }
            finally
            {
                bufferHandle.Free();
            }
        }, cancellationToken);
    }

    private static void ReportRecovery(SanitizationRecoveryState state, long diskSize,
        Stopwatch stopwatch, IProgress<SanitizationProgress>? progress)
    {
        var sample = CreateStalledProgress(SanitizationProgressPhase.ReadVerify, "Read and verify",
            0, diskSize, 0, stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.Zero);
        sample.RecoveryState = state;
        sample.StatusDetail = SanitizationRecoveryMessages.Describe(state);
        progress?.Report(sample);
    }

    private async Task<SafeFileHandle> WaitForUsbReconnectAsync(string path, UsbReadIdentity identity,
        long diskSize, Stopwatch stopwatch, IProgress<SanitizationProgress>? progress, CancellationToken ct)
    {
        await WindowsUsbReadRecovery.WaitForCycleAsync(
            () => WindowsUsbReadRecovery.IsOriginalPathPresent(path),
            state => ReportRecovery(state, diskSize, stopwatch, progress),
            TimeSpan.FromMilliseconds(500), ct);

        // A freshly recycled disk number is not sufficient. Open read-only;
        // check the media serial and length on the exact new handle.
        for (var attempt = 0; attempt < InitialRawOpenMaxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (_settingsService != null && (await _settingsService.GetLockedDisksAsync())
                .Any(locked => string.Equals(locked, path, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("USB reconnect refused: the original path is locked.");

            SafeFileHandle? candidate = null;
            try
            {
                var descriptor = (await IoStallMonitor.ExecuteAsync(
                    token => WindowsSynchronousIo.RunAsync(() =>
                    {
                        candidate = Win32DiskInterop.CreateFile(path, Win32DiskInterop.GENERIC_READ,
                            0, IntPtr.Zero, Win32DiskInterop.OPEN_EXISTING,
                            Win32DiskInterop.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
                        return candidate.IsInvalid ? null : WindowsUsbReadRecovery.QueryDescriptor(candidate);
                    }, token),
                    (elapsed, stall) => CreateStalledProgress(SanitizationProgressPhase.ReadVerify,
                        "USB reconnect identity", 0, diskSize, 0, stopwatch.Elapsed, elapsed, stall),
                    progress, _logger, "USB reconnect identity", 0, ct,
                    operationTimeout: TimeSpan.FromSeconds(15), drainOnCancellation: true,
                    usbReadTransition: true)).Value;
                if (candidate is { IsInvalid: false })
                {
                    if (descriptor == null || !identity.Matches(descriptor.Serial, descriptor.Capacity))
                        throw new IOException("USB reconnect refused: the connected media serial or capacity does not match the original disk.");
                    ct.ThrowIfCancellationRequested();
                    var verified = candidate;
                    candidate = null;
                    return verified;
                }
            }
            finally { candidate?.Dispose(); }
            await Task.Delay(InitialRawOpenDelayMs * (attempt + 1), ct);
        }

        throw new IOException("USB reconnect failed: the original disk is not available for exclusive read verification.");
    }

    private async Task<int> ExecuteIoWithUsbRecoveryAsync(
        Func<Task<int>> ioOperation,
        string phase,
        long offsetBytes,
        IProgress<SanitizationProgress>? progress,
        SanitizationPhaseResult result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ioOperation);

        var maxRetries = await GetUsbRecoveryMaxRetriesAsync(cancellationToken);

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await ioOperation();
            }
            catch (IOException ex) when (IsUsbCommunicationIssue(ex) && attempt < maxRetries)
            {
                result.ErrorDetails.Add(new SanitizationErrorDetail
                {
                    Phase = phase,
                    ErrorCode = "USB_COMM_RETRY",
                    Message = "Detekován problém USB komunikace, opakuji operaci na původním otevřeném zařízení.",
                    Details = ex.Message,
                    OffsetBytes = offsetBytes
                });

                progress?.Report(new SanitizationProgress
                {
                    Phase = "USB recovery",
                    ProgressPercent = 0,
                    StatusDetail = $"{phase} offset {offsetBytes:#,0}: pokus {attempt + 1}/{maxRetries} - {ex.Message}"
                });

                _logger?.LogWarning(ex,
                    "Transient USB communication issue during {Phase} at offset {Offset}. Attempt {Attempt}/{Max}.",
                    phase, offsetBytes, attempt + 1, maxRetries);

                // Never toggle a disk offline/online by a recyclable disk number.
                // Retry only the existing handle; a removed device must fail safely.
                await Task.Delay(300, cancellationToken);
            }
            catch (IOException ex) when (IsUsbCommunicationIssue(ex))
            {
                progress?.Report(new SanitizationProgress
                {
                    Phase = "USB recovery",
                    ProgressPercent = 0,
                    StatusDetail = $"{phase} offset {offsetBytes:#,0}: vyčerpány retry pokusy - {ex.Message}"
                });
                throw;
            }
        }
    }

    /// <summary>
    /// Gets configured max retries for USB communication recovery.
    /// </summary>
    private async Task<int> GetUsbRecoveryMaxRetriesAsync(CancellationToken cancellationToken)
    {
        if (_settingsService == null)
        {
            return DefaultUsbRecoveryMaxRetries;
        }

        try
        {
            var configured = await _settingsService.GetUsbRecoveryRetryCountAsync();
            return Math.Clamp(configured, 0, 10);
        }
        catch (InvalidOperationException)
        {
            return DefaultUsbRecoveryMaxRetries;
        }
    }

    private static bool IsUsbCommunicationIssue(IOException ex)
    {
        var win32 = ex.InnerException is Win32Exception native ? native.NativeErrorCode : ex.HResult & 0xFFFF;
        return win32 is 23 or 31 or 64 or 1117 or 121;
    }

    private static IOException CreateIoException(int win32Error, string operation)
    {
        var message = $"{operation} selhal: {GetWin32ErrorMessage(win32Error)} (Win32: {win32Error}).";
        return new IOException(message, new Win32Exception(win32Error));
    }

    /// <summary>
    /// Convert Win32 error code to human-readable message.
    /// </summary>
    private static string GetWin32ErrorMessage(int errorCode)
    {
        return errorCode switch
        {
            5 => "Přístup odepřen (ACCESS_DENIED) - spusťte jako správce",
            32 => "Soubor je používán jiným procesem (SHARING_VIOLATION)",
            87 => "Neplatný parametr",
            23 => "Datová chyba (cyklická redundance - CRC)",
            31 => "Zařízení nefunguje správně",
            64 => "Síťové/jádrové spojení bylo přerušeno",
            121 => "Vypršel časový limit I/O (semaphore timeout)",
            1117 => "Požadavek nebyl proveden",
            _ => $"Chyba kód: {errorCode}"
        };
    }

    /// <summary>Windows post-test formatting is restricted to GPT/NTFS.</summary>
    public Task<IReadOnlyList<string>> GetSupportedFileSystemsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>(new[] { "NTFS" });
    }

    public Task<SanitizationResult> CreatePartitionWithFileSystemAsync(
        string devicePath,
        string fileSystem,
        string volumeLabel = "SCCM",
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget = null)
    {
        if (!string.Equals(fileSystem, "NTFS", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new SanitizationResult { ErrorMessage = "Windows supports NTFS only." });

        return CreatePartitionAsync(devicePath, volumeLabel, true, progress, cancellationToken, expectedTarget);
    }

    /// <summary>
    /// Create a GPT partition on the device and optionally format it.
    /// Does NOT write zeros or verify — only creates partition structure.
    /// </summary>
    public async Task<SanitizationResult> CreatePartitionAsync(
        string devicePath,
        string volumeLabel = "SCCM",
        bool format = true,
        IProgress<SanitizationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget = null)
    {
        var result = new SanitizationResult();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            if (!TryNormalizeVolumeLabel(volumeLabel, out volumeLabel, out var labelError))
            {
                result.ErrorMessage = labelError;
                return result;
            }

            // Phase 1: Verify administrator privileges
            progress?.Report(new SanitizationProgress
            {
                Phase = "Kontrola oprávnění",
                ProgressPercent = 0
            });

            if (!await VerifyAdministratorPrivilegesAsync())
            {
                result.ErrorMessage = "Vytvoření oddílu vyžaduje správcovská práva. Spusťte aplikaci jako správce.";
                return result;
            }

            var expectedError = await ValidateExpectedTargetAsync(devicePath, expectedTarget, cancellationToken);
            if (expectedError != null)
            {
                result.ErrorMessage = expectedError;
                return result;
            }

            var parsedDriveNumber = ParsePhysicalDriveNumber(devicePath);
            if (parsedDriveNumber == null)
            {
                result.ErrorMessage = $"Neplatná cesta fyzického disku: {devicePath}";
                return result;
            }
            var driveNumber = parsedDriveNumber.Value.ToString(CultureInfo.InvariantCulture);

            // Phase 2: Dismount all volumes on the disk
            progress?.Report(new SanitizationProgress
            {
                Phase = "Odpojování svazků",
                ProgressPercent = 0
            });

            var dismountResult = await DismountAllVolumesAsync(driveNumber, cancellationToken);
            result.ErrorDetails.AddRange(dismountResult.ErrorDetails);
            if (!dismountResult.Success)
            {
                result.ErrorMessage = dismountResult.ErrorMessage;
                return result;
            }

            // Phase 3: Create GPT partition
            progress?.Report(new SanitizationProgress
            {
                Phase = "Vytváření GPT oddílu",
                ProgressPercent = 50
            });

            var partitionResult = await CreateGptPartitionAsync(devicePath, cancellationToken, format, volumeLabel);
            result.ErrorDetails.AddRange(partitionResult.ErrorDetails);
            if (!partitionResult.Success)
            {
                result.ErrorMessage = partitionResult.ErrorMessage;
                return result;
            }
            result.PartitionCreated = true;
            result.Formatted = partitionResult.PartitionFormatted;
            if (result.Formatted)
            {
                result.FileSystem = "NTFS";
                result.VolumeLabel = volumeLabel;
            }

            // Phase 4: Format NTFS (only if not already formatted by diskpart)
            if (format && !result.Formatted)
            {
                progress?.Report(new SanitizationProgress
                {
                    Phase = "Formátování NTFS",
                    ProgressPercent = 80
                });

                var formatResult = await FormatNtfsAsync(devicePath, volumeLabel, cancellationToken);
                result.ErrorDetails.AddRange(formatResult.ErrorDetails);
                if (!formatResult.Success)
                {
                    _logger?.LogWarning("Formatting failed, but partition was created: {Error}", formatResult.ErrorMessage);
                    result.ErrorMessage = formatResult.ErrorMessage;
                    return result;
                }
                result.Formatted = true;
                result.FileSystem = "NTFS";
                result.VolumeLabel = volumeLabel;
            }

            result.Success = true;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            if (_logger != null && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Partition created successfully for {DevicePath}. Duration: {Duration}",
                    devicePath, result.Duration);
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
        public bool Reopened { get; set; }
        public bool PartitionFormatted { get; set; } // Whether partition was created AND formatted
        public List<SanitizationErrorDetail> ErrorDetails { get; } = new();
    }
 }
