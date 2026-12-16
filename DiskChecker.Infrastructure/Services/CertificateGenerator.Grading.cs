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

}
