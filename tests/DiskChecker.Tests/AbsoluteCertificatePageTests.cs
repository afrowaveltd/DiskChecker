using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class AbsoluteCertificatePageTests
{
    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    public void AbsoluteCertificateHasExactlyThreePages(string language)
    {
        var cert = new DiskCertificate { TestType = "AbsoluteDestructive", DiskCardId = 1, TestSessionId = 2, DiskModel = "Example HDD", SerialNumber = "TEST-DISK" };
        var session = new TestSession
        {
            Id = 2, DiskCardId = 1, TestType = TestType.AbsoluteDestructive,
            SeekResultsJson = JsonSerializer.Serialize(new
            {
                FullStroke = new SeekTestResult { AverageLatencyMs = 20, SeekCount = 2, Samples = new() { new() { Index = 1, LatencyMs = 19 }, new() { Index = 2, LatencyMs = 21 } } },
                Random = new SeekTestResult { AverageLatencyMs = 12, SeekCount = 2 },
                Skip = new SeekTestResult { AverageLatencyMs = 5, SeekCount = 2 }
            }),
            Sanitize1ResultJson = JsonSerializer.Serialize(new SanitizationResult { Success = true, CertificateWritePoints = new() { 120, 110 }, CertificateReadPoints = new() { 119, 109 } }),
            Sanitize2ResultJson = JsonSerializer.Serialize(new SanitizationResult { Success = true, CertificateWritePoints = new() { 98, 88 }, CertificateReadPoints = new() { 97, 87 } })
        };
        AbsoluteCertificateDetails.Hydrate(cert, session);
        Assert.NotNull(cert.AbsoluteDetails);
        Assert.Equal(20, cert.AbsoluteDetails.Seeks[0]!.AverageLatencyMs);
        Assert.Equal(12, cert.AbsoluteDetails.Seeks[1]!.AverageLatencyMs);
        Assert.Equal(5, cert.AbsoluteDetails.Seeks[2]!.AverageLatencyMs);
        Assert.Equal(new double[] {120,110}, cert.Sanitize1WritePoints);
        Assert.Equal(new double[] {98,88}, cert.Sanitize2WritePoints);
        var pdf = CertificatePdfPageRenderer.CreatePdf(cert, CertificateReportText.Resolve(language, language));
        Assert.Equal(3, Regex.Count(Encoding.ASCII.GetString(pdf), @"/Type\s*/Page\b"));
    }

    [Fact]
    public void MissingHistoricalPhasesAreNotReconstructedFromUnrelatedGenericCurves()
    {
        var cert = new DiskCertificate { TestType = "AbsoluteDestructive", DiskCardId = 1, TestSessionId = 2, WriteProfilePoints = new() { 999 } };
        AbsoluteCertificateDetails.Hydrate(cert, new TestSession { Id = 2, DiskCardId = 1, TestType = TestType.AbsoluteDestructive });
        Assert.NotNull(cert.AbsoluteDetails);
        Assert.All(cert.AbsoluteDetails.Seeks, s => Assert.Null(s));
        Assert.Empty(cert.Sanitize1WritePoints);
        Assert.Empty(cert.Sanitize2WritePoints);
        Assert.Null(cert.AbsoluteDetails.First);
        Assert.Null(cert.AbsoluteDetails.Second);
    }

    [Fact]
    public void ExplicitlyPairedAbsoluteCertificateRetainsPairedLayout()
    {
        var cert = new DiskCertificate
        {
            TestType = "AbsoluteDestructive", Grade = "A",
            PairedCertificate = new DiskCertificate { TestType = "Seek", Grade = "B", SeekAvgLatencyMs = 18 }
        };
        var pdf = CertificatePdfPageRenderer.CreatePdf(cert, CertificateReportText.Resolve("en", "en"));
        Assert.Equal(1, Regex.Count(Encoding.ASCII.GetString(pdf), @"/Type\s*/Page\b"));
        Assert.NotEmpty(CertificatePdfPageRenderer.CreatePreview(cert));
    }

    [Fact]
    public void OrdinaryCertificateRemainsSinglePage()
    {
        var cert = new DiskCertificate { TestType = "Sanitization" };
        Assert.Single(Regex.Matches(Encoding.ASCII.GetString(CertificatePdfPageRenderer.CreatePdf(cert)), @"/Type\s*/Page\b").Cast<Match>());
    }
}
