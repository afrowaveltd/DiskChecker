using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Application.Services;
using System.Text;
using System.Text.Json;

namespace DiskChecker.Application.Services;

/// <summary>
/// Centralized service for generating reports for all types of tests and managing test records.
/// </summary>
public class ReportGenerationService
{
    private readonly IDiskCardRepository _diskCardRepository;
    private readonly TestReportAnalysisService _analysisService;
    private readonly ITestReportExporter _exporter;
    private readonly ILocaleProvider? _locale;

    public ReportGenerationService(
        IDiskCardRepository diskCardRepository,
        TestReportAnalysisService analysisService,
        ITestReportExporter exporter,
        ILocaleProvider? locale = null)
    {
        _diskCardRepository = diskCardRepository;
        _analysisService = analysisService;
        _exporter = exporter;
        _locale = locale;
    }

    private string L(string key, string fallback) =>
        _locale?.GetString(key, fallback) ?? fallback;

    /// <summary>
    /// Generates a comprehensive report for any type of test and saves it to the disk card.
    /// </summary>
    /// <param name="testSession">Test session data</param>
    /// <param name="driveInfo">Drive information</param>
    /// <returns>Generated test report</returns>
    public async Task<TestReport> GenerateAndSaveReportAsync(
        TestSession testSession, 
        CoreDriveInfo driveInfo)
    {
        // Create or update disk card
        var diskCard = await GetOrCreateDiskCardAsync(driveInfo, testSession.DiskCardId);
        
        // Update disk card with test results
        await UpdateDiskCardWithTestResults(diskCard, testSession);
        
        // Generate report data
        var reportData = CreateTestReportData(testSession, driveInfo);
        
        // Create TestReport model
        var testReport = new TestReport
        {
            ReportId = Guid.NewGuid(),
            TestDate = testSession.StartedAt,
            TestType = testSession.TestType.ToString(),
            Grade = testSession.Grade,
            Score = (int)testSession.Score,
            DriveModel = driveInfo.Model ?? diskCard.ModelName,
            SerialNumber = driveInfo.SerialNumber ?? diskCard.SerialNumber,
            AverageSpeed = testSession.AverageWriteSpeedMBps,
            PeakSpeed = testSession.MaxWriteSpeedMBps,
            Errors = testSession.Errors.Count + testSession.VerificationErrors,
            IsCompleted = testSession.Status == TestStatus.Completed
        };

        return testReport;
    }

    /// <summary>
    /// Gets or creates a disk card for the given drive.
    /// </summary>
    private async Task<DiskCard> GetOrCreateDiskCardAsync(CoreDriveInfo driveInfo, int diskCardId = 0)
    {
        DiskCard? card = null;
        
        // Try to find existing card
        if (diskCardId > 0)
        {
            card = await _diskCardRepository.GetByIdAsync(diskCardId);
        }
        
        if (card == null && !string.IsNullOrEmpty(driveInfo.SerialNumber))
        {
            card = await _diskCardRepository.GetBySerialNumberAsync(driveInfo.SerialNumber);
        }
        
        if (card == null)
        {
            // Create new card
            card = new DiskCard
            {
                ModelName = driveInfo.Model ?? "Unknown",
                SerialNumber = driveInfo.SerialNumber ?? "Unknown",
                DevicePath = driveInfo.Path,
                DiskType = DetermineDiskType(driveInfo),
                InterfaceType = driveInfo.Interface ?? "Unknown",
                Capacity = driveInfo.TotalSize,
                FirmwareVersion = driveInfo.FirmwareRevision ?? "Unknown",
                ConnectionType = driveInfo.BusType.ToString(),
                CreatedAt = DateTime.UtcNow,
                LastTestedAt = DateTime.UtcNow,
                OverallGrade = "?",
                OverallScore = 0,
                TestCount = 0,
                IsArchived = false
            };
            
            card = await _diskCardRepository.CreateAsync(card);
        }
        
        return card;
    }

    /// <summary>
    /// Updates disk card with test results.
    /// </summary>
    private async Task UpdateDiskCardWithTestResults(DiskCard diskCard, TestSession testSession)
    {
        // Update test count
        diskCard.TestCount++;
        diskCard.LastTestedAt = DateTime.UtcNow;
        
        // Update overall score and grade if this test is better
        if (testSession.Score > diskCard.OverallScore)
        {
            diskCard.OverallScore = testSession.Score;
            diskCard.OverallGrade = testSession.Grade;
        }
        
        // Save the updated card
        await _diskCardRepository.UpdateAsync(diskCard);
    }

    /// <summary>
    /// Creates test report data for export.
    /// </summary>
    private TestReportData CreateTestReportData(TestSession testSession, CoreDriveInfo driveInfo)
    {
        return new TestReportData
        {
            //SMART check would be added here if available
            Language = "cs-CZ"
        };
    }

    /// <summary>
    /// Determines disk type based on drive information.
    /// </summary>
    private string DetermineDiskType(CoreDriveInfo driveInfo)
    {
        if (driveInfo.MediaType == "Fixed hard disk media")
        {
            // Try to determine if it's SSD/NVMe based on other properties
            if (driveInfo.Model?.ToLowerInvariant().Contains("nvme") == true)
                return "NVMe";
            if (driveInfo.BusType == CoreBusType.Usb)
                return "HDD (USB)";
            return "HDD";
        }
        
        return driveInfo.MediaType ?? "Unknown";
    }

    /// <summary>
    /// Generates terminal-friendly report for any type of test.
    /// </summary>
    public string GenerateTerminalReport(TestSession testSession, CoreDriveInfo driveInfo)
    {
        var sb = new StringBuilder();
        var missing = L("Report.Label.NA", "N/A");

        sb.AppendLine("╔════════════════════════════════════════════════════════════════════════════════╗");
        sb.AppendLine(L("Report.Terminal.Title",
            "║                      ZPRÁVA O TESTU DISKU                                    ║"));
        sb.AppendLine("╚════════════════════════════════════════════════════════════════════════════════╝");
        sb.AppendLine();

        // Overall Grade
        sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            L("Report.Terminal.Overall", "📊 CELKOVÉ HODNOCENÍ: [{0}]  Skóre: {1}/100"),
            testSession.Grade, (int)testSession.Score));
        sb.AppendLine($"   {GetHealthAssessment(testSession)}");
        sb.AppendLine();

        // Disk Information
        sb.AppendLine(L("Report.Terminal.Section.DiskInfo",
            "╔─ INFORMACE O DISKU ────────────────────────────────────────────────────────────╗"));
        AppendReportRow(sb, L("Report.Label.Model", "Model"), driveInfo.Model ?? missing);
        AppendReportRow(sb, L("Report.Label.Serial", "Sériové číslo"), driveInfo.SerialNumber ?? missing);
        AppendReportRow(sb, L("Report.Label.Interface", "Rozhraní"), driveInfo.Interface ?? missing);
        AppendReportRow(sb, L("Report.Label.Type", "Typ"), DetermineDiskType(driveInfo));
        AppendReportRow(sb, L("Report.Label.Capacity", "Kapacita"), FormatBytes(driveInfo.TotalSize));
        sb.AppendLine("╚──────────────────────────────────────────────────────────────────────────────────╝");
        sb.AppendLine();

        // Test Information
        sb.AppendLine(L("Report.Terminal.Section.TestInfo",
            "╔─ INFORMACE O TESTU ────────────────────────────────────────────────────────────╗"));
        AppendReportRow(sb, L("Report.Label.TestType", "Typ testu"), testSession.TestType.ToString());
        AppendReportRow(sb, L("Report.Label.Status", "Stav"), testSession.Status.ToString());
        AppendReportRow(sb, L("Report.Label.Started", "Datum spuštění"),
            testSession.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"));
        if (testSession.CompletedAt.HasValue)
            AppendReportRow(sb, L("Report.Label.Completed", "Datum dokončení"),
                testSession.CompletedAt.Value.ToString("yyyy-MM-dd HH:mm:ss"));
        AppendReportRow(sb, L("Report.Label.Duration", "Doba trvání"),
            testSession.Duration.ToString("hh\\:mm\\:ss"));
        sb.AppendLine("╚──────────────────────────────────────────────────────────────────────────────────╝");
        sb.AppendLine();

        // Performance Metrics (if applicable)
        if (testSession.BytesWritten > 0 || testSession.BytesRead > 0)
        {
            sb.AppendLine(L("Report.Terminal.Section.Performance",
                "╔─ METRIKY VÝKONU ──────────────────────────────────────────────────────────────╗"));
            if (testSession.BytesWritten > 0)
            {
                AppendReportRow(sb, L("Report.Label.Written", "Zapsáno"),
                    FormatBytes(testSession.BytesWritten));
                AppendReportRow(sb, L("Report.Label.AverageWrite", "Průměr zápisu"),
                    $"{testSession.AverageWriteSpeedMBps:F2} MB/s");
                AppendReportRow(sb, L("Report.Label.MaxWrite", "Max zápisu"),
                    $"{testSession.MaxWriteSpeedMBps:F2} MB/s");
            }
            if (testSession.BytesRead > 0)
            {
                AppendReportRow(sb, L("Report.Label.Read", "Přečteno"),
                    FormatBytes(testSession.BytesRead));
                AppendReportRow(sb, L("Report.Label.AverageRead", "Průměr čtení"),
                    $"{testSession.AverageReadSpeedMBps:F2} MB/s");
                AppendReportRow(sb, L("Report.Label.MaxRead", "Max čtení"),
                    $"{testSession.MaxReadSpeedMBps:F2} MB/s");
            }
            sb.AppendLine("╚──────────────────────────────────────────────────────────────────────────────────╝");
            sb.AppendLine();
        }

        // Errors
        if (testSession.WriteErrors > 0 || testSession.ReadErrors > 0 || testSession.VerificationErrors > 0)
        {
            sb.AppendLine(L("Report.Terminal.Section.Errors",
                "╔─ CHYBY ────────────────────────────────────────────────────────────────────────╗"));
            if (testSession.WriteErrors > 0)
                AppendReportRow(sb, L("Report.Label.WriteErrors", "Chyby zápisu"),
                    testSession.WriteErrors.ToString());
            if (testSession.ReadErrors > 0)
                AppendReportRow(sb, L("Report.Label.ReadErrors", "Chyby čtení"),
                    testSession.ReadErrors.ToString());
            if (testSession.VerificationErrors > 0)
                AppendReportRow(sb, L("Report.Label.VerificationErrors", "Chyby ověření"),
                    testSession.VerificationErrors.ToString());
            sb.AppendLine("╚──────────────────────────────────────────────────────────────────────────────────╝");
            sb.AppendLine();
        }

        // Temperature
        if (testSession.MaxTemperature.HasValue)
        {
            sb.AppendLine(L("Report.Terminal.Section.Temperature",
                "╔─ TEPLOTA ──────────────────────────────────────────────────────────────────────╗"));
            AppendReportRow(sb, L("Report.Label.MaxTemperature", "Maximální"),
                $"{testSession.MaxTemperature}°C");
            if (testSession.AverageTemperature.HasValue)
                AppendReportRow(sb, L("Report.Label.AverageTemperature", "Průměrná"),
                    $"{testSession.AverageTemperature:F1}°C");
            sb.AppendLine("╚──────────────────────────────────────────────────────────────────────────────────╝");
            sb.AppendLine();
        }

        // Recommendations
        sb.AppendLine(L("Report.Terminal.Section.Recommendations",
            "╔─ DOPORUČENÍ ───────────────────────────────────────────────────────────────────╗"));
        sb.AppendLine($"║ {SafeFormat(GetRecommendation(testSession), 76)}║");
        sb.AppendLine("╚──────────────────────────────────────────────────────────────────────────────────╝");
        sb.AppendLine();

        // Footer
        sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            L("Report.Terminal.Generated", "Vygenerováno: {0:yyyy-MM-dd HH:mm:ss} (ID testu: {1})"),
            DateTime.Now, testSession.SessionId));

        return sb.ToString();
    }

    private static void AppendReportRow(StringBuilder sb, string label, string value) =>
        sb.AppendLine($"║ {label,-20}{SafeFormat(value, 65)}║");

    /// <summary>
    /// Gets health assessment based on test results.
    /// </summary>
    private string GetHealthAssessment(TestSession testSession) => testSession.Score switch
    {
        >= 95 => L("Report.Health.Excellent", "✅ VYNIKAJÍCÍ: Disk funguje dokonale bez chyb."),
        >= 90 => L("Report.Health.VeryGood", "✅ VELMI DOBRÝ: Disk funguje dobře s minimálními problémy."),
        >= 80 => L("Report.Health.Good", "✅ DOBRÝ: Disk je zdravý s malými variacemi výkonu."),
        >= 70 => L("Report.Health.Acceptable", "⚠️ PŘIJATELNÝ: Zjištěny některé problémy, monitorujte."),
        >= 60 => L("Report.Health.Poor", "❌ ŠPATNÝ: Zjištěny vážné problémy. Nedoporučuje se."),
        _ => L("Report.Health.Critical", "❌ KRITICKÝ: Disk má kritické problémy. Okamžitá výměna.")
    };

    /// <summary>
    /// Gets recommendation based on test results.
    /// </summary>
    private string GetRecommendation(TestSession testSession)
    {
        if (testSession.Result == TestResult.Fail)
            return L("Report.Recommendation.Fail", "❌ NEPROŠEL TESTEM - NEPOUŽÍVEJTE PRO KRITICKÁ DATA!");

        if (testSession.Errors.Count > 10 || testSession.VerificationErrors > 5)
            return L("Report.Recommendation.HighErrors", "⚠️ Vysoce chybové - pouze pro nekritické použití.");

        if (testSession.Score >= 90)
            return L("Report.Recommendation.Excellent", "✅ Výborný stav - doporučeno pro všechny účely.");

        if (testSession.Score >= 70)
            return L("Report.Recommendation.Good", "✅ Dobrý stav - vhodný pro běžné použití.");

        if (testSession.Score >= 50)
            return L("Report.Recommendation.Fair", "⚠️ Slabší výkon - vhodný pro méně náročné úlohy.");

        return L("Report.Recommendation.Poor", "❌ Špatný stav - vyžaduje pozornost.");
    }

    /// <summary>
    /// Formats bytes to human-readable format.
    /// </summary>
    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }

    /// <summary>
    /// Helper to safely format strings for fixed-width report columns.
    /// </summary>
    private static string SafeFormat(string? text, int width)
    {
        if (string.IsNullOrEmpty(text))
            text = "N/A";
        
        if (text.Length > width)
            return text[..(width - 3)] + "...";
        
        return text.PadRight(width);
    }
}