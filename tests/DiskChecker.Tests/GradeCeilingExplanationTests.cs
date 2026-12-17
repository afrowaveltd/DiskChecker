using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class GradeCeilingExplanationTests
{
    [Fact]
    public void SsdWearCeilingKeepsMeasuredScoreAndExplainsReason()
    {
        var smart = new SmartaData
        {
            DeviceType = "SATA/ATA",
            RotationRate = 0,
            PercentageUsed = 71,
            AvailableSpare = 100,
            IsHealthy = true,
            IsSmartAvailable = true
        };

        var rating = new QualityCalculator().CalculateQuality(smart)!;

        Assert.Equal(78, rating.Score, 3);
        Assert.Equal(QualityGrade.D, rating.Grade);
        var reason = Assert.Single(rating.GradeCeilingReasons);
        Assert.Contains("71", reason, StringComparison.Ordinal);
        Assert.Contains("100", reason, StringComparison.Ordinal);
        Assert.Contains("D", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("[[", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RatingWithoutCeilingHasNoCeilingReasons()
    {
        var smart = new SmartaData
        {
            DeviceType = "SATA/ATA",
            RotationRate = 0,
            PercentageUsed = 10,
            AvailableSpare = 100,
            IsHealthy = true,
            IsSmartAvailable = true
        };

        var rating = new QualityCalculator().CalculateQuality(smart)!;

        Assert.Equal(QualityGrade.A, rating.Grade);
        Assert.Empty(rating.GradeCeilingReasons);
    }

    [Fact]
    public void TextCertificatePrintsCeilingReasonsWithoutAlteringScore()
    {
        var rating = new QualityRating(QualityGrade.D, 78)
        {
            GradeCeilingReasons = { "SSD wear 71 % / available spare 100 % (grade capped at D)." }
        };
        var smart = new SmartaData { DeviceModel = "Synthetic SSD", SerialNumber = "SYNTH-CEIL-1" };

        var certificate = rating.GenerateCertificate(smart, new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc));

        Assert.Contains("Grade: D", certificate, StringComparison.Ordinal);
        Assert.Contains("Score: 78/100", certificate, StringComparison.Ordinal);
        Assert.Contains("Grade ceiling reasons (score is not altered):", certificate, StringComparison.Ordinal);
        Assert.Contains("SSD wear 71 % / available spare 100 % (grade capped at D).", certificate, StringComparison.Ordinal);
    }
}
