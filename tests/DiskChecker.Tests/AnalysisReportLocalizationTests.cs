using System;
using System.Collections.Generic;
using System.Linq;
using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class AnalysisReportLocalizationTests
{
    private static SurfaceTestResult Result() => new()
    {
        TestId = Guid.NewGuid().ToString(),
        DriveModel = "Synthetic HDD",
        DriveSerialNumber = "SYNTH-2",
        DriveManufacturer = "SynthCorp",
        DriveInterface = "SATA",
        DriveTotalBytes = 2L * 1024 * 1024 * 1024,
        CurrentTemperatureCelsius = 35,
        PowerOnHours = 1200,
        TotalBytesTested = 2L * 1024 * 1024 * 1024,
        AverageSpeedMbps = 100,
        PeakSpeedMbps = 120,
        ErrorCount = 0,
        StartedAtUtc = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc),
        CompletedAtUtc = new DateTime(2026, 12, 16, 10, 10, 0, DateTimeKind.Utc),
        Samples = Enumerable.Range(0, 10).Select(i => new SurfaceTestSample
        {
            ThroughputMbps = 100,
            TimestampUtc = new DateTime(2026, 12, 16, 10, i, 0, DateTimeKind.Utc)
        }).ToList()
    };

    [Fact]
    public void EnglishAnalysisReportAndHealthAssessmentContainNoCzechText()
    {
        var locale = new LocaleService();
        locale.SetLocale("en");
        var service = new TestReportAnalysisService(locale);

        var result = Result();
        var analytics = service.AnalyzeResult(result);
        var report = service.GenerateTerminalReport(result, analytics);

        Assert.Contains("Disk works perfectly", analytics.HealthAssessment);
        Assert.Contains("DISK TEST REPORT", report);
        Assert.Contains("OVERALL RATING", report);
        Assert.Contains("Manufacturer", report);
        Assert.Contains("RELIABILITY", report);
        Assert.Contains("RECOMMENDATIONS", report);
        Assert.Contains("suitable for production", report);
        Assert.Contains("Generated:", report);
        Assert.DoesNotContain("ZPRÁVA O TESTU", report);
        Assert.DoesNotContain("CELKOVÉ HODNOCENÍ", report);
        Assert.DoesNotContain("Výrobce", report);
        Assert.DoesNotContain("DOPORUČENÍ", report);
        Assert.DoesNotContain("Vygenerováno", report);
    }

    [Fact]
    public void DefaultAnalyzerKeepsCzechReportAndHealthText()
    {
        var service = new TestReportAnalysisService();
        var result = Result();
        var analytics = service.AnalyzeResult(result);
        var report = service.GenerateTerminalReport(result, analytics);

        Assert.Contains("VYNIKAJÍCÍ", analytics.HealthAssessment);
        Assert.Contains("ZPRÁVA O TESTU DISKU", report);
        Assert.Contains("CELKOVÉ HODNOCENÍ", report);
        Assert.Contains("DOPORUČENÍ", report);
    }
}
