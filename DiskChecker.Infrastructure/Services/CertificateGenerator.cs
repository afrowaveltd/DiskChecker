using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace DiskChecker.Infrastructure.Services;

/// <summary>
/// Cross-platform service for generating disk certificates and PDFs using SkiaSharp.
/// Works on Windows, Linux, and macOS without native dependencies.
/// </summary>
public partial class CertificateGenerator : ICertificateGenerator
{
    private readonly ILogger<CertificateGenerator>? _logger;
    private readonly ISettingsService? _settingsService;
    private readonly ILocaleProvider? _locale;

    // Chart rendering constants
    private const int MaxChartPoints = 512;
    // Certificate PDF profiles are intentionally compact; live test charts use a separate budget.
    private const int CertificateChartPoints = 512;

    // Certificate JPEG dimensions (A4 at 150 DPI, extended for all content)
    private const int CertWidth = 1240;
    private const int CertHeight = 2400;


    // Font family fallback chain (cross-platform)
    private const string FontSansSerif = "DejaVu Sans";
    private const string FontSansSerifFallback = "Noto Sans";
    private const string FontSansSerifSystem = "Arial";

    public CertificateGenerator(ILogger<CertificateGenerator>? logger = null, ISettingsService? settingsService = null, ILocaleProvider? locale = null)
    {
        _logger = logger;
        _settingsService = settingsService;
        _locale = locale;
    }

    /// <summary>
    /// Resolves the persisted destination without blocking: called from async export paths
    /// so a slow settings provider can never deadlock construction or UI threads.
    /// </summary>
    private async Task<string> ResolveCertificateBasePathAsync()
    {
        if (_settingsService != null)
        {
            var customPath = await _settingsService.GetCertificatePathAsync().ConfigureAwait(false);
            // Never silently fall back to the elevated account's profile when the configured
            // destination is temporarily missing or inaccessible. Export should fail explicitly.
            if (!string.IsNullOrWhiteSpace(customPath))
                return customPath;
        }

        // A fresh user profile has no DiskChecker folder yet. Only create the
        // application-owned default. Explicit destinations must already exist.
        var defaultPath = GetDefaultCertificateBasePath();
        Directory.CreateDirectory(defaultPath);
        return defaultPath;
    }

    private static string GetDefaultCertificateBasePath()
    {
        // When the GUI is started via sudo, .NET resolves ApplicationData to
        // /root/.config.  That makes generated PDFs invisible/inaccessible for
        // the desktop user and xdg-open then tries to open a file from /root.
        // Certificates are user-facing documents, so store them under the
        // original sudo user's home instead.
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var sudoUser = Environment.GetEnvironmentVariable("SUDO_USER");
            if (string.IsNullOrWhiteSpace(sudoUser))
                sudoUser = Environment.GetEnvironmentVariable("PKEXEC_UID"); // polkit GUI launch
            if (!string.IsNullOrWhiteSpace(sudoUser) && !string.Equals(sudoUser, "root", StringComparison.OrdinalIgnoreCase))
            {
                var home = GetOriginalUserHome(sudoUser);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var documents = Path.Combine(home, "Documents");
                    if (!Directory.Exists(documents))
                    {
                        var localizedDocuments = Path.Combine(home, "Dokumenty");
                        documents = Directory.Exists(localizedDocuments) ? localizedDocuments : home;
                    }

                    return Path.Combine(documents, "DiskChecker");
                }
            }
        }

        // An empty ApplicationData folder (sandboxed or stripped environments) would
        // otherwise produce a path relative to the current directory and scatter the
        // Certificates/Labels/ChartCache folders wherever the process happens to run.
        var applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(applicationData))
        {
            applicationData = Path.Combine(Path.GetTempPath(), "DiskChecker-Certificates");
        }

        return Path.Combine(applicationData, "DiskChecker");
    }

    private static string? GetOriginalUserHome(string sudoUser)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "getent",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("passwd");
            startInfo.ArgumentList.Add(sudoUser);
            using var process = Process.Start(startInfo);

            if (process != null)
            {
                var output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit(1000);
                var parts = output.Split(':');
                if (parts.Length >= 6 && Directory.Exists(parts[5]))
                    return parts[5];
            }
        }
        catch
        {
            // Fall back below.
        }

        var fallback = Path.Combine("/home", sudoUser);
        return Directory.Exists(fallback) ? fallback : null;
    }

    private static void TryAssignOwnershipToSudoUser(string path)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || string.IsNullOrWhiteSpace(path) || !File.Exists(path) && !Directory.Exists(path))
            return;

        var uid = Environment.GetEnvironmentVariable("SUDO_UID");
        var gid = Environment.GetEnvironmentVariable("SUDO_GID");
        if (string.IsNullOrWhiteSpace(uid))
            uid = Environment.GetEnvironmentVariable("PKEXEC_UID"); // Desktop launcher through polkit.
        if (!uint.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var ownerUid) || ownerUid == 0)
            return;
        if (!string.IsNullOrWhiteSpace(gid) &&
            !uint.TryParse(gid, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            gid = null;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "chown",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            // chown to the invoking user. With pkexec only UID is supplied;
            // ownership is enough to make the generated PDF readable to the tester.
            startInfo.ArgumentList.Add(string.IsNullOrWhiteSpace(gid) ? uid! : $"{uid}:{gid}");
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add(path);
            using var process = Process.Start(startInfo);
            process?.WaitForExit(1000);
        }
        catch
        {
            // Best effort only. If chown is unavailable, root can still write the
            // file and the app will report the full path to the user.
        }
    }

    // ──────────────────────────────────────────────
    //  Certificate generation
    // ──────────────────────────────────────────────

    public Task<DiskCertificate> GenerateCertificateAsync(TestSession session, DiskCard diskCard)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(diskCard);

        return Task.Run(() =>
        {
            // Deserialize SMART data from JSON when the navigation properties were
            // not loaded (e.g. by GetTestSessionWithoutSamplesAsync). This ensures
            // certificate grading has access to real SMART values even when the
            // full object graph wasn't fetched from the database.
            if (session.SmartBefore == null && !string.IsNullOrWhiteSpace(session.SmartBeforeJson))
            {
                try { session.SmartBefore = JsonSerializer.Deserialize<SmartaData>(session.SmartBeforeJson); } catch { /* ignore malformed JSON */ }
            }
            if (session.SmartAfter == null && !string.IsNullOrWhiteSpace(session.SmartAfterJson))
            {
                try { session.SmartAfter = JsonSerializer.Deserialize<SmartaData>(session.SmartAfterJson); } catch { /* ignore malformed JSON */ }
            }

            var reallocatedSectors = session.SmartAfter?.ReallocatedSectorCount ?? session.SmartBefore?.ReallocatedSectorCount
                ?? GetSmartAttributeValue(session, 5) ?? 0;
            var pendingSectors = session.SmartAfter?.PendingSectorCount ?? session.SmartBefore?.PendingSectorCount
                ?? GetSmartAttributeValue(session, 197) ?? 0;
            var powerOnHours = session.SmartAfter?.PowerOnHours ?? session.SmartBefore?.PowerOnHours ?? diskCard.PowerOnHours ?? 0;
            var powerCycles = session.SmartAfter?.PowerCycleCount ?? session.SmartBefore?.PowerCycleCount ?? diskCard.PowerCycleCount ?? 0;

            // Do not clone full sample collections here. Large sanitization runs can contain
            // millions of samples; duplicating them for certificate generation was the
            // main source of OutOfMemoryException. Aggregates are calculated in one pass
            // from the original collection (or taken from persisted session aggregates),
            // while chart profiles are downsampled to a small representative set below.
            var writeStats = CalculateSpeedStats(session.WriteSamples);
            var readStats = CalculateSpeedStats(session.ReadSamples);

            var avgWriteSpeed = session.AverageWriteSpeedMBps > 0
                ? session.AverageWriteSpeedMBps
                : writeStats.Average;
            var maxWriteSpeed = session.MaxWriteSpeedMBps > 0
                ? session.MaxWriteSpeedMBps
                : writeStats.Maximum;
            var avgReadSpeed = session.AverageReadSpeedMBps > 0
                ? session.AverageReadSpeedMBps
                : readStats.Average;
            var maxReadSpeed = session.MaxReadSpeedMBps > 0
                ? session.MaxReadSpeedMBps
                : readStats.Maximum;

            var errorCount = session.Errors?.Count ?? 0;
            if (errorCount == 0)
                errorCount = Math.Max(0, session.WriteErrors) + Math.Max(0, session.ReadErrors) + Math.Max(0, session.VerificationErrors);

            var calculated = CalculateGradeForDevice(session, diskCard);
            var grade = SelectWorseGrade(session.Grade, calculated.grade);
            var score = session.Score > 0 ? Math.Min(session.Score, calculated.score) : calculated.score;

            var failureClassification = ClassifyTestCompletion(session);
            var isSmartOnlyDiagnostic = IsSmartOnlyDiagnostic(session);
            if (failureClassification.IsDeviceFailure)
            {
                grade = "F";
                score = 0;
            }
            else if (failureClassification.IsUserCancelled)
            {
                grade = SelectWorseGrade(grade, "D");
                score = Math.Min(score, 55);
            }

            var recommended = IsRecommendedForUse(session, grade, score);
            var recommendationNotes = GenerateRecommendation(session, grade, score, recommended);
            var certificateNotes = BuildCertificateNotes(session, failureClassification);
            var healthStatus = failureClassification.IsDeviceFailure
                ? HealthAssessment.Critical.ToString()
                : failureClassification.IsUserCancelled
                    ? HealthAssessment.Unknown.ToString()
                    : session.HealthAssessment.ToString();

            var certificate = new DiskCertificate
            {
                DiskCardId = diskCard.Id,
                TestSessionId = session.Id,
                GeneratedAt = DateTime.UtcNow,
                GeneratedBy = Environment.UserName,
                DiskModel = diskCard.ModelName,
                SerialNumber = ResolveDisplaySerial(session.SmartBefore?.SerialNumber, diskCard.SerialNumber),
                Capacity = FormatCapacity(diskCard.Capacity),
                DiskType = DrivePerformanceProfile.ResolveMedia(diskCard.DiskType, diskCard.ModelName, diskCard.InterfaceType, session.SmartBefore),
                Firmware = diskCard.FirmwareVersion,
                Interface = diskCard.InterfaceType,
                TestType = isSmartOnlyDiagnostic ? "SMART-only" : session.TestType.ToString(),
                TestDuration = session.Duration,
                ErrorCount = errorCount,
                AvgWriteSpeed = avgWriteSpeed,
                MaxWriteSpeed = maxWriteSpeed,
                AvgReadSpeed = avgReadSpeed,
                MaxReadSpeed = maxReadSpeed,
                TemperatureRange = session.StartTemperature.HasValue && session.MaxTemperature.HasValue
                    ? $"{session.StartTemperature.Value}°C - {session.MaxTemperature.Value}°C"
                    : "N/A",
                SmartPassed = (session.SmartBefore?.IsHealthy ?? true) && (session.SmartAfter?.IsHealthy ?? true) && (session.SmartBefore != null || session.SmartAfter != null || (reallocatedSectors == 0 && pendingSectors == 0)),
                PowerOnHours = powerOnHours,
                PowerCycles = powerCycles,
                ReallocatedSectors = reallocatedSectors,
                PendingSectors = pendingSectors,
                SanitizationPerformed = session.TestType == TestType.Sanitization,
                SanitizationMethod = session.TestType == TestType.Sanitization ? "Zero-fill" : null,
                // A read-only scan never verifies a destructive zero-fill operation.
                DataVerified = session.TestType is TestType.Sanitization or TestType.AbsoluteDestructive
                    && !failureClassification.IsDeviceFailure
                    && session.Result == TestResult.Pass
                    && session.VerificationErrors == 0,
                PartitionScheme = session.PartitionScheme,
                FileSystem = session.FileSystem,
                VolumeLabel = session.VolumeLabel,
                Status = CertificateStatus.Active,
                Recommended = recommended,
                RecommendationNotes = recommendationNotes,
                Notes = certificateNotes,
                ChartImagePath = session.ChartImagePath
            };

            certificate.WriteProfilePoints = DownsampleSpeedSamples(session.WriteSamples, CertificateChartPoints);
            certificate.ReadProfilePoints = DownsampleSpeedSamples(session.ReadSamples, CertificateChartPoints);
            certificate.TemperatureProfilePoints = DownsampleTemperatures(session.TemperatureSamples ?? new List<TemperatureSample>(), CertificateChartPoints);
            certificate.StallProfilePoints = DownsampleStalls(session.WriteSamples ?? new List<SpeedSample>(), session.ReadSamples ?? new List<SpeedSample>(), CertificateChartPoints);

            certificate.Grade = grade;
            certificate.Score = score;
            certificate.HealthStatus = healthStatus;

            PopulateAdvancedTestMetrics(certificate, session);

            if (session.SmartBefore?.Attributes != null)
            {
                foreach (var attr in session.SmartBefore.Attributes)
                {
                    if (IsCriticalAttribute(attr.Id))
                    {
                        certificate.SmartAttributes.Add(new SmartAttributeSummary
                        {
                            // Id is a database-generated primary key — leave it as 0.
                            // attr.Id (e.g. 5, 197, 198) is the SMART attribute ID,
                            // not the entity primary key. Setting it here caused
                            // EF Core tracking conflicts when multiple certificates
                            // had SmartAttributes with the same SMART attribute IDs.
                            Name = attr.Name,
                            Value = attr.RawValue.ToString(),
                            Status = attr.IsOk ? "OK" : "Warning",
                            IsCritical = true
                        });
                    }
                }
            }

            return certificate;
        });
    }

    // ──────────────────────────────────────────────
    //  PDF generation (SkiaSharp → JPEG → PDF)
    // ──────────────────────────────────────────────

    public async Task<string> GeneratePdfAsync(DiskCertificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        // Reject unrelated measurements before assigning a number or touching the output folder.
        if (certificate.PairedCertificate is { } paired &&
            (paired.DiskCardId != certificate.DiskCardId ||
             paired.TestSessionId == certificate.TestSessionId))
        {
            throw new InvalidOperationException(
                "Combined certificate requires two distinct sessions belonging to the same disk.");
        }

        if (string.IsNullOrWhiteSpace(certificate.CertificateNumber))
            certificate.CertificateNumber = $"TMP-{DateTime.UtcNow:yyyyMMddHHmmss}";

        // Resolve per export: the user can change the folder while the application is running.
        // A singleton generator must not retain the old administrator-profile destination.
        var certificateRoot = await ResolveCertificateBasePathAsync().ConfigureAwait(false);
        if (!Directory.Exists(certificateRoot))
            throw new DirectoryNotFoundException($"Certificate destination is unavailable: {certificateRoot}");
        var certificatesDirectory = Path.Combine(certificateRoot, "Certificates");
        Directory.CreateDirectory(certificatesDirectory);
        TryAssignOwnershipToSudoUser(certificatesDirectory);

        var safeSerial = SanitizeFileName(certificate.SerialNumber ?? "NOSN");
        var datePart = certificate.GeneratedAt.ToString("yyyyMMdd");
        var baseName = $"{safeSerial}_{datePart}";
        var index = 1;
        string fileName;
        do
        {
            fileName = $"{baseName}_{index}.pdf";
            index++;
        } while (File.Exists(Path.Combine(certificatesDirectory, fileName)));

        var filePath = Path.Combine(certificatesDirectory, fileName);

        var report = await ResolveReportTextAsync();
        byte[] pdfBytes = await Task.Run(() => CertificatePdfPageRenderer.CreatePdf(certificate, report));
        await File.WriteAllBytesAsync(filePath, pdfBytes);
        TryAssignOwnershipToSudoUser(filePath);

        if (_logger?.IsEnabled(LogLevel.Information) == true)
            _logger.LogInformation("Certificate PDF saved: {Path}", filePath);
        return filePath;
    }

    /// <summary>
    /// Export selected, independent test certificates into one multi-page PDF.
    /// Never create a fictitious aggregate score or modify stored records.
    /// </summary>
    public async Task<string> GenerateCombinedPdfAsync(IReadOnlyList<DiskCertificate> certificates)
    {
        CombinedCertificatePolicy.Validate(certificates);
        var root = await ResolveCertificateBasePathAsync().ConfigureAwait(false);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Certificate destination is unavailable: {root}");

        var folder = Path.Combine(root, "Certificates");
        Directory.CreateDirectory(folder);
        TryAssignOwnershipToSudoUser(folder);

        var serial = SanitizeFileName(certificates[0].SerialNumber ?? "NOSN");
        string name = $"{serial}_{DateTime.UtcNow:yyyyMMdd}_COMBINED";
        int index = 1;
        string filePath;
        do
        {
            filePath = Path.Combine(folder, $"{name}_{index++}.pdf");
        } while (File.Exists(filePath));

        // The renderer checks 2-3 parts, disk-card ID, distinct session ID
        // and test category before writing the document.
        var report = await ResolveReportTextAsync();
        byte[] pdf = await Task.Run(() => CertificatePdfPageRenderer.CreateBundlePdf(certificates, report));
        await File.WriteAllBytesAsync(filePath, pdf);
        TryAssignOwnershipToSudoUser(filePath);
        if (_logger?.IsEnabled(LogLevel.Information) == true)
            _logger.LogInformation("Combined {Count}-test certificate saved: {Path}",
                certificates.Count, filePath);
        return filePath;
    }


    // ──────────────────────────────────────────────

    public async Task<byte[]> GeneratePreviewAsync(DiskCertificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var report = await ResolveReportTextAsync();
        return await Task.Run(() => CertificatePdfPageRenderer.CreatePreview(certificate, report));
    }

    private async Task<CertificateReportText> ResolveReportTextAsync()
    {
        string? preference = _settingsService == null ? null : await _settingsService.GetReportLanguageAsync();
        string? appLanguage = _settingsService == null ? null : await _settingsService.GetLanguageAsync();
        return CertificateReportText.Resolve(preference, appLanguage);
    }
}
