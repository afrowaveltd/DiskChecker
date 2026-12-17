using System;
using System.Collections.Generic;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class ReportLocalizationTests
{
    private static ReportGenerationService Create(LocaleService locale) =>
        new(Substitute.For<IDiskCardRepository>(), new TestReportAnalysisService(),
            Substitute.For<ITestReportExporter>(), locale);

    private static TestSession Session() => new()
    {
        SessionId = Guid.NewGuid(),
        TestType = TestType.SurfaceScan,
        Status = TestStatus.Completed,
        StartedAt = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc),
        CompletedAt = new DateTime(2026, 12, 16, 10, 5, 0, DateTimeKind.Utc),
        Duration = TimeSpan.FromMinutes(5),
        BytesWritten = 1024L * 1024 * 1024,
        BytesRead = 1024L * 1024 * 1024,
        AverageWriteSpeedMBps = 120.5,
        MaxWriteSpeedMBps = 140.2,
        AverageReadSpeedMBps = 130.4,
        MaxReadSpeedMBps = 150.1,
        WriteErrors = 1,
        MaxTemperature = 42,
        AverageTemperature = 38.5,
        Grade = "B",
        Score = 84,
        Result = DiskChecker.Core.Models.TestResult.Pass,
        Errors = new List<TestError>()
    };

    private static CoreDriveInfo Drive() => new()
    {
        Model = "Synthetic SSD",
        SerialNumber = "SYNTH-1",
        Interface = "SATA",
        TotalSize = 512L * 1024 * 1024 * 1024,
        BusType = CoreBusType.Sata
    };

    [Fact]
    public void EnglishTerminalReportContainsNoCzechReportText()
    {
        var locale = new LocaleService();
        locale.SetLocale("en");

        var report = Create(locale).GenerateTerminalReport(Session(), Drive());

        Assert.Contains("DISK TEST REPORT", report);
        Assert.Contains("OVERALL RATING: [B]  Score: 84/100", report);
        Assert.Contains("DISK INFORMATION", report);
        Assert.Contains("Serial Number", report);
        Assert.Contains("TEST INFORMATION", report);
        Assert.Contains("PERFORMANCE METRICS", report);
        Assert.Contains("Write Errors", report);
        Assert.Contains("TEMPERATURE", report);
        Assert.Contains("RECOMMENDATIONS", report);
        Assert.Contains("Good condition", report);
        Assert.Contains("Generated:", report);
        Assert.DoesNotContain("ZPRÁVA O TESTU", report);
        Assert.DoesNotContain("CELKOVÉ HODNOCENÍ", report);
        Assert.DoesNotContain("Sériové číslo", report);
        Assert.DoesNotContain("DOPORUČENÍ", report);
        Assert.DoesNotContain("Vygenerováno", report);
    }

    [Fact]
    public void DefaultCatalogueKeepsCzechTerminalReport()
    {
        var report = Create(new LocaleService()).GenerateTerminalReport(Session(), Drive());

        Assert.Contains("ZPRÁVA O TESTU DISKU", report);
        Assert.Contains("CELKOVÉ HODNOCENÍ", report);
        Assert.Contains("DOPORUČENÍ", report);
        Assert.Contains("Dobrý stav", report);
    }
}
