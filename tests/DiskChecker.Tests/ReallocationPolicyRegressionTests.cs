using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;
using TestResult = DiskChecker.Core.Models.TestResult;

namespace DiskChecker.Tests;

public sealed class ReallocationPolicyRegressionTests
{
    [Theory]
    [InlineData("A", "E", "E")]
    [InlineData("E", "A", "E")]
    [InlineData("B", "C", "C")]
    [InlineData("F", "E", "F")]
    public void WorseGradeReallyReturnsWorseGrade(string first, string second, string expected)
        => Assert.Equal(expected, DiskCardTestService.GetWorseGrade(first, second));

    [Theory]
    [InlineData(3, false)]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void SmallStableReallocationDoesNotForceCriticalGrade(int count, bool limited)
    {
        var rating = new DiskChecker.Core.Services.QualityCalculator().CalculateQuality(Smart(count));
        Assert.NotNull(rating);
        Assert.Equal(limited, rating.Grade is QualityGrade.E or QualityGrade.F);
        Assert.Contains(rating.Warnings, warning => warning.Contains("Reallocated sectors"));
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public async Task LegacySnapshotIsNotRealGrowthButConfirmedIncreaseStillRetires(int after, bool retire)
    {
        var generator = new CertificateGenerator(Substitute.For<ILogger<CertificateGenerator>>(), Substitute.For<ISettingsService>());
        var session = new TestSession
        {
            Id = 1, DiskCardId = 1, TestType = TestType.Sanitization,
            Status = TestStatus.Completed, Result = TestResult.Pass,
            Grade = retire ? "E" : "B", Score = retire ? 55 : 88,
            HealthAssessment = HealthAssessment.Good,
            AverageWriteSpeedMBps = 96, AverageReadSpeedMBps = 96,
            SmartBefore = Smart(3), SmartAfter = Smart(after),
            SmartChanges = new List<SmartAttributeChange>
            {
                new() { AttributeId = 5, ValueBefore = 0, ValueAfter = 3, Change = 3 }
            }
        };
        var card = new DiskCard { Id = 1, DiskType = "HDD", Capacity = 500_000_000_000, SerialNumber = "EXAMPLE-HDD", ModelName = "Example HDD" };
        var cert = await generator.GenerateCertificateAsync(session, card);
        Assert.Equal(after, cert.ReallocatedSectors);
        Assert.Equal(!retire, cert.Recommended);
        if (retire)
            Assert.Contains("vyřadit", cert.RecommendationNotes, StringComparison.OrdinalIgnoreCase);
        else
            Assert.DoesNotContain("okamžitě vyřadit", cert.RecommendationNotes, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    public void ExpandedBundleRendersInBothLanguages(string language)
    {
        var seek = new DiskCertificate
        {
            DiskCardId = 1, TestSessionId = 1, DiskModel = "Example HDD", SerialNumber = "EXAMPLE-HDD",
            TestType = "Seek", SeekAvgLatencyMs = 18.7, SeekTotalCount = 3000,
            Grade = "B", Score = 65, PowerOnHours = 48052, PowerCycles = 75,
            ReallocatedSectors = 3, SmartPassed = true
        };
        var sanitize = new DiskCertificate
        {
            DiskCardId = 1, TestSessionId = 2, DiskModel = "Example HDD", SerialNumber = "EXAMPLE-HDD",
            TestType = "Sanitization", SanitizationPerformed = true, AvgReadSpeed = 95.7, AvgWriteSpeed = 95.8,
            Grade = "D", Score = 63, PowerOnHours = 48049, PowerCycles = 75,
            ReallocatedSectors = 3, SmartPassed = true
        };
        var bytes = CertificatePdfPageRenderer.CreateBundlePdf(new[] { seek, sanitize }, CertificateReportText.Resolve(language, language));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }

    private static SmartaData Smart(int count) => new()
    {
        IsHealthy = true, IsSmartAvailable = true, SerialNumber = "EXAMPLE-HDD",
        DeviceModel = "Example HDD", ReallocatedSectorCount = count,
        PendingSectorCount = 0, UncorrectableErrorCount = 0
    };
}
