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
public class CertificateGenerator : ICertificateGenerator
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

        return GetDefaultCertificateBasePath();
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

        // Single A4 page with real searchable/selectable text and vector charts.
        // Combined certificates keep two independently graded tests on that page.
        if (certificate.PairedCertificate is { } paired &&
            (paired.DiskCardId != certificate.DiskCardId ||
             paired.TestSessionId == certificate.TestSessionId))
        {
            throw new InvalidOperationException(
                "Combined certificate requires two distinct sessions belonging to the same disk.");
        }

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

    /// <summary>
    /// Renders the certificate as a JPEG using SkiaSharp (cross-platform).
    /// </summary>
    private Task<byte[]> RenderCertificateJpegAsync(DiskCertificate cert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cert);

        return Task.Run(() =>
        {
            using var surface = SKSurface.Create(new SKImageInfo(CertWidth, CertHeight));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            cancellationToken.ThrowIfCancellationRequested();

            // Resolve fonts with fallback chain
            using var titleFont = ResolveFont(38, bold: true);
            using var sectionFont = ResolveFont(20, bold: true);
            using var labelFont = ResolveFont(20, bold: true);
            using var valueFont = ResolveFont(16, bold: false);
            using var gradeFont = ResolveFont(120, bold: true);
            using var scoreFont = ResolveFont(24, bold: true);
            using var smallFont = ResolveFont(14, bold: false);
            using var chartLabelFont = ResolveFont(13, bold: false);

            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var mutedPaint = new SKPaint { Color = new SKColor(80, 80, 80), IsAntialias = true };
            using var accentPaint = new SKPaint { Color = new SKColor(15, 76, 129), IsAntialias = true };
            using var panelPaint = new SKPaint { Color = new SKColor(246, 248, 251), IsAntialias = true, Style = SKPaintStyle.Fill };
            using var borderPaint = new SKPaint { Color = new SKColor(210, 215, 223), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f };
            using var writePen = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3f, StrokeCap = SKStrokeCap.Round };
            using var readPen = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3f, StrokeCap = SKStrokeCap.Round };
            using var axisPen = new SKPaint { Color = new SKColor(203, 213, 225), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };

            var gradeColor = GetGradeColor(cert.Grade);
            using var gradePaint = new SKPaint { Color = gradeColor, IsAntialias = true };
            using var gradeStrokePaint = new SKPaint { Color = gradeColor, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6f };

            // Border
            canvas.DrawRect(20, 20, CertWidth - 40, CertHeight - 40, borderPaint);

            // Title
            DrawText(canvas, _locale?.GetString("CertificatePdf.Title", "CERTIFIKÁT KVALITY DISKU") ?? "CERTIFIKÁT KVALITY DISKU", 48, 42, titleFont, accentPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.Subtitle", "DiskChecker – Profesionální diagnóza disků") ?? "DiskChecker – Profesionální diagnóza disků", 52, 98, smallFont, mutedPaint);

            // Info panel
            float y = 140;
            canvas.DrawRect(48, y, 760, 300, panelPaint);
            canvas.DrawRect(48, y, 760, 300, borderPaint);

            void DrawLine(string label, string value, int row)
            {
                float yy = y + 18 + row * 34;
                DrawText(canvas, label, 64, yy, labelFont, textPaint);
                float labelWidth = labelFont.MeasureText(label);
                DrawText(canvas, value, 64 + labelWidth + 12, yy, valueFont, textPaint);
            }

            DrawLine(_locale?.GetString("CertificatePdf.Model", "Model:") ?? "Model:", cert.DiskModel, 0);
            DrawLine(_locale?.GetString("CertificatePdf.SerialNumber", "Sériové číslo:") ?? "Sériové číslo:", cert.SerialNumber, 1);
            DrawLine(_locale?.GetString("CertificatePdf.Capacity", "Kapacita:") ?? "Kapacita:", cert.Capacity, 2);
            DrawLine(_locale?.GetString("CertificatePdf.DiskType", "Typ disku:") ?? "Typ disku:", cert.DiskType, 3);
            DrawLine(_locale?.GetString("CertificatePdf.PowerOnHours", "Provozní hodiny:") ?? "Provozní hodiny:", cert.PowerOnHours > 0 ? cert.PowerOnHours.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A", 4);
            DrawLine(_locale?.GetString("CertificatePdf.PowerCycles", "Počet startů:") ?? "Počet startů:", cert.PowerCycles > 0 ? cert.PowerCycles.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A", 5);
            DrawLine(_locale?.GetString("CertificatePdf.CertificateNumber", "Číslo certifikátu:") ?? "Číslo certifikátu:", cert.CertificateNumber, 6);
            DrawLine(_locale?.GetString("CertificatePdf.GeneratedAt", "Vygenerováno:") ?? "Vygenerováno:", cert.GeneratedAt.ToString("dd.MM.yyyy HH:mm"), 7);

            // Grade seal
            canvas.DrawRect(838, y, 350, 300, panelPaint);
            canvas.DrawRect(838, y, 350, 300, borderPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.FinalGrade", "KONEČNÁ ZNÁMKA") ?? "KONEČNÁ ZNÁMKA", 926, y + 18, labelFont, textPaint);

            const float sealSize = 150f;
            float sealX = 943f;
            float sealY = y + 78f;

            var gradeText = cert.Grade;
            float gradeTextWidth = gradeFont.MeasureText(gradeText);
            float gradeX = sealX + (sealSize - gradeTextWidth) / 2f;
            // Center vertically: DrawText adds font.Size, so we subtract it here
            // to place baseline correctly for visual centering
            float gradeY = sealY + (sealSize - gradeFont.Size) / 2f;
            DrawText(canvas, gradeText, gradeX, gradeY, gradeFont, gradePaint);

            var scoreText = string.Format(_locale?.GetString("CertificatePdf.Score", "Skóre: {0:F0}/100") ?? "Skóre: {0:F0}/100", cert.Score);
            float scoreWidth = scoreFont.MeasureText(scoreText);
            DrawText(canvas, scoreText, sealX + (sealSize - scoreWidth) / 2f, sealY + sealSize + 8f, scoreFont, textPaint);

            cancellationToken.ThrowIfCancellationRequested();

            // Test results
            y += 330;
            DrawText(canvas, _locale?.GetString("CertificatePdf.TestResults", "Výsledky testu") ?? "Výsledky testu", 48, y, sectionFont, accentPaint);
            y += 34;

            var isSanitizationTest = cert.SanitizationPerformed
                || string.Equals(cert.TestType, TestType.Sanitization.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(cert.TestType, TestType.AbsoluteDestructive.ToString(), StringComparison.OrdinalIgnoreCase);
            var isSeekTest = cert.SeekAvgLatencyMs.HasValue
                || !string.IsNullOrWhiteSpace(cert.SeekTestSummary)
                || string.Equals(cert.TestType, TestType.Seek.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(cert.TestType, TestType.AbsoluteDestructive.ToString(), StringComparison.OrdinalIgnoreCase);
            var testResultsHeight = isSanitizationTest || isSeekTest ? 250 : 170;
            var notAvailableText = _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A";

            canvas.DrawRect(48, y, CertWidth - 96, testResultsHeight, panelPaint);
            canvas.DrawRect(48, y, CertWidth - 96, testResultsHeight, borderPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.TestType", "Typ: {0}") ?? "Typ: {0}", cert.TestType), 64, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.TestDuration", "Doba: {0}") ?? "Doba: {0}", cert.TestDuration.ToString(@"hh\:mm\:ss")), 64, y + 46, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.ErrorCount", "Chyby: {0}") ?? "Chyby: {0}", cert.ErrorCount), 64, y + 76, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.TemperatureRange", "Teplota: {0}") ?? "Teplota: {0}", cert.TemperatureRange), 64, y + 106, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.AvgWriteSpeed", "Průměrný zápis: {0} MB/s") ?? "Průměrný zápis: {0} MB/s", FormatSpeedForPdf(cert.AvgWriteSpeed, notAvailableText)), 520, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.AvgReadSpeed", "Průměrné čtení: {0} MB/s") ?? "Průměrné čtení: {0} MB/s", FormatSpeedForPdf(cert.AvgReadSpeed, notAvailableText)), 520, y + 46, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.HealthStatus", "Stav: {0}") ?? "Stav: {0}", cert.HealthStatus), 520, y + 76, valueFont, textPaint);

            if (isSanitizationTest)
            {
                var verificationText = cert.DataVerified
                    ? _locale?.GetString("CertificatePdf.Yes", "Ano") ?? "Ano"
                    : _locale?.GetString("CertificatePdf.No", "Ne") ?? "Ne";

                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SanitizationMethod", "Metoda sanitizace: {0}") ?? "Metoda sanitizace: {0}", string.IsNullOrWhiteSpace(cert.SanitizationMethod) ? notAvailableText : cert.SanitizationMethod), 64, y + 136, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.DataVerified", "Verifikace dat: {0}") ?? "Verifikace dat: {0}", verificationText), 64, y + 166, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.PartitionScheme", "Schéma oddílů: {0}") ?? "Schéma oddílů: {0}", string.IsNullOrWhiteSpace(cert.PartitionScheme) ? notAvailableText : cert.PartitionScheme), 64, y + 196, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.FileSystem", "Souborový systém: {0}") ?? "Souborový systém: {0}", string.IsNullOrWhiteSpace(cert.FileSystem) ? notAvailableText : cert.FileSystem), 520, y + 136, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.VolumeLabel", "Název svazku: {0}") ?? "Název svazku: {0}", string.IsNullOrWhiteSpace(cert.VolumeLabel) ? notAvailableText : cert.VolumeLabel), 520, y + 166, valueFont, textPaint);
            }

            if (isSeekTest)
            {
                var seekY = isSanitizationTest ? y + 196 : y + 136;
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SeekAvgLatency", "Průměrná seek latence: {0} ms") ?? "Průměrná seek latence: {0} ms", cert.SeekAvgLatencyMs.HasValue ? cert.SeekAvgLatencyMs.Value.ToString("F2", CultureInfo.InvariantCulture) : notAvailableText), 520, seekY, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SeekP95Latency", "P95 seek latence: {0} ms") ?? "P95 seek latence: {0} ms", cert.SeekP95LatencyMs.HasValue ? cert.SeekP95LatencyMs.Value.ToString("F2", CultureInfo.InvariantCulture) : notAvailableText), 520, seekY + 30, valueFont, textPaint);
                if (!isSanitizationTest && !string.IsNullOrWhiteSpace(cert.SeekTestSummary))
                    DrawTextWrapped(canvas, cert.SeekTestSummary, 64, y + 166, 430, 60, smallFont, textPaint);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // SMART summary
            y += testResultsHeight + 20;
            DrawText(canvas, _locale?.GetString("CertificatePdf.SmartSummary", "SMART souhrn") ?? "SMART souhrn", 48, y, sectionFont, accentPaint);
            y += 34;
            canvas.DrawRect(48, y, CertWidth - 96, 190, panelPaint);
            canvas.DrawRect(48, y, CertWidth - 96, 190, borderPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartPowerOnHours", "Provozní hodiny: {0}") ?? "Provozní hodiny: {0}", cert.PowerOnHours > 0 ? cert.PowerOnHours.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A"), 64, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartPowerCycles", "Počet startů: {0}") ?? "Počet startů: {0}", cert.PowerCycles > 0 ? cert.PowerCycles.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A"), 64, y + 44, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartReallocatedSectors", "Realokované sektory: {0}") ?? "Realokované sektory: {0}", cert.ReallocatedSectors), 520, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartPendingSectors", "Čekající sektory: {0}") ?? "Čekající sektory: {0}", cert.PendingSectors), 520, y + 44, valueFont, textPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeLegend", "Legenda známek:") ?? "Legenda známek:", 64, y + 82, valueFont, accentPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeAB", "A = výborný stav | B = velmi dobrý stav") ?? "A = výborný stav | B = velmi dobrý stav", 64, y + 110, smallFont, textPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeCD", "C = dobrý stav | D = opotřebený disk") ?? "C = dobrý stav | D = opotřebený disk", 64, y + 132, smallFont, textPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeEF", "E = rizikový disk | F = kritický / vadný") ?? "E = rizikový disk | F = kritický / vadný", 64, y + 154, smallFont, textPaint);

            cancellationToken.ThrowIfCancellationRequested();

            // Performance chart(s)
            y += 220;
            var isSeekChart = cert.SeekLatencyPoints.Count > 0;
            var (writePoints, readPoints) = GetProfilePointsForChart(cert);
            var hasSpeedData = writePoints.Count > 0 || readPoints.Count > 0;
            var hasBothCharts = isSeekChart && hasSpeedData;

            float chartX = 72f;
            float chartW = CertWidth - 160f;

            if (hasBothCharts)
            {
                // Dual-chart layout for AbsoluteDestructive tests:
                // Top: Sanitization speed profile (all 4 series: pass1 write/read, pass2 write/read)
                // Bottom: Seek latency scatter chart (full stroke only)
                float topChartH = 200f;
                float bottomChartH = 200f;
                float gapBetweenCharts = 30f;

                // Check if we have 4 sanitization series (Absolute Destructive Test)
                var hasFourSeries = HasFourSanitizationSeries(cert);

                // --- Top chart: Sanitization speed profile ---
                // Colors for 4 series: pass1 write = red, pass1 read = green, pass2 write = dark red, pass2 read = dark green
                using var pass1WritePen = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round };
                using var pass1ReadPen = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round };
                using var pass2WritePen = new SKPaint { Color = new SKColor(185, 28, 28), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round, PathEffect = SKPathEffect.CreateDash(new float[] { 6, 3 }, 0) };
                using var pass2ReadPen = new SKPaint { Color = new SKColor(21, 128, 61), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round, PathEffect = SKPathEffect.CreateDash(new float[] { 6, 3 }, 0) };

                var topTitle = _locale?.GetString("CertificatePdf.SanitizationProfile", "Profil sanitizace (4 průběhy)") ?? "Profil sanitizace (4 průběhy)";
                DrawText(canvas, topTitle, 48, y, sectionFont, accentPaint);
                y += 34;
                float topChartY = y;
                canvas.DrawRect(chartX, topChartY, chartW, topChartH, borderPaint);

                // Calculate max speed across all 4 series
                var allSpeeds = new List<double>();
                if (hasFourSeries)
                {
                    allSpeeds.AddRange(cert.Sanitize1WritePoints?.Where(v => v > 0) ?? Array.Empty<double>());
                    allSpeeds.AddRange(cert.Sanitize1ReadPoints?.Where(v => v > 0) ?? Array.Empty<double>());
                    allSpeeds.AddRange(cert.Sanitize2WritePoints?.Where(v => v > 0) ?? Array.Empty<double>());
                    allSpeeds.AddRange(cert.Sanitize2ReadPoints?.Where(v => v > 0) ?? Array.Empty<double>());
                }
                else
                {
                    allSpeeds.AddRange(writePoints);
                    allSpeeds.AddRange(readPoints);
                }
                var maxSpeed = allSpeeds.Count > 0 ? allSpeeds.Max() : 1;
                if (maxSpeed <= 0) maxSpeed = 1;

                canvas.DrawLine(chartX + 30, topChartY + 14, chartX + 30, topChartY + topChartH - 26, axisPen);
                canvas.DrawLine(chartX + 30, topChartY + topChartH - 26, chartX + chartW - 20, topChartY + topChartH - 26, axisPen);
                for (int g = 1; g <= 3; g++)
                {
                    float gx = chartX + 30 + (chartW - 50) * g / 4f;
                    canvas.DrawLine(gx, topChartY + 14, gx, topChartY + topChartH - 26, axisPen);
                }

                if (hasFourSeries)
                {
                    // Draw all 4 series
                    DrawProfilePolyline(canvas, pass1WritePen,
                        cert.Sanitize1WritePoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass1ReadPen,
                        cert.Sanitize1ReadPoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass2WritePen,
                        cert.Sanitize2WritePoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass2ReadPen,
                        cert.Sanitize2ReadPoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                }
                else
                {
                    // Fallback: draw single pass write/read
                    DrawProfilePolyline(canvas, pass1WritePen, writePoints, maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass1ReadPen, readPoints, maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                }

                DrawText(canvas, _locale?.GetString("CertificatePdf.Mbps", "MB/s") ?? "MB/s", chartX - 4, topChartY + 8, chartLabelFont, mutedPaint);
                DrawText(canvas, $"{maxSpeed:F0}", chartX - 22, topChartY + 14, chartLabelFont, mutedPaint);
                DrawText(canvas, $"{maxSpeed / 2:F0}", chartX - 22, topChartY + (topChartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                DrawText(canvas, "0", chartX - 12, topChartY + topChartH - 30, chartLabelFont, mutedPaint);
                DrawText(canvas, _locale?.GetString("CertificatePdf.Percent0", "0 %") ?? "0 %", chartX + 26, topChartY + topChartH - 18, chartLabelFont, mutedPaint);
                DrawText(canvas, _locale?.GetString("CertificatePdf.Percent50", "50 %") ?? "50 %", chartX + chartW / 2 - 8, topChartY + topChartH - 18, chartLabelFont, mutedPaint);
                DrawText(canvas, _locale?.GetString("CertificatePdf.Percent100", "100 %") ?? "100 %", chartX + chartW - 40, topChartY + topChartH - 18, chartLabelFont, mutedPaint);

                // Legend with 4 colors
                using var legendP1Write = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true };
                using var legendP1Read = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true };
                using var legendP2Write = new SKPaint { Color = new SKColor(185, 28, 28), IsAntialias = true };
                using var legendP2Read = new SKPaint { Color = new SKColor(21, 128, 61), IsAntialias = true };

                if (hasFourSeries)
                {
                    DrawText(canvas, "1. Zápis", chartX + chartW - 240, topChartY + 8, chartLabelFont, legendP1Write);
                    DrawText(canvas, "1. Čtení", chartX + chartW - 160, topChartY + 8, chartLabelFont, legendP1Read);
                    DrawText(canvas, "2. Zápis", chartX + chartW - 240, topChartY + 24, chartLabelFont, legendP2Write);
                    DrawText(canvas, "2. Čtení", chartX + chartW - 160, topChartY + 24, chartLabelFont, legendP2Read);
                }
                else
                {
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Write", "Zápis") ?? "Zápis", chartX + chartW - 150, topChartY + 8, chartLabelFont, legendP1Write);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Read", "Čtení") ?? "Čtení", chartX + chartW - 90, topChartY + 8, chartLabelFont, legendP1Read);
                }

                // --- Bottom chart: Seek latency scatter (full stroke only) ---
                y = topChartY + topChartH + gapBetweenCharts;
                var bottomTitle = _locale?.GetString("CertificatePdf.SeekLatencyChart", "Seek latence (Full Stroke)") ?? "Seek latence (Full Stroke)";
                DrawText(canvas, bottomTitle, 48, y, sectionFont, accentPaint);

                // Seek text summary next to title
                if (!string.IsNullOrWhiteSpace(cert.SeekTestSummary))
                {
                    DrawText(canvas, cert.SeekTestSummary, 400, y, smallFont, mutedPaint);
                }

                y += 34;
                float bottomChartY = y;
                canvas.DrawRect(chartX, bottomChartY, chartW, bottomChartH, borderPaint);

                var latencies = cert.SeekLatencyPoints.Where(v => v > 0).ToList();
                if (latencies.Count > 0)
                {
                    var maxLatency = latencies.Max();
                    var yMax = Math.Max(maxLatency * 1.15, maxLatency + 1);
                    canvas.DrawLine(chartX + 30, bottomChartY + 14, chartX + 30, bottomChartY + bottomChartH - 26, axisPen);
                    canvas.DrawLine(chartX + 30, bottomChartY + bottomChartH - 26, chartX + chartW - 20, bottomChartY + bottomChartH - 26, axisPen);
                    for (int g = 1; g <= 3; g++)
                    {
                        float gy = bottomChartY + 14 + (bottomChartH - 40) * g / 4f;
                        canvas.DrawLine(chartX + 30, gy, chartX + chartW - 20, gy, axisPen);
                    }
                    using var dotPaint = new SKPaint { Color = new SKColor(30, 64, 175), Style = SKPaintStyle.Fill, IsAntialias = true };
                    float plotW = chartW - 50;
                    float plotH = bottomChartH - 40;
                    for (var i = 0; i < latencies.Count; i++)
                    {
                        float sx = chartX + 30 + (i / (float)Math.Max(1, latencies.Count - 1)) * plotW;
                        float sy = bottomChartY + 14 + plotH - (float)(latencies[i] / yMax * plotH);
                        canvas.DrawCircle(sx, sy, 2.4f, dotPaint);
                    }
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Ms", "ms") ?? "ms", chartX - 4, bottomChartY + 8, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{yMax:F1}", chartX - 22, bottomChartY + 14, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{yMax / 2:F1}", chartX - 22, bottomChartY + (bottomChartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                    DrawText(canvas, "0", chartX - 12, bottomChartY + bottomChartH - 30, chartLabelFont, mutedPaint);
                    DrawText(canvas, "1", chartX + 26, bottomChartY + bottomChartH - 18, chartLabelFont, mutedPaint);
                    var midLabel = Math.Max(1, latencies.Count / 2).ToString(CultureInfo.InvariantCulture);
                    DrawText(canvas, midLabel, chartX + 30 + plotW / 2f - 8, bottomChartY + bottomChartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, latencies.Count.ToString(CultureInfo.InvariantCulture), chartX + chartW - 40, bottomChartY + bottomChartH - 18, chartLabelFont, mutedPaint);
                    using var legendDotPaint = new SKPaint { Color = new SKColor(30, 64, 175), IsAntialias = true };
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Latency", "Latence") ?? "Latence", chartX + chartW - 120, bottomChartY + 8, chartLabelFont, legendDotPaint);

                    // Draw P95 and P99 threshold lines on seek chart
                    if (cert.SeekP95LatencyMs > 0)
                    {
                        using var p95Pen = new SKPaint { Color = new SKColor(245, 158, 11), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, PathEffect = SKPathEffect.CreateDash(new float[] { 4, 3 }, 0) };
                        var p95Y = bottomChartY + 14 + plotH - (float)(cert.SeekP95LatencyMs.Value / yMax * plotH);
                        if (p95Y >= bottomChartY + 14 && p95Y <= bottomChartY + bottomChartH - 26)
                            canvas.DrawLine(chartX + 30, p95Y, chartX + chartW - 20, p95Y, p95Pen);
                        DrawText(canvas, $"P95={cert.SeekP95LatencyMs.Value:F1}", chartX + chartW - 90, bottomChartY + 24, chartLabelFont, p95Pen);
                    }
                    if (cert.SeekP99LatencyMs > 0)
                    {
                        using var p99Pen = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, PathEffect = SKPathEffect.CreateDash(new float[] { 2, 2 }, 0) };
                        var p99Y = bottomChartY + 14 + plotH - (float)(cert.SeekP99LatencyMs.Value / yMax * plotH);
                        if (p99Y >= bottomChartY + 14 && p99Y <= bottomChartY + bottomChartH - 26)
                            canvas.DrawLine(chartX + 30, p99Y, chartX + chartW - 20, p99Y, p99Pen);
                        DrawText(canvas, $"P99={cert.SeekP99LatencyMs.Value:F1}", chartX + chartW - 90, bottomChartY + 10, chartLabelFont, p99Pen);
                    }
                }
                else
                {
                    var noDataText = _locale?.GetString("CertificatePdf.NoChartData", "Data nejsou k dispozici") ?? "Data nejsou k dispozici";
                    using var noDataFont = ResolveFont(18, bold: false);
                    float textWidth = noDataFont.MeasureText(noDataText);
                    float textX = chartX + (chartW - textWidth) / 2f;
                    float textY = bottomChartY + bottomChartH / 2f - noDataFont.Size / 2f;
                    DrawText(canvas, noDataText, textX, textY, noDataFont, mutedPaint);
                }

                y = bottomChartY + bottomChartH;

                // ── Sanitization comparison table ──
                if (cert.Sanitize1AvgWriteMBps > 0 || cert.Sanitize2AvgWriteMBps > 0)
                {
                    y += 10;
                    var tableTitle = _locale?.GetString("CertificatePdf.SanitizationComparison", "Porovnání sanitizací") ?? "Porovnání sanitizací";
                    DrawText(canvas, tableTitle, 48, y, sectionFont, accentPaint);
                    y += 34;

                    float tableY = y;
                    float tableW = CertWidth - 96;
                    float tableH = 90;
                    canvas.DrawRect(48, tableY, tableW, tableH, panelPaint);
                    canvas.DrawRect(48, tableY, tableW, tableH, borderPaint);

                    // Headers
                    float col1X = 64, col2X = 300, col3X = 500, col4X = 700;
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Metric", "Metrika") ?? "Metrika", col1X, tableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Sanitization1", "Sanitizace 1") ?? "Sanitizace 1", col2X, tableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Sanitization2", "Sanitizace 2") ?? "Sanitizace 2", col3X, tableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Change", "Změna") ?? "Změna", col4X, tableY + 8, labelFont, textPaint);

                    // Write speed row
                    var s1Write = cert.Sanitize1AvgWriteMBps ?? 0;
                    var s2Write = cert.Sanitize2AvgWriteMBps ?? 0;
                    var writeDelta = cert.WriteSpeedChangePercent ?? (s1Write > 0 ? ((s2Write - s1Write) / s1Write) * 100 : 0);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.WriteSpeed", "Zápis (MB/s)") ?? "Zápis (MB/s)", col1X, tableY + 44, valueFont, textPaint);
                    DrawText(canvas, s1Write > 0 ? s1Write.ToString("F1", CultureInfo.InvariantCulture) : "—", col2X, tableY + 44, valueFont, textPaint);
                    DrawText(canvas, s2Write > 0 ? s2Write.ToString("F1", CultureInfo.InvariantCulture) : "—", col3X, tableY + 44, valueFont, textPaint);
                    DrawText(canvas, writeDelta != 0 ? $"{writeDelta:+0.0;-0.0}%" : "—", col4X, tableY + 44, valueFont, textPaint);

                    // Read speed row
                    var s1Read = cert.Sanitize1AvgReadMBps ?? 0;
                    var s2Read = cert.Sanitize2AvgReadMBps ?? 0;
                    var readDelta = cert.ReadSpeedChangePercent ?? (s1Read > 0 ? ((s2Read - s1Read) / s1Read) * 100 : 0);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.ReadSpeed", "Čtení (MB/s)") ?? "Čtení (MB/s)", col1X, tableY + 72, valueFont, textPaint);
                    DrawText(canvas, s1Read > 0 ? s1Read.ToString("F1", CultureInfo.InvariantCulture) : "—", col2X, tableY + 72, valueFont, textPaint);
                    DrawText(canvas, s2Read > 0 ? s2Read.ToString("F1", CultureInfo.InvariantCulture) : "—", col3X, tableY + 72, valueFont, textPaint);
                    DrawText(canvas, readDelta != 0 ? $"{readDelta:+0.0;-0.0}%" : "—", col4X, tableY + 72, valueFont, textPaint);

                    y = (int)(tableY + tableH);
                }

                // ── Seek statistics table ──
                if (cert.SeekAvgLatencyMs > 0)
                {
                    y += 10;
                    var seekTableTitle = _locale?.GetString("CertificatePdf.SeekStatistics", "Seek statistika") ?? "Seek statistika";
                    DrawText(canvas, seekTableTitle, 48, y, sectionFont, accentPaint);
                    y += 34;

                    float seekTableY = y;
                    float seekTableW = CertWidth - 96;
                    float seekTableH = 60;
                    canvas.DrawRect(48, seekTableY, seekTableW, seekTableH, panelPaint);
                    canvas.DrawRect(48, seekTableY, seekTableW, seekTableH, borderPaint);

                    float seekCol1 = 64, seekCol2 = 240, seekCol3 = 420, seekCol4 = 580, seekCol5 = 740;
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Average", "Průměr") ?? "Průměr", seekCol1, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Minimum", "Minimum") ?? "Minimum", seekCol2, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Maximum", "Maximum") ?? "Maximum", seekCol3, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, "P95", seekCol4, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, "P99", seekCol5, seekTableY + 8, labelFont, textPaint);

                    DrawText(canvas, $"{cert.SeekAvgLatencyMs:F2} ms", seekCol1, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekMinLatencyMs:F2} ms", seekCol2, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekMaxLatencyMs:F2} ms", seekCol3, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekP95LatencyMs:F2} ms", seekCol4, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekP99LatencyMs:F2} ms", seekCol5, seekTableY + 42, valueFont, textPaint);

                    y = (int)(seekTableY + seekTableH);
                }
            }
            else
            {
                // Single-chart layout (original behavior)
                var chartTitle = isSeekChart
                    ? (_locale?.GetString("CertificatePdf.SeekLatencyChart", "Seek latence") ?? "Seek latence")
                    : (_locale?.GetString("CertificatePdf.PerformanceProfile", "Výkonový profil testu") ?? "Výkonový profil testu");
                DrawText(canvas, chartTitle, 48, y, sectionFont, accentPaint);
                y += 34;

                float chartY = y;
                float chartH = 260f;
                canvas.DrawRect(chartX, chartY, chartW, chartH, borderPaint);

                if (!string.IsNullOrWhiteSpace(cert.ChartImagePath) && File.Exists(cert.ChartImagePath))
                {
                    using var chartImage = SKBitmap.Decode(cert.ChartImagePath);
                    if (chartImage != null)
                        canvas.DrawBitmap(chartImage, new SKRect(chartX, chartY, chartX + chartW, chartY + chartH));
                }
                else if (isSeekChart)
                {
                    var latencies = cert.SeekLatencyPoints.Where(v => v > 0).ToList();
                    if (latencies.Count > 0)
                    {
                        var maxLatency = latencies.Max();
                        var yMax = Math.Max(maxLatency * 1.15, maxLatency + 1);
                        canvas.DrawLine(chartX + 30, chartY + 14, chartX + 30, chartY + chartH - 26, axisPen);
                        canvas.DrawLine(chartX + 30, chartY + chartH - 26, chartX + chartW - 20, chartY + chartH - 26, axisPen);
                        for (int g = 1; g <= 3; g++)
                        {
                            float gy = chartY + 14 + (chartH - 40) * g / 4f;
                            canvas.DrawLine(chartX + 30, gy, chartX + chartW - 20, gy, axisPen);
                        }
                        using var dotPaint = new SKPaint { Color = new SKColor(220, 38, 38), Style = SKPaintStyle.Fill, IsAntialias = true };
                        float plotW = chartW - 50;
                        float plotH = chartH - 40;
                        for (var i = 0; i < latencies.Count; i++)
                        {
                            float sx = chartX + 30 + (i / (float)Math.Max(1, latencies.Count - 1)) * plotW;
                            float sy = chartY + 14 + plotH - (float)(latencies[i] / yMax * plotH);
                            canvas.DrawCircle(sx, sy, 2.4f, dotPaint);
                        }
                        DrawText(canvas, _locale?.GetString("CertificatePdf.Ms", "ms") ?? "ms", chartX - 4, chartY + 8, chartLabelFont, mutedPaint);
                        DrawText(canvas, $"{yMax:F1}", chartX - 22, chartY + 14, chartLabelFont, mutedPaint);
                        DrawText(canvas, $"{yMax / 2:F1}", chartX - 22, chartY + (chartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                        DrawText(canvas, "0", chartX - 12, chartY + chartH - 30, chartLabelFont, mutedPaint);
                        DrawText(canvas, "1", chartX + 26, chartY + chartH - 18, chartLabelFont, mutedPaint);
                        var midLabel = Math.Max(1, latencies.Count / 2).ToString(CultureInfo.InvariantCulture);
                        DrawText(canvas, midLabel, chartX + 30 + plotW / 2f - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                        DrawText(canvas, latencies.Count.ToString(CultureInfo.InvariantCulture), chartX + chartW - 40, chartY + chartH - 18, chartLabelFont, mutedPaint);
                        using var legendDotPaint = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true };
                        DrawText(canvas, _locale?.GetString("CertificatePdf.Latency", "Latence") ?? "Latence", chartX + chartW - 120, chartY + 8, chartLabelFont, legendDotPaint);
                    }
                    else
                    {
                        var noDataText = _locale?.GetString("CertificatePdf.NoChartData", "Data nejsou k dispozici") ?? "Data nejsou k dispozici";
                        using var noDataFont = ResolveFont(18, bold: false);
                        float textWidth = noDataFont.MeasureText(noDataText);
                        float textX = chartX + (chartW - textWidth) / 2f;
                        float textY = chartY + chartH / 2f - noDataFont.Size / 2f;
                        DrawText(canvas, noDataText, textX, textY, noDataFont, mutedPaint);
                    }
                }
                else
                {
                    canvas.DrawLine(chartX + 30, chartY + 14, chartX + 30, chartY + chartH - 26, axisPen);
                    canvas.DrawLine(chartX + 30, chartY + chartH - 26, chartX + chartW - 20, chartY + chartH - 26, axisPen);
                    for (int g = 1; g <= 3; g++)
                    {
                        float gx = chartX + 30 + (chartW - 50) * g / 4f;
                        canvas.DrawLine(gx, chartY + 14, gx, chartY + chartH - 26, axisPen);
                    }
                    var maxSpeed = 1.0;
                    if (hasSpeedData)
                    {
                        maxSpeed = Math.Max(writePoints.Count > 0 ? writePoints.Max() : 0, readPoints.Count > 0 ? readPoints.Max() : 0);
                        if (maxSpeed <= 0) maxSpeed = 1;
                        DrawProfilePolyline(canvas, writePen, writePoints, maxSpeed, chartX + 30, chartY + 14, chartW - 50, chartH - 40);
                        DrawProfilePolyline(canvas, readPen, readPoints, maxSpeed, chartX + 30, chartY + 14, chartW - 50, chartH - 40);
                        if (cert.StallProfilePoints.Count > 0)
                        {
                            using var stallPaint = new SKPaint { Color = SKColors.Red, Style = SKPaintStyle.Fill, IsAntialias = true };
                            var stallCount = cert.StallProfilePoints.Count;
                            for (var si = 0; si < stallCount; si++)
                            {
                                if (cert.StallProfilePoints[si])
                                {
                                    float sx = chartX + 30 + (chartW - 50) * si / (float)Math.Max(1, stallCount - 1);
                                    float sy = chartY + chartH - 26;
                                    canvas.DrawCircle(sx, sy, 4f, stallPaint);
                                }
                            }
                            using var legendStallPaint = new SKPaint { Color = SKColors.Red, IsAntialias = true };
                            DrawText(canvas, _locale?.GetString("CertificatePdf.Stall", "ZamrznutĂ­") ?? "ZamrznutĂ­", chartX + chartW - 150, chartY + 24, chartLabelFont, legendStallPaint);
                        }
                    }
                    else
                    {
                        var noDataText = _locale?.GetString("CertificatePdf.NoChartData", "Data nejsou k dispozici") ?? "Data nejsou k dispozici";
                        using var noDataFont = ResolveFont(18, bold: false);
                        float textWidth = noDataFont.MeasureText(noDataText);
                        float textX = chartX + (chartW - textWidth) / 2f;
                        float textY = chartY + chartH / 2f - noDataFont.Size / 2f;
                        DrawText(canvas, noDataText, textX, textY, noDataFont, mutedPaint);
                    }
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Mbps", "MB/s") ?? "MB/s", chartX - 4, chartY + 8, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{maxSpeed:F0}", chartX - 22, chartY + 14, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{maxSpeed / 2:F0}", chartX - 22, chartY + (chartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                    DrawText(canvas, "0", chartX - 12, chartY + chartH - 30, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent0", "0 %") ?? "0 %", chartX + 26, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent25", "25 %") ?? "25 %", chartX + (chartW * 0.25f) - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent50", "50 %") ?? "50 %", chartX + chartW / 2 - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent75", "75 %") ?? "75 %", chartX + (chartW * 0.75f) - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent100", "100 %") ?? "100 %", chartX + chartW - 40, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    using var legendWritePaint = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true };
                    using var legendReadPaint = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true };
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Write", "ZĂˇpis") ?? "ZĂˇpis", chartX + chartW - 150, chartY + 8, chartLabelFont, legendWritePaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Read", "ÄŚtenĂ­") ?? "ÄŚtenĂ­", chartX + chartW - 90, chartY + 8, chartLabelFont, legendReadPaint);
                }

                y = chartY + chartH;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Recommendation - spacing depends on content density
            // If we already showed comparison tables (hasBothCharts), less spacing is needed
            if (hasBothCharts)
                y += 30;
            else
                y += 290;
            DrawText(canvas, _locale?.GetString("CertificatePdf.Recommendations", "Doporučení") ?? "Doporučení", 48, y, sectionFont, accentPaint);
            y += 34;
            canvas.DrawRect(48, y, CertWidth - 96, 140, panelPaint);
            canvas.DrawRect(48, y, CertWidth - 96, 140, borderPaint);
            DrawTextWrapped(canvas, cert.RecommendationNotes ?? _locale?.GetString("CertificatePdf.NotAvailable", "Není k dispozici") ?? "Není k dispozici", 64, y + 16, CertWidth - 130, 100, valueFont, textPaint);

            cancellationToken.ThrowIfCancellationRequested();

            // Diagnostic notes
            if (!string.IsNullOrWhiteSpace(cert.Notes))
            {
                y += 160;
                DrawText(canvas, _locale?.GetString("CertificatePdf.Reasons", "Důvody hodnocení") ?? "Důvody hodnocení", 48, y, sectionFont, accentPaint);
                y += 34;
                float notesHeight = Math.Max(60, valueFont.MeasureText(cert.Notes) / (CertWidth - 130) * valueFont.Size * 1.5f + 20);
                canvas.DrawRect(48, y, CertWidth - 96, notesHeight, panelPaint);
                canvas.DrawRect(48, y, CertWidth - 96, notesHeight, borderPaint);
                DrawTextWrapped(canvas, cert.Notes, 64, y + 16, CertWidth - 130, notesHeight - 20, valueFont, textPaint);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Encode as JPEG
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            return data.ToArray();
        });
    }

    /// <summary>
    /// Second A4 page for an optional manual interpretation. The first page
    /// retains the original algorithmically calculated grade and conclusions.
    /// </summary>
    private Task<byte[]> RenderTechnicianAssessmentJpegAsync(DiskCertificate cert)
    {
        return Task.Run(() =>
        {
            using var surface = SKSurface.Create(new SKImageInfo(CertWidth, CertHeight));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            using var titleFont = ResolveFont(32, bold: true);
            using var valueFont = ResolveFont(19, bold: false);
            using var labelFont = ResolveFont(18, bold: true);
            using var titlePaint = new SKPaint { Color = new SKColor(15, 76, 129), IsAntialias = true };
            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var border = new SKPaint { Color = new SKColor(210, 215, 223), Style = SKPaintStyle.Stroke, StrokeWidth = 2f };
            canvas.DrawRect(24, 24, CertWidth - 48, CertHeight - 48, border);

            DrawText(canvas, _locale?.GetString("CertificatePdf.TechnicianAssessment", "Komentář technika (ručně doplněno)")
                ?? "Komentář technika (ručně doplněno)", 60, 64, titleFont, titlePaint);
            DrawText(canvas, $"{cert.DiskModel} / {cert.SerialNumber}", 60, 122, valueFont, textPaint);
            DrawText(canvas, $"{cert.CertificateNumber} · {cert.GeneratedAt:dd.MM.yyyy}", 60, 162, valueFont, textPaint);
            DrawText(canvas, $"Automatická známka: {cert.Grade} ({cert.Score:F0}/100)", 60, 215, labelFont, textPaint);
            DrawText(canvas, "Tato ruční poznámka nemění původní SMART a automatické hodnocení.", 60, 260, valueFont, textPaint);

            canvas.DrawRect(56, 310, CertWidth - 112, 1800, border);
            DrawTextWrapped(canvas, cert.TechnicianAssessment ?? "", 76, 336,
                CertWidth - 160, 1720, valueFont, textPaint);

            if(cert.TechnicianAssessmentUpdatedAtUtc.HasValue)
                DrawText(canvas, $"Upraveno: {cert.TechnicianAssessmentUpdatedAtUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm}",
                    60, 2200, valueFont, textPaint);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            return data.ToArray();
        });
    }

    /// <summary>
    /// Resolves a font with cross-platform fallback chain.
    /// First tries embedded DejaVu Sans (works everywhere), then system fonts.
    /// </summary>
    private static SKFont ResolveFont(float size, bool bold)
    {
        var weight = bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;

        // 1. Try embedded DejaVu Sans font (works on all platforms)
        var embeddedTypeface = LoadEmbeddedTypeface(bold);
        if (embeddedTypeface != null)
        {
            return new SKFont(embeddedTypeface, size);
        }

        // 2. Try system fonts as fallback
        string[] families = { FontSansSerif, FontSansSerifFallback, FontSansSerifSystem, "Helvetica", "sans-serif" };

        foreach (var family in families)
        {
            var typeface = SKTypeface.FromFamilyName(family, weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            if (typeface != null && typeface.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase))
            {
                return new SKFont(typeface, size);
            }
            typeface?.Dispose();
        }

        // 3. Ultimate fallback: system default
        return new SKFont(SKTypeface.Default, size);
    }

    /// <summary>
    /// Loads the embedded DejaVu Sans TTF font from assembly resources.
    /// Returns null if the embedded font is not available.
    /// </summary>
    private static SKTypeface? LoadEmbeddedTypeface(bool bold)
    {
        try
        {
            var resourceName = bold ? "DiskChecker.Infrastructure.Resources.DejaVuSans-Bold.ttf"
                                     : "DiskChecker.Infrastructure.Resources.DejaVuSans.ttf";
            var assembly = typeof(CertificateGenerator).Assembly;
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                // Copy to byte array so SkiaSharp can own the data
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var fontBytes = ms.ToArray();
                return SKTypeface.FromStream(new MemoryStream(fontBytes));
            }
        }
        catch
        {
            // Ignore — fall back to system fonts
        }
        return null;
    }

    private static string SanitizePdfText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sanitized = text
            .Replace("✅", "[OK]")
            .Replace("❌", "[X]")
            .Replace("⚠️", "[!]")
            .Replace("⚠", "[!]")
            .Replace("🌡", "Teplota")
            .Replace("⏱", "Cas")
            .Replace("🔋", "Wear")
            .Replace("🔧", "")
            .Replace("→", "->")
            .Replace("⇒", "=>")
            .Replace("–", "-")
            .Replace("—", "-")
            .Replace("−", "-")
            .Replace("•", "-")
            .Replace("Δ", "delta")
            .Replace("：", ":")
            .Replace("️", string.Empty);

        // Drop unsupported non-BMP symbols (mostly emoji). Keep Czech/Latin text.
        return string.Concat(sanitized.EnumerateRunes()
            .Where(r => r.Value <= 0xFFFF)
            .Select(r => r.ToString()));
    }

    private static void DrawText(SKCanvas canvas, string text, float x, float y, SKFont font, SKPaint paint)
    {
        canvas.DrawText(SanitizePdfText(text), x, y + font.Size, font, paint);
    }

    private static void DrawTextWrapped(SKCanvas canvas, string text, float x, float y, float maxWidth, float maxHeight, SKFont font, SKPaint paint)
    {
        // Simple word-wrap using SkiaSharp text measurement.  Emoji and several
        // symbol glyphs are intentionally normalized first because our embedded
        // DejaVu font does not contain them; Skia would render empty squares in
        // certificate notes/reasons.
        text = SanitizePdfText(text);
        var words = text.Split(' ');
        var lines = new List<string>();
        var currentLine = "";
        float lineHeight = font.Size * 1.4f;

        foreach (var word in words)
        {
            var testLine = string.IsNullOrEmpty(currentLine) ? word : currentLine + " " + word;
            if (font.MeasureText(testLine) > maxWidth && !string.IsNullOrEmpty(currentLine))
            {
                lines.Add(currentLine);
                currentLine = word;
            }
            else
            {
                currentLine = testLine;
            }
        }
        if (!string.IsNullOrEmpty(currentLine))
            lines.Add(currentLine);

        float cy = y;
        foreach (var line in lines)
        {
            if (cy + lineHeight > y + maxHeight) break;
            DrawText(canvas, line, x, cy, font, paint);
            cy += lineHeight;
        }
    }

    // ──────────────────────────────────────────────
    //  PDF document builder (lightweight, no deps)
    // ──────────────────────────────────────────────

    private static byte[] BuildImagePdfDocument(byte[] jpegBytes, int imageWidth, int imageHeight)
    {
        using var ms = new MemoryStream(jpegBytes.Length + 2048);
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        var offsets = new List<long> { 0 };

        void WriteObject(int objectNumber, ReadOnlySpan<char> body)
        {
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{objectNumber} 0 obj\n");
            writer.Write(body);
            writer.Write("\nendobj\n");
        }

        writer.Write("%PDF-1.4\n");

        WriteObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        WriteObject(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        WriteObject(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>");

        var content = "q\n595 0 0 842 0 0 cm\n/Im1 Do\nQ\n"u8;
        writer.Flush();
        offsets.Add(ms.Position);
        writer.Write("4 0 obj\n");
        writer.Write($"<< /Length {content.Length} >>\nstream\n");
        writer.Flush();
        ms.Write(content);
        writer.Write("endstream\nendobj\n");

        writer.Flush();
        offsets.Add(ms.Position);
        writer.Write("5 0 obj\n");
        writer.Write($"<< /Type /XObject /Subtype /Image /Width {imageWidth} /Height {imageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>\nstream\n");
        writer.Flush();
        ms.Write(jpegBytes, 0, jpegBytes.Length);
        writer.Write("\nendstream\nendobj\n");

        writer.Flush();
        var xrefStart = ms.Position;
        writer.Write($"xref\n0 {offsets.Count}\n");
        writer.Write("0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
            writer.Write($"{offsets[i]:D10} 00000 n \n");

        writer.Write("trailer\n");
        writer.Write($"<< /Size {offsets.Count} /Root 1 0 R >>\n");
        writer.Write("startxref\n");
        writer.Write($"{xrefStart}\n");
        writer.Write("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    private static byte[] BuildTwoPageImagePdfDocument(byte[] firstJpeg, byte[] secondJpeg, int width, int height)
    {
        using var ms = new MemoryStream(firstJpeg.Length + secondJpeg.Length + 4096);
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        var offsets = new List<long> { 0 };

        void TextObject(int id, string body)
        {
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{id} 0 obj\n{body}\nendobj\n");
        }

        void ContentObject(int id, string imageName)
        {
            var content = System.Text.Encoding.ASCII.GetBytes($"q\n595 0 0 842 0 0 cm\n/{imageName} Do\nQ\n");
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{id} 0 obj\n<< /Length {content.Length} >>\nstream\n");
            writer.Flush();
            ms.Write(content);
            writer.Write("endstream\nendobj\n");
        }

        void ImageObject(int id, byte[] jpeg)
        {
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{id} 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
            writer.Flush();
            ms.Write(jpeg);
            writer.Write("\nendstream\nendobj\n");
        }

        writer.Write("%PDF-1.4\n");
        TextObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        TextObject(2, "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>");
        TextObject(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>");
        ContentObject(4, "Im1");
        ImageObject(5, firstJpeg);
        TextObject(6, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im2 8 0 R >> >> /Contents 7 0 R >>");
        ContentObject(7, "Im2");
        ImageObject(8, secondJpeg);

        writer.Flush();
        var xrefStart = ms.Position;
        writer.Write($"xref\n0 {offsets.Count}\n");
        writer.Write("0000000000 65535 f \n");
        for(var i = 1; i < offsets.Count; i++)
            writer.Write($"{offsets[i]:D10} 00000 n \n");
        writer.Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefStart}\n%%EOF");
        writer.Flush();
        return ms.ToArray();
    }

    // ──────────────────────────────────────────────
    //  Chart helpers
    // ──────────────────────────────────────────────

    private static (int Count, double Average, double Maximum) CalculateSpeedStats(IReadOnlyList<SpeedSample>? samples)
    {
        if (samples == null || samples.Count == 0)
            return (0, 0, 0);

        var count = 0;
        var sum = 0d;
        var max = 0d;

        foreach (var sample in samples)
        {
            var speed = sample.SpeedMBps;
            if (speed <= 0)
                continue;

            count++;
            sum += speed;
            if (speed > max)
                max = speed;
        }

        return count == 0 ? (0, 0, 0) : (count, sum / count, max);
    }

    /// <summary>
    /// Downsamples speed samples without materializing another full list.
    /// Each output bucket stores the bucket average; very short dips/peaks are
    /// still represented because the max/min metrics are stored separately on
    /// the certificate and are not derived from this chart-only profile.
    /// </summary>
    /// <summary>
    /// Downsamples speed samples in a single pass (no pre-count iteration).
    /// Uses adaptive bucket sizing to produce at most targetPoints values
    /// while preserving stall-related zero-speed samples for the chart.
    /// </summary>
    private static List<double> DownsampleSpeedSamples(IReadOnlyList<SpeedSample>? samples, int targetPoints)
    {
        if (samples == null || samples.Count == 0) return new List<double>();

        // Do not average away a five-second stall! Keep the first, min, max
        // and last point of every spatial bucket, bounded by the PDF budget.
        // Raw, higher-resolution data remains in the session .dat archive.
        var buffer = new DiskChecker.Core.Services.ProgressSpeedSampleBuffer(
            Math.Max(1, targetPoints / DiskChecker.Core.Services.ProgressSpeedSampleBuffer.SamplesPerBucket));
        foreach (var sample in samples)
            buffer.Add(sample);

        return buffer.Samples.Select(p => p.IsStalled ? 0d : p.SpeedMBps).ToList();
    }

    private static List<double> DownsampleSpeeds(IEnumerable<double> speeds, int targetPoints)
    {
        var values = speeds.Where(v => v > 0).ToList();
        if (values.Count == 0) return new List<double>();
        if (values.Count <= targetPoints) return values;

        var result = new List<double>(targetPoints);
        var bucketSize = values.Count / (double)targetPoints;

        for (var i = 0; i < targetPoints; i++)
        {
            var start = (int)Math.Floor(i * bucketSize);
            var end = (int)Math.Floor((i + 1) * bucketSize);
            end = Math.Clamp(end, start + 1, values.Count);

            var sum = 0d;
            var count = 0;
            for (var j = start; j < end; j++) { sum += values[j]; count++; }
            result.Add(count > 0 ? sum / count : values[Math.Min(start, values.Count - 1)]);
        }
        return result;
    }

    /// <summary>
    /// Downsamples stall flags from write+read samples without creating a combined list.
    /// Iterates through write then read samples using an index-based approach to avoid
    /// materializing the concatenation (which doubled memory for large datasets).
    /// IMPORTANT: Phase transitions naturally have a gap; only flag samples explicitly
    /// marked as stalled by the I/O monitor.
    /// </summary>
    private static List<bool> DownsampleStalls(List<SpeedSample> writeSamples, List<SpeedSample> readSamples, int targetPoints)
    {
        var totalCount = (writeSamples?.Count ?? 0) + (readSamples?.Count ?? 0);
        if (totalCount == 0) return new List<bool>();

        var result = new List<bool>(targetPoints);
        var bucketSize = Math.Max(1, totalCount / targetPoints);

        for (var i = 0; i < targetPoints && i * bucketSize < totalCount; i++)
        {
            var start = i * bucketSize;
            var end = Math.Min(start + bucketSize, totalCount);
            var stalled = false;

            for (var j = start; j < end; j++)
            {
                var sample = j < writeSamples!.Count
                    ? writeSamples[j]
                    : readSamples![j - writeSamples.Count];
                if (sample.IsStalled)
                {
                    stalled = true;
                    break;
                }
            }
            result.Add(stalled);
        }
        return result;
    }

    /// <summary>
    /// Returns true if the certificate has four separate sanitization series (pass1 write/read, pass2 write/read).
    /// This is the case for Absolute Destructive Test certificates.
    /// </summary>
    private static bool HasFourSanitizationSeries(DiskCertificate cert)
    {
        return (cert.Sanitize1WritePoints?.Count > 0 || cert.Sanitize1ReadPoints?.Count > 0) &&
               (cert.Sanitize2WritePoints?.Count > 0 || cert.Sanitize2ReadPoints?.Count > 0);
    }

    private static (List<double> Write, List<double> Read) GetProfilePointsForChart(DiskCertificate cert)
    {
        var write = cert.WriteProfilePoints?.ToList() ?? new List<double>();
        var read = cert.ReadProfilePoints?.ToList() ?? new List<double>();

        // Older certificates and some absolute-destructive-test certificates were
        // persisted before chart profile points were stored. In those cases the DB
        // still contains aggregate speeds (Avg/Max, and often sanitize pass 1/2
        // averages), so render an approximate profile instead of showing
        // "Data nejsou k dispozici". This avoids forcing the user to repeat a very
        // long destructive surface write just to regenerate graph points.
        if (write.Count == 0)
        {
            write = BuildFallbackProfile(
                cert.Sanitize1AvgWriteMBps,
                cert.Sanitize2AvgWriteMBps,
                cert.AvgWriteSpeed,
                cert.MaxWriteSpeed);
        }

        if (read.Count == 0)
        {
            read = BuildFallbackProfile(
                cert.Sanitize1AvgReadMBps,
                cert.Sanitize2AvgReadMBps,
                cert.AvgReadSpeed,
                cert.MaxReadSpeed);
        }

        return (write, read);
    }

    private static List<double> BuildFallbackProfile(double? firstPass, double? secondPass, double average, double maximum)
    {
        var values = new List<double>();

        if (firstPass.GetValueOrDefault() > 0)
            values.Add(firstPass!.Value);
        if (secondPass.GetValueOrDefault() > 0)
            values.Add(secondPass!.Value);

        if (values.Count == 0 && average > 0)
        {
            if (maximum > average)
            {
                // Build a small, conservative synthetic curve from aggregates.
                values.Add(average);
                values.Add(maximum);
                values.Add(average);
            }
            else
            {
                values.Add(average);
                values.Add(average);
            }
        }

        if (values.Count == 1)
            values.Add(values[0]);

        return values;
    }

    private static string FormatSpeedForPdf(double value, string notAvailableText)
    {
        return value > 0
            ? value.ToString("F1", CultureInfo.InvariantCulture)
            : notAvailableText;
    }

    private static void DrawProfilePolyline(
        SKCanvas canvas, SKPaint pen, List<double> values, double maxValue,
        float chartX, float chartY, float chartW, float chartH)
    {
        if (values.Count < 2) return;

        try
        {
            using var path = new SKPath();
            float stepX = chartW / (values.Count - 1);

            for (int i = 0; i < values.Count; i++)
            {
                float x = chartX + i * stepX;
                float y = chartY + chartH - (float)(values[i] / maxValue * chartH);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }

            canvas.DrawPath(path, pen);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DrawProfilePolyline error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ──────────────────────────────────────────────
    //  Preview, label, and chart image generation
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

    public (string grade, double score) CalculateGrade(TestSession session) => CalculateGradeForDevice(session, session.DiskCard);

    private (string grade, double score) CalculateGradeForDevice(TestSession session, DiskCard? card)
    {
        double score = 100;

        if (session.SmartBefore != null)
        {
            if (session.SmartBefore.ReallocatedSectorCount > 0)
                score -= session.SmartBefore.ReallocatedSectorCount.Value < DiskChecker.Core.Services.QualityCalculator.ReallocationWarningLimit
                    ? session.SmartBefore.ReallocatedSectorCount.Value
                    : Math.Min(60d, session.SmartBefore.ReallocatedSectorCount.Value * 3d);
            if (session.SmartBefore.PendingSectorCount > 0)
                score -= (double)(session.SmartBefore.PendingSectorCount.Value * 5);
            if (session.SmartBefore.UncorrectableErrorCount > 0)
                score -= (double)(session.SmartBefore.UncorrectableErrorCount.Value * 10);
        }

        score -= session.Errors.Count * 2;

        // Missing write metrics are non-applicable in read-only and seek tests.
        // Explicit test kinds take precedence over a default/legacy zero speed.
        bool hasWritePhase = session.TestType is TestType.QuickWrite or TestType.FullWrite
            or TestType.FullReadWrite or TestType.Sanitization or TestType.AbsoluteDestructive
            || (session.TestType == TestType.Custom && session.BytesWritten > 0)
            || (session.TestType == TestType.SurfaceScan && session.BytesWritten > 0);
        bool hasReadPhase = session.TestType is TestType.QuickRead or TestType.FullRead
            or TestType.SurfaceScan or TestType.FullReadWrite or TestType.Sanitization
            or TestType.AbsoluteDestructive || session.BytesRead > 0;

        // Do not re-score local stability from global extrema or downsampled chart data.
        // The session score already accounts for measured sustained drops.

        // Disk-type-aware speed expectations based on SMART and capacity
        var bus = card?.InterfaceType ?? session.SmartBefore?.DeviceType;
        var media = DrivePerformanceProfile.ResolveMedia(card?.DiskType, card?.ModelName ?? session.SmartBefore?.DeviceModel, bus, session.SmartBefore);
        var expectedSpeed = DrivePerformanceProfile.For(media, bus, card?.Capacity ?? session.SmartBefore?.TotalSize ?? 0).WriteFloor;
        if (hasWritePhase && expectedSpeed > 0 && session.AverageWriteSpeedMBps > 0)
        {
            var speedRatio = session.AverageWriteSpeedMBps / expectedSpeed;
            if (speedRatio < 0.5) score -= (0.5 - speedRatio) * 60;
        }

        score = Math.Clamp(score, 0, 100);

        var grade = score switch
        {
            >= 90 => "A",
            >= 80 => "B",
            >= 70 => "C",
            >= 55 => "D",
            >= 40 => "E",
            _ => "F"
        };

        return (grade, score);
    }

    // ──────────────────────────────────────────────
    //  Utility methods
    // ──────────────────────────────────────────────

    private static string FormatCapacity(long bytes)
    {
        if (bytes >= 1_000_000_000_000L) return $"{bytes / 1_000_000_000_000.0:F2} TB";
        if (bytes >= 1_000_000_000L) return $"{bytes / 1_000_000_000.0:F2} GB";
        if (bytes >= 1_000_000L) return $"{bytes / 1_000_000.0:F2} MB";
        return $"{bytes} B";
    }

    private string GenerateRecommendation(TestSession session, string effectiveGrade, double effectiveScore, bool recommended)
    {
        var completion = ClassifyTestCompletion(session);
        if (completion.IsDeviceFailure)
        {
            var phase = string.IsNullOrWhiteSpace(completion.FailurePhase) ? "neznámá fáze" : completion.FailurePhase;
            var reason = string.IsNullOrWhiteSpace(completion.FailureReason) ? "důvod není k dispozici" : completion.FailureReason;
            return $"Test SELHAL nebo nemohl být dokončen kvůli chybě zařízení/I/O. Fáze selhání: {phase}. Důvod: {reason}. Zařízení je nefunkční, nespolehlivé nebo nevhodné k dalšímu používání; doporučení: zařízení vyřadit z provozu a nepoužívat pro žádná data.";
        }

        if (completion.IsUserCancelled)
        {
            return "Test byl ručně přerušen uživatelem a nebyl dokončen. Samotné uživatelské zrušení není vyhodnoceno jako porucha disku; pro rozhodnutí o stavu zařízení je nutné test opakovat nebo vyhodnotit jiné diagnostické údaje.";
        }

        if (IsSmartOnlyDiagnostic(session))
        {
            var criticalSummary = BuildSmartOnlyCriticalSummary(session);
            if (HasCriticalRetirementSignals(session, effectiveGrade, effectiveScore))
            {
                return $"Certifikát je založen pouze na aktuální SMART diagnostice; nebyl proveden povrchový ani sanitizační test. SMART ukazuje kritický/nebezpečný stav ({criticalSummary}). Disk NENÍ vhodný k dalšímu používání; doporučení: zařízení vyřadit.";
            }

            return $"Certifikát je založen pouze na aktuální SMART diagnostice; nebyl proveden povrchový ani sanitizační test. SMART neobsahuje jednoznačný kritický závěr ({criticalSummary}). Bez povrchového nebo sanitizačního testu nejde potvrdit stav média mimo rozsah SMART údajů.";
        }

        var hasCriticalSignals = HasCriticalRetirementSignals(session, effectiveGrade, effectiveScore);
        if (hasCriticalSignals)
        {
            return _locale?.GetString(
                "CertificatePdf.Recommendation.Retire",
                "Disk NENÍ vhodný k dalšímu používání. Doporučení: okamžitě vyřadit z provozu, nepoužívat pro žádná data a případná důležitá data obnovovat pouze ze záloh. Test sice mohl technicky doběhnout, ale výsledná známka/SMART/stally ukazují na kritickou degradaci média.")
                ?? "Disk NENÍ vhodný k dalšímu používání. Doporučení: okamžitě vyřadit z provozu, nepoužívat pro žádná data a případná důležitá data obnovovat pouze ze záloh. Test sice mohl technicky doběhnout, ale výsledná známka/SMART/stally ukazují na kritickou degradaci média.";
        }

        // Seek latency and read throughput are performance observations.
        // A slow seek or a slow read is not, by itself, proof that the disk is
        // unsafe for data or that the medium must be discarded.
        if (session.TestType == TestType.Seek)
        {
            return $"Seek test: známka {effectiveGrade}, skóre {effectiveScore:F0}/100. " +
                "Hodnocení vychází z latence, stability a chyb vyhledávání. " +
                "Samotná vyšší latence není důkazem fyzické poruchy. " +
                "Pro spolehlivost zohledněte SMART, chyby I/O a případný povrchový test.";
        }

        if (session.TestType is TestType.QuickRead or TestType.FullRead)
        {
            return $"Čtecí test bez zápisu: známka {effectiveGrade}, skóre {effectiveScore:F0}/100. " +
                "Nebyla testována rychlost ani spolehlivost zápisu. " +
                "Pomalé čtení samo o sobě nepotvrzuje poškození média. " +
                "Pro úplnější posouzení použijte SMART a podle potřeby seek test.";
        }

        if (!recommended && IsCompletedSanitizationWithoutErrors(session) &&
            !HasWarningSmartSignals(session))
        {
            return _locale?.GetString(
                "CertificatePdf.Recommendation.PerformanceLimited",
                "Disk nesplnil výkonnostní kritéria. Nedoporučuje se pro náročný zápis; nízký výkon sám o sobě neprokazuje fyzickou poruchu. Zohledněte SMART a výsledky ověření.")
                ?? "Disk nesplnil výkonnostní kritéria. Nedoporučuje se pro náročný zápis; nízký výkon sám o sobě neprokazuje fyzickou poruchu. Zohledněte SMART a výsledky ověření.";
        }

        if (!recommended)
        {
            return _locale?.GetString(
                "CertificatePdf.Recommendation.NotRecommended",
                "Disk není doporučen k běžnému používání. Doporučujeme jej nenasazovat pro důležitá data, provést zálohu a zvážit výměnu. Výsledek testu nebo hodnocení neodpovídá bezpečnému provozu.")
                ?? "Disk není doporučen k běžnému používání. Doporučujeme jej nenasazovat pro důležitá data, provést zálohu a zvážit výměnu. Výsledek testu nebo hodnocení neodpovídá bezpečnému provozu.";
        }

        if (HasWarningSmartSignals(session))
        {
            return _locale?.GetString(
                "CertificatePdf.Recommendation.Worn",
                "Disk vykazuje známky opotřebení. Doporučujeme jej používat pouze s pravidelnou zálohou, sledovat SMART a při jakémkoli zhoršení jej vyměnit.")
                ?? "Disk vykazuje známky opotřebení. Doporučujeme jej používat pouze s pravidelnou zálohou, sledovat SMART a při jakémkoli zhoršení jej vyměnit.";
        }

        if (session.Errors.Count > 0 || session.WriteErrors > 0 || session.ReadErrors > 0 || session.VerificationErrors > 0)
        {
            return _locale?.GetString(
                "CertificatePdf.Recommendation.Errors",
                "Během testu byly detekovány chyby. Disk nepovažujte za plně důvěryhodný, dokud nebude problém vysvětlen opakovaným testem a kontrolou SMART.")
                ?? "Během testu byly detekovány chyby. Disk nepovažujte za plně důvěryhodný, dokud nebude problém vysvětlen opakovaným testem a kontrolou SMART.";
        }

        return _locale?.GetString(
            "CertificatePdf.Recommendation.Good",
            "Disk je v dobrém stavu a lze jej bezpečně používat.")
            ?? "Disk je v dobrém stavu a lze jej bezpečně používat.";
    }

    private static bool IsRecommendedForUse(TestSession session, string effectiveGrade, double effectiveScore)
    {
        var completion = ClassifyTestCompletion(session);
        return session.Result == TestResult.Pass
               && !completion.IsDeviceFailure
               && !completion.IsUserCancelled
               && !HasCriticalRetirementSignals(session, effectiveGrade, effectiveScore)
               && !string.Equals(effectiveGrade, "D", StringComparison.OrdinalIgnoreCase)
               && !(IsCompletedSanitizationWithoutErrors(session) &&
                   (effectiveGrade.Equals("E", StringComparison.OrdinalIgnoreCase) ||
                    effectiveGrade.Equals("F", StringComparison.OrdinalIgnoreCase) || effectiveScore < 40 ||
                    session.HealthAssessment == HealthAssessment.Critical));
    }

    private static bool IsSmartOnlyDiagnostic(TestSession session)
    {
        return session.TestType is TestType.SmartShort or TestType.SmartExtended or TestType.SmartConveyance
               && !session.IsDestructive
               && !string.IsNullOrWhiteSpace(session.Notes)
               && session.Notes.Contains("SMART-only", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildSmartOnlyCriticalSummary(TestSession session)
    {
        var smart = session.SmartBefore ?? session.SmartAfter;
        if (smart == null)
            return "SMART údaje nejsou v session dostupné.";

        var findings = new List<string>();
        if (smart.IsFailing) findings.Add("SMART overall-health hlásí selhání");
        if (!smart.IsHealthy) findings.Add("SMART health není v pořádku");
        if (smart.ReallocatedSectorCount is > 0) findings.Add($"realokované sektory: {smart.ReallocatedSectorCount}");
        if (smart.PendingSectorCount is > 0) findings.Add($"čekající sektory: {smart.PendingSectorCount}");
        if (smart.UncorrectableErrorCount is > 0) findings.Add($"neopravitelné chyby: {smart.UncorrectableErrorCount}");
        if (smart.MediaErrors is > 0) findings.Add($"NVMe media errors: {smart.MediaErrors}");
        if (smart.AvailableSpare is <= 10) findings.Add($"NVMe available spare: {smart.AvailableSpare}%");
        if (smart.PercentageUsed is >= 90) findings.Add($"NVMe percentage used: {smart.PercentageUsed}%");
        findings.AddRange(smart.FailingAttributes.Select(a => $"failing attribute: {a}"));

        foreach (var attr in smart.Attributes.Where(a => IsCriticalSmartAttribute(a.Id) && (!a.IsOk || a.RawValue > 0)).Take(8))
        {
            findings.Add($"{attr.Name} (ID {attr.Id}) = {attr.RawValue}, stav {(attr.IsOk ? "OK" : "Warning")}");
        }

        return findings.Count == 0
            ? "Nebyly nalezeny kritické SMART atributy ani failing SMART závěr."
            : "Kritické SMART závěry/atributy: " + string.Join(", ", findings.Distinct());
    }

    private static TestCompletionClassification ClassifyTestCompletion(TestSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var cancellationSignals = new[] { "cancel", "cancelled", "canceled", "zrušen", "zrusen", "user", "uživatel", "uzivatel", "přerušen", "prerusen" };
        var deviceSignals = new[] { "io", "i/o", "device", "disk", "read", "write", "verify", "raw", "usb", "timeout", "disappear", "odpoj", "čten", "cten", "zápis", "zapis", "zařízení", "zarizeni" };

        var firstError = session.Errors.FirstOrDefault();
        var failurePhase = firstError?.Phase;
        var failureReason = firstError == null
            ? session.Notes
            : string.Join(" ", new[] { firstError.Message, firstError.Details }.Where(v => !string.IsNullOrWhiteSpace(v)));

        var allText = string.Join(" ", new[]
        {
            session.Status.ToString(),
            session.Result.ToString(),
            session.Notes ?? string.Empty,
            firstError?.Phase ?? string.Empty,
            firstError?.ErrorCode ?? string.Empty,
            firstError?.Message ?? string.Empty,
            firstError?.Details ?? string.Empty
        });

        var isCancelledStatus = session.Status == TestStatus.Cancelled;
        var hasCancellationSignal = ContainsAny(allText, cancellationSignals);
        var hasDeviceSignal = ContainsAny(allText, deviceSignals) || session.Errors.Any(e => e.IsCritical);
        var hasDeviceFailureResult = session.Result == TestResult.Fail || session.Status == TestStatus.Failed;

        var isUserCancelled = isCancelledStatus || (hasCancellationSignal && !hasDeviceFailureResult);
        var isDeviceFailure = !isUserCancelled && hasDeviceFailureResult && (hasDeviceSignal || session.Errors.Count > 0 || session.WriteErrors > 0 || session.ReadErrors > 0 || session.VerificationErrors > 0);

        return new TestCompletionClassification(isDeviceFailure, isUserCancelled, failurePhase, failureReason);
    }

    private static string BuildCertificateNotes(TestSession session, TestCompletionClassification completion)
    {
        var notes = new List<string>();

        if (IsSmartOnlyDiagnostic(session))
        {
            notes.Add("SMART-only certifikát: nebyl proveden povrchový ani sanitizační test.");
            notes.Add("Závěr vychází pouze z aktuálně načtené SMART diagnostiky.");
            notes.Add(BuildSmartOnlyCriticalSummary(session));
        }

        if (completion.IsDeviceFailure)
        {
            notes.Add("Test selhal nebo nemohl být dokončen kvůli skutečné chybě zařízení/I/O.");
            if (!string.IsNullOrWhiteSpace(completion.FailurePhase))
                notes.Add($"Fáze selhání: {completion.FailurePhase}.");
            if (!string.IsNullOrWhiteSpace(completion.FailureReason))
                notes.Add($"Důvod/chyba: {completion.FailureReason}.");
            notes.Add("Zařízení je nefunkční, nespolehlivé nebo nevhodné k dalšímu používání; doporučení: vyřadit.");
        }
        else if (completion.IsUserCancelled)
        {
            notes.Add("Test byl ručně přerušen uživatelem a nebyl dokončen.");
            notes.Add("Uživatelské zrušení samo o sobě není hodnoceno jako porucha disku.");
        }

        if (!string.IsNullOrWhiteSpace(session.Notes))
            notes.Add(session.Notes);

        foreach (var error in session.Errors.Take(5))
        {
            var phase = string.IsNullOrWhiteSpace(error.Phase) ? "neznámá fáze" : error.Phase;
            var code = string.IsNullOrWhiteSpace(error.ErrorCode) ? "ERR" : error.ErrorCode;
            var message = string.IsNullOrWhiteSpace(error.Message) ? error.Details : error.Message;
            if (!string.IsNullOrWhiteSpace(message))
                notes.Add($"{phase}/{code}: {message}");
        }

        return notes.Count == 0 ? (session.Notes ?? string.Empty) : string.Join("; ", notes);
    }

    private static bool ContainsAny(string text, IEnumerable<string> needles)
    {
        return needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    private readonly record struct TestCompletionClassification(
        bool IsDeviceFailure,
        bool IsUserCancelled,
        string? FailurePhase,
        string? FailureReason);

    private static string SelectWorseGrade(string? sessionGrade, string calculatedGrade)
    {
        if (string.IsNullOrWhiteSpace(sessionGrade) || sessionGrade == "?")
        {
            return calculatedGrade;
        }

        return GradeRank(sessionGrade) >= GradeRank(calculatedGrade)
            ? sessionGrade.Trim().ToUpperInvariant()
            : calculatedGrade;
    }

    private static int GradeRank(string? grade)
    {
        return string.IsNullOrWhiteSpace(grade) ? 6 : char.ToUpperInvariant(grade.Trim()[0]) switch
        {
            'A' => 1,
            'B' => 2,
            'C' => 3,
            'D' => 4,
            'E' => 5,
            'F' => 6,
            _ => 6
        };
    }

    // A completed zero-fill/verification without recorded errors may receive a
    // low score solely for throughput. Keep independent SMART and stall checks.
    private static bool IsCompletedSanitizationWithoutErrors(TestSession session) =>
        session.TestType == TestType.Sanitization &&
        session.Status == TestStatus.Completed &&
        session.Result == TestResult.Pass &&
        session.ReadErrors == 0 && session.WriteErrors == 0 &&
        session.VerificationErrors == 0 && session.Errors.Count == 0;

    private static bool HasCriticalRetirementSignals(TestSession session, string effectiveGrade, double effectiveScore)
    {
        bool performanceOnly = session.TestType is TestType.Seek or TestType.QuickRead
            or TestType.FullRead or TestType.SurfaceScan || IsCompletedSanitizationWithoutErrors(session);
        if (session.Result == TestResult.Fail ||
            session.Status == TestStatus.Failed ||
            session.ReadErrors > 0 || session.WriteErrors > 0 ||
            session.VerificationErrors > 0 || session.Errors.Any(e => e.IsCritical) ||
            (!performanceOnly &&
                (string.Equals(effectiveGrade, "E", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(effectiveGrade, "F", StringComparison.OrdinalIgnoreCase) ||
                 effectiveScore < 40 ||
                 session.HealthAssessment == HealthAssessment.Critical)))
        {
            return true;
        }

        if (session.SmartBefore?.IsFailing == true ||
            session.SmartBefore?.IsHealthy == false ||
            session.SmartAfter?.IsFailing == true ||
            session.SmartAfter?.IsHealthy == false)
        {
            return true;
        }

        if (session.SmartBefore?.UncorrectableErrorCount is > 0 ||
            session.SmartBefore?.MediaErrors is > 0 ||
            session.SmartAfter?.UncorrectableErrorCount is > 0 ||
            session.SmartAfter?.MediaErrors is > 0)
        {
            return true;
        }

        if (HasConfirmedCriticalChange(session))
        {
            return true;
        }

        if (SmartDelta(session.SmartBefore?.ReallocatedSectorCount, session.SmartAfter?.ReallocatedSectorCount) > 0 ||
            SmartDelta(session.SmartBefore?.PendingSectorCount, session.SmartAfter?.PendingSectorCount) > 0 ||
            SmartDelta(session.SmartBefore?.UncorrectableErrorCount, session.SmartAfter?.UncorrectableErrorCount) > 0 ||
            SmartDelta(session.SmartBefore?.MediaErrors, session.SmartAfter?.MediaErrors) > 0)
        {
            return true;
        }

        // Use the database-level stall count (StalledSampleCount) when available,
        // which is set by CertificateExportService from GetSpeedSampleStallInfoAsync.
        // Fall back to scanning the in-memory samples (now downsampled) only when
        // StalledSampleCount was not populated (e.g. older code paths).
        var stallCount = session.StalledSampleCount > 0
            ? session.StalledSampleCount
            : session.WriteSamples.Count(s => s.IsStalled) + session.ReadSamples.Count(s => s.IsStalled);
        if (stallCount >= 3)
        {
            return true;
        }

        if (!performanceOnly && !string.IsNullOrWhiteSpace(session.Notes) &&
            (session.Notes.Contains("krit", StringComparison.OrdinalIgnoreCase) ||
             session.Notes.Contains("failure", StringComparison.OrdinalIgnoreCase) ||
             session.Notes.Contains("failing", StringComparison.OrdinalIgnoreCase) ||
             session.Notes.Contains("vyřad", StringComparison.OrdinalIgnoreCase) ||
             session.Notes.Contains("vyrad", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static bool HasWarningSmartSignals(TestSession session)
    {
        return session.SmartBefore?.ReallocatedSectorCount is > 0 ||
               session.SmartBefore?.PendingSectorCount is > 0 ||
               session.SmartAfter?.ReallocatedSectorCount is > 0 ||
               session.SmartAfter?.PendingSectorCount is > 0 ||
               HasConfirmedCriticalChange(session);
    }

    private static int SmartDelta(int? before, int? after) =>
        before.HasValue && after.HasValue && after.Value > before.Value ? after.Value - before.Value : 0;

    private static bool HasConfirmedCriticalChange(TestSession session)
    {
        // Old releases represented a single snapshot as a change from zero.
        foreach (var change in session.SmartChanges.Where(c => IsCriticalSmartAttribute(c.AttributeId) && c.Change > 0))
        {
            long? baseline = change.AttributeId switch
            {
                5 => session.SmartBefore?.ReallocatedSectorCount,
                197 => session.SmartBefore?.PendingSectorCount,
                198 => session.SmartBefore?.UncorrectableErrorCount,
                187 => session.SmartBefore?.MediaErrors,
                _ => session.SmartBefore?.Attributes.FirstOrDefault(a => a.Id == change.AttributeId)?.RawValue
            };
            if (change.ValueBefore == 0 && baseline is > 0 && change.ValueAfter == baseline.Value)
                continue;
            if (change.ValueBefore == 0 && !baseline.HasValue)
                continue;
            return true;
        }
        return false;
    }

    private static bool IsCriticalSmartAttribute(int attributeId) => attributeId is 5 or 187 or 197 or 198 or 199;
    private static string ResolveDisplaySerial(string? smartSerial, string? storedSerial)
    {
        if (!string.IsNullOrWhiteSpace(smartSerial)) return smartSerial;
        if (!string.IsNullOrWhiteSpace(storedSerial)) return storedSerial;
        return "-";
    }

    private static void PopulateAdvancedTestMetrics(DiskCertificate certificate, TestSession session)
    {
        TryPopulateSeekMetrics(certificate, session);
        TryPopulateSanitizationComparisonMetrics(certificate, session);
        DiskChecker.Core.Services.AbsoluteCertificateDetails.Hydrate(certificate, session);
    }

    private static void TryPopulateSeekMetrics(DiskCertificate certificate, TestSession session)
    {
        if (string.IsNullOrWhiteSpace(session.SeekResultsJson))
            return;

        // The historical JSON envelope can embed every single seek operation.
        // Large tests must rely on bounded SQL queries rather than deserializing
        // an unbounded object graph during certificate generation.
        const int MaxInlineSeekJsonChars = 2_000_000;
        if (session.SeekResultsJson.Length > MaxInlineSeekJsonChars)
            return;

        List<SeekTestResult> seekResults;
        try
        {
            var singleResult = JsonSerializer.Deserialize<SeekTestResult>(session.SeekResultsJson);
            if (singleResult?.IsCompleted == true || singleResult?.SeekCount > 0 || singleResult?.AverageLatencyMs > 0)
            {
                seekResults = new List<SeekTestResult> { singleResult };
            }
            else
            {
                var envelope = JsonSerializer.Deserialize<SeekResultsEnvelope>(session.SeekResultsJson);
                seekResults = new List<SeekTestResult>();
                if (envelope?.FullStroke != null) seekResults.Add(envelope.FullStroke);
                if (envelope?.Random != null) seekResults.Add(envelope.Random);
                if (envelope?.Skip != null) seekResults.Add(envelope.Skip);
            }
        }
        catch (JsonException)
        {
            return;
        }

        seekResults = seekResults
            .Where(r => r != null && (r.SeekCount > 0 || r.AverageLatencyMs > 0 || r.Samples.Count > 0))
            .ToList();
        if (seekResults.Count == 0)
            return;

        var successfulSamples = seekResults
            .SelectMany(r => r.Samples)
            .Where(s => !s.HasError && s.LatencyMs > 0)
            .OrderBy(s => s.Index)
            .ToList();
        var latencies = successfulSamples.Select(s => s.LatencyMs).OrderBy(v => v).ToList();

        if (latencies.Count > 0)
        {
            var avg = latencies.Average();
            certificate.SeekAvgLatencyMs ??= avg;
            certificate.SeekMinLatencyMs ??= latencies[0];
            certificate.SeekMaxLatencyMs ??= latencies[^1];
            certificate.SeekStdDevLatencyMs ??= Math.Sqrt(latencies.Average(v => Math.Pow(v - avg, 2)));
            certificate.SeekMedianLatencyMs ??= PercentileSorted(latencies, 0.50);
            certificate.SeekP95LatencyMs ??= PercentileSorted(latencies, 0.95);
            certificate.SeekP99LatencyMs ??= PercentileSorted(latencies, 0.99);
            certificate.SeekLatencyPoints = DownsampleSpeeds(successfulSamples.Select(s => s.LatencyMs), MaxChartPoints);
        }
        else
        {
            var averageLatencies = seekResults.Select(r => r.AverageLatencyMs).Where(v => v > 0).ToList();
            if (averageLatencies.Count > 0)
            {
                certificate.SeekAvgLatencyMs ??= averageLatencies.Average();
                certificate.SeekMinLatencyMs ??= seekResults.Where(r => r.MinLatencyMs > 0).Select(r => r.MinLatencyMs).DefaultIfEmpty(0).Min();
                certificate.SeekMaxLatencyMs ??= seekResults.Where(r => r.MaxLatencyMs > 0).Select(r => r.MaxLatencyMs).DefaultIfEmpty(0).Max();
                certificate.SeekStdDevLatencyMs ??= Math.Sqrt(averageLatencies.Average(v => Math.Pow(v - certificate.SeekAvgLatencyMs.Value, 2)));
                certificate.SeekMedianLatencyMs ??= seekResults.Where(r => r.MedianLatencyMs > 0).Select(r => r.MedianLatencyMs).DefaultIfEmpty(certificate.SeekAvgLatencyMs.Value).Average();
                certificate.SeekP95LatencyMs ??= seekResults.Where(r => r.P95LatencyMs > 0).Select(r => r.P95LatencyMs).DefaultIfEmpty(certificate.SeekAvgLatencyMs.Value).Max();
                certificate.SeekP99LatencyMs ??= seekResults.Where(r => r.P99LatencyMs > 0).Select(r => r.P99LatencyMs).DefaultIfEmpty(certificate.SeekP95LatencyMs ?? certificate.SeekAvgLatencyMs.Value).Max();
            }
        }

        certificate.SeekTotalCount ??= seekResults.Sum(r => Math.Max(r.SeekCount, r.Samples.Count));
        certificate.SeekErrorCount ??= seekResults.Sum(r => Math.Max(0, r.ErrorCount));
        certificate.SeekTypeSummaries = seekResults
            .Select(r => BuildSeekTypeSummary(r))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        if (string.IsNullOrWhiteSpace(certificate.SeekTestSummary) && certificate.SeekTypeSummaries.Count > 0)
            certificate.SeekTestSummary = string.Join(" | ", certificate.SeekTypeSummaries);

        if (certificate.ErrorCount <= 0)
            certificate.ErrorCount = certificate.SeekErrorCount ?? 0;
    }
    private static void TryPopulateSanitizationComparisonMetrics(DiskCertificate certificate, TestSession session)
    {
        if (string.IsNullOrWhiteSpace(session.Sanitize1ResultJson) && string.IsNullOrWhiteSpace(session.Sanitize2ResultJson))
            return;

        SanitizationResult? sanitize1 = null;
        SanitizationResult? sanitize2 = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(session.Sanitize1ResultJson))
                sanitize1 = JsonSerializer.Deserialize<SanitizationResult>(session.Sanitize1ResultJson);
            if (!string.IsNullOrWhiteSpace(session.Sanitize2ResultJson))
                sanitize2 = JsonSerializer.Deserialize<SanitizationResult>(session.Sanitize2ResultJson);
        }
        catch (JsonException)
        {
            return;
        }

        if (sanitize1 == null && sanitize2 == null)
            return;

        certificate.SanitizationPerformed = true;
        certificate.SanitizationMethod ??= "Zero-fill + verify (2×)";

        if (sanitize1 != null)
        {
            certificate.Sanitize1AvgWriteMBps ??= sanitize1.WriteSpeedMBps;
            certificate.Sanitize1AvgReadMBps ??= sanitize1.ReadSpeedMBps;
            certificate.Sanitize1Errors ??= sanitize1.ErrorsDetected;
        }

        if (sanitize2 != null)
        {
            certificate.Sanitize2AvgWriteMBps ??= sanitize2.WriteSpeedMBps;
            certificate.Sanitize2AvgReadMBps ??= sanitize2.ReadSpeedMBps;
            certificate.Sanitize2Errors ??= sanitize2.ErrorsDetected;
            certificate.DataVerified = sanitize2.Success;
            certificate.FileSystem ??= sanitize2.FileSystem;
            certificate.VolumeLabel ??= sanitize2.VolumeLabel;
        }

        if (certificate.Sanitize1AvgWriteMBps > 0 && certificate.Sanitize2AvgWriteMBps > 0)
        {
            certificate.WriteSpeedChangePercent ??= (certificate.Sanitize2AvgWriteMBps.Value - certificate.Sanitize1AvgWriteMBps.Value)
                / certificate.Sanitize1AvgWriteMBps.Value * 100;
        }

        if (certificate.Sanitize1AvgReadMBps > 0 && certificate.Sanitize2AvgReadMBps > 0)
        {
            certificate.ReadSpeedChangePercent ??= (certificate.Sanitize2AvgReadMBps.Value - certificate.Sanitize1AvgReadMBps.Value)
                / certificate.Sanitize1AvgReadMBps.Value * 100;
        }

        var finalSanitize = sanitize2 ?? sanitize1;
        if (finalSanitize != null)
        {
            if (certificate.AvgWriteSpeed <= 0)
                certificate.AvgWriteSpeed = finalSanitize.WriteSpeedMBps;
            if (certificate.MaxWriteSpeed <= 0)
                certificate.MaxWriteSpeed = finalSanitize.WriteSpeedMBps;
            if (certificate.AvgReadSpeed <= 0)
                certificate.AvgReadSpeed = finalSanitize.ReadSpeedMBps;
            if (certificate.MaxReadSpeed <= 0)
                certificate.MaxReadSpeed = finalSanitize.ReadSpeedMBps;
        }

        if (certificate.ErrorCount <= 0)
        {
            certificate.ErrorCount = Math.Max(0, certificate.Sanitize1Errors ?? 0) + Math.Max(0, certificate.Sanitize2Errors ?? 0);
        }
    }

    private sealed class SeekResultsEnvelope
    {
        public SeekTestResult? FullStroke { get; set; }
        public SeekTestResult? Random { get; set; }
        public SeekTestResult? Skip { get; set; }
    }

    private static string BuildSeekTypeSummary(SeekTestResult r)
    {
        var samples = r.Samples.Where(s => !s.HasError && s.LatencyMs > 0).Select(s => s.LatencyMs).OrderBy(v => v).ToList();
        var min = FirstPositive(r.MinLatencyMs, samples.Count > 0 ? samples[0] : 0);
        var avg = FirstPositive(r.AverageLatencyMs, samples.Count > 0 ? samples.Average() : 0);
        var max = FirstPositive(r.MaxLatencyMs, samples.Count > 0 ? samples[^1] : 0);
        var median = FirstPositive(r.MedianLatencyMs, samples.Count > 0 ? PercentileSorted(samples, 0.50) : 0);
        var p95 = FirstPositive(r.P95LatencyMs, samples.Count > 0 ? PercentileSorted(samples, 0.95) : 0);
        var p99 = FirstPositive(r.P99LatencyMs, samples.Count > 0 ? PercentileSorted(samples, 0.99) : 0);
        var std = FirstPositive(r.LatencyStdDevMs, samples.Count > 0 ? Math.Sqrt(samples.Average(v => Math.Pow(v - avg, 2))) : 0);
        var count = Math.Max(r.SeekCount, samples.Count);
        return $"{r.TestType}: seeks {count}, min {min:F2} ms, avg {avg:F2} ms, max {max:F2} ms, median {median:F2} ms, P95 {p95:F2} ms, P99 {p99:F2} ms, σ {std:F2} ms, errors {r.ErrorCount}";
    }

    private static double PercentileSorted(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0) return 0;
        var index = (int)Math.Clamp(Math.Ceiling(sortedValues.Count * percentile) - 1, 0, sortedValues.Count - 1);
        return sortedValues[index];
    }

    private static double FirstPositive(params double[] values)
    {
        foreach (var value in values)
        {
            if (value > 0) return value;
        }
        return 0;
    }
    private static bool IsCriticalAttribute(int attributeId)
    {
        return attributeId is 5 or 196 or 197 or 198 or 10 or 187 or 188 or 1 or 7 or 9 or 194;
    }

    private static SKColor GetGradeColor(string grade)
    {
        return grade?.ToUpperInvariant() switch
        {
            "A" => new SKColor(5, 150, 105),
            "B" => new SKColor(59, 130, 246),
            "C" => new SKColor(245, 158, 11),
            "D" => new SKColor(249, 115, 22),
            "E" => new SKColor(220, 38, 38),
            "F" => new SKColor(185, 28, 28),
            _ => new SKColor(100, 100, 100)
        };
    }

    private static string TrimValue(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return "-";
        return value.Length <= maxLength ? value : value[..maxLength] + "…";
    }

    private static int? GetSmartAttributeValue(TestSession session, int attributeId)
    {
        var raw = session.SmartBefore?.Attributes?.FirstOrDefault(a => a.Id == attributeId)?.RawValue;
        return raw.HasValue ? (int?)raw.Value : null;
    }

    public async Task<string?> GenerateAndStoreChartImageAsync(TestSession session, CancellationToken cancellationToken = default)
    {
        if (session.WriteSamples.Count == 0 && session.ReadSamples.Count == 0)
            return null;

        var basePath = await ResolveCertificateBasePathAsync().ConfigureAwait(false);
        if (!Directory.Exists(basePath))
            return null;
        var chartCacheDirectory = Path.Combine(basePath, "ChartCache");
        Directory.CreateDirectory(chartCacheDirectory);
        TryAssignOwnershipToSudoUser(chartCacheDirectory);

        return await Task.Run(() =>
        {
            try
            {
                var fileName = $"chart_{session.SessionId:N}.png";
                var filePath = Path.Combine(chartCacheDirectory, fileName);

                RenderChartImage(session, filePath);
                return filePath;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to generate chart image for session {SessionId}", session.SessionId);
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void RenderChartImage(TestSession session, string filePath)
    {
        const int width = 800;
        const int height = 400;

        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        using var bgPaint = new SKPaint { Color = new SKColor(248, 250, 252), Style = SKPaintStyle.Fill };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var axisPaint = new SKPaint { Color = new SKColor(203, 213, 225), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
        using var writePaint = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, StrokeCap = SKStrokeCap.Round };
        using var readPaint = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, StrokeCap = SKStrokeCap.Round };
        using var font = ResolveFont(14, bold: false);
        using var textPaint = new SKPaint { Color = new SKColor(100, 100, 100), IsAntialias = true };

        float margin = 40;
        float chartW = width - 2 * margin;
        float chartH = height - 2 * margin;

        // Axes
        canvas.DrawLine(margin, margin, margin, height - margin, axisPaint);
        canvas.DrawLine(margin, height - margin, width - margin, height - margin, axisPaint);

        // Preserve zero-speed stalls instead of deleting them from the PDF.
        var writeSamples = session.WriteSamples
            .Where(s => s.SpeedMBps > 0 || s.IsStalled || s.ProgressPercent > 0)
            .OrderBy(s => s.ProgressPercent).ToList();
        var readSamples = session.ReadSamples
            .Where(s => s.SpeedMBps > 0 || s.IsStalled || s.ProgressPercent > 0)
            .OrderBy(s => s.ProgressPercent).ToList();
        var maxSpeed = Math.Max(
            writeSamples.Count > 0 ? writeSamples.Max(s => s.SpeedMBps) : 0,
            readSamples.Count > 0 ? readSamples.Max(s => s.SpeedMBps) : 0);
        if (maxSpeed <= 0) maxSpeed = 1;

        void DrawLine(List<SpeedSample> samples, SKPaint paint)
        {
            if (samples.Count < 2) return;
            using var path = new SKPath();
            var hasSpatialProgress = samples[^1].ProgressPercent - samples[0].ProgressPercent > 0.001;
            for (int i = 0; i < samples.Count; i++)
            {
                var ratio = hasSpatialProgress
                    ? Math.Clamp(samples[i].ProgressPercent, 0d, 100d) / 100d
                    : i / (double)(samples.Count - 1);
                float x = margin + (float)(ratio * chartW);
                float y = height - margin - (float)((samples[i].IsStalled ? 0d : samples[i].SpeedMBps) / maxSpeed * chartH);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }
            canvas.DrawPath(path, paint);
        }

        DrawLine(writeSamples, writePaint);
        DrawLine(readSamples, readPaint);

        // Labels
        DrawText(canvas, $"{maxSpeed:F0} MB/s", margin - 30, margin, font, textPaint);
        DrawText(canvas, "0", margin - 10, height - margin, font, textPaint);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(filePath);
        data.SaveTo(fs);
        TryAssignOwnershipToSudoUser(filePath);
    }

    public Task<string?> EnsureChartImageAsync(TestSession session, CancellationToken cancellationToken = default)
    {
        // Check if chart image already exists
        if (!string.IsNullOrWhiteSpace(session.ChartImagePath) && File.Exists(session.ChartImagePath))
            return Task.FromResult<string?>(session.ChartImagePath);

        // Generate new chart image
        return GenerateAndStoreChartImageAsync(session, cancellationToken);
    }

    public async Task<string> GenerateLabelAsync(DiskCertificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var basePath = await ResolveCertificateBasePathAsync().ConfigureAwait(false);
        if (!Directory.Exists(basePath))
            throw new DirectoryNotFoundException($"Certificate destination is unavailable: {basePath}");
        var labelsDirectory = Path.Combine(basePath, "Labels");
        Directory.CreateDirectory(labelsDirectory);
        TryAssignOwnershipToSudoUser(labelsDirectory);

        return await Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(certificate.CertificateNumber))
                certificate.CertificateNumber = $"TMP-{DateTime.UtcNow:yyyyMMddHHmmss}";

            var safeSerial = SanitizeFileName(certificate.SerialNumber ?? "NOSN");
            var datePart = certificate.GeneratedAt.ToString("yyyyMMdd");
            var fileName = $"{safeSerial}_{datePart}_label.png";
            var filePath = Path.Combine(labelsDirectory, fileName);

            const int labelWidth = 600;
            const int labelHeight = 300;

            using var surface = SKSurface.Create(new SKImageInfo(labelWidth, labelHeight));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);

            using var titleFont = ResolveFont(24, bold: true);
            using var valueFont = ResolveFont(14, bold: false);
            using var gradeFont = ResolveFont(64, bold: true);
            using var smallFont = ResolveFont(14, bold: false);
            using var chartLabelFont = ResolveFont(13, bold: false);

            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var accentPaint = new SKPaint { Color = new SKColor(15, 76, 129), IsAntialias = true };
            using var borderPaint = new SKPaint { Color = new SKColor(210, 215, 223), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f };

            var gradeColor = GetGradeColor(certificate.Grade);
            using var gradePaint = new SKPaint { Color = gradeColor, IsAntialias = true };
            using var gradeStrokePaint = new SKPaint { Color = gradeColor, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4f };

            // Border
            canvas.DrawRect(10, 10, labelWidth - 20, labelHeight - 20, borderPaint);

            // Title
            DrawText(canvas, _locale?.GetString("CertificatePdf.Label.Title", "CERTIFIKÁT KVALITY DISKU") ?? "CERTIFIKÁT KVALITY DISKU", 20, 20, titleFont, accentPaint);

            // Info
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Model", "Model: {0}") ?? "Model: {0}", certificate.DiskModel), 20, 60, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.SerialNumber", "S/N: {0}") ?? "S/N: {0}", certificate.SerialNumber), 20, 84, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Capacity", "Kapacita: {0}") ?? "Kapacita: {0}", certificate.Capacity), 20, 108, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.GradeScore", "Známka: {0}  |  Skóre: {1:F0}/100") ?? "Známka: {0}  |  Skóre: {1:F0}/100", certificate.Grade, certificate.Score), 20, 132, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Date", "Datum: {0}") ?? "Datum: {0}", certificate.GeneratedAt.ToString("dd.MM.yyyy HH:mm")), 20, 156, valueFont, textPaint);

            // Grade seal
            float sealX = labelWidth - 160;
            float sealY = 40;
            float sealSize = 100f;

            var gradeText = certificate.Grade;
            float gradeTextWidth = gradeFont.MeasureText(gradeText);
            float gradeX = sealX + (sealSize - gradeTextWidth) / 2f;
            // Center vertically: DrawText adds font.Size, so we subtract it here
            float gradeY = sealY + (sealSize - gradeFont.Size) / 2f;
            DrawText(canvas, gradeText, gradeX, gradeY, gradeFont, gradePaint);

            // Footer
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Footer", "DiskChecker v1.0 | {0}") ?? "DiskChecker v1.0 | {0}", certificate.CertificateNumber), 20, labelHeight - 30, smallFont, textPaint);

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var fs = File.OpenWrite(filePath);
            data.SaveTo(fs);
            TryAssignOwnershipToSudoUser(filePath);

            if (_logger?.IsEnabled(LogLevel.Information) == true)
                _logger.LogInformation("Certificate label saved: {Path}", filePath);
            return filePath;
        });
    }

    private static List<double> DownsampleTemperatures(IReadOnlyList<TemperatureSample> samples, int targetPoints)
    {
        if (samples.Count <= targetPoints)
            return samples.Select(s => (double)s.TemperatureCelsius).ToList();

        var result = new List<double>(targetPoints);
        var bucketSize = samples.Count / (double)targetPoints;

        for (var i = 0; i < targetPoints; i++)
        {
            var start = (int)Math.Floor(i * bucketSize);
            var end = (int)Math.Floor((i + 1) * bucketSize);
            end = Math.Clamp(end, start + 1, samples.Count);

            var sum = 0;
            var count = 0;
            for (var j = start; j < end; j++) { sum += samples[j].TemperatureCelsius; count++; }
            result.Add(count > 0 ? sum / (double)count : samples[Math.Min(start, samples.Count - 1)].TemperatureCelsius);
        }
        return result;
    }

    private static string SanitizeFileName(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "NOSN";

        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new System.Text.StringBuilder(input.Length);
        foreach (var c in input)
        {
            if (Array.IndexOf(invalid, c) >= 0)
                sanitized.Append('_');
            else
                sanitized.Append(c);
        }

        var result = sanitized.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? "NOSN" : result;
    }
}
