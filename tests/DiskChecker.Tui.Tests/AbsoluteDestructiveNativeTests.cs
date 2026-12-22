using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class AbsoluteDestructiveNativeTests
{
    [Fact]
    public void ProgressShowsPhaseMetricsAndDetail()
    {
        using var harness = TestHarness.Create(language: "en");
        var snapshot = new TuiProgressSnapshot(
            "Absolute destructive test",
            "zero fill + verify",
            "42 / 100 seeks",
            42.4,
            "00:01:00",
            "00:02:00",
            "100 MB/s",
            "40°C (min 35, max 45)",
            2,
            Array.Empty<(string Label, string Value)>(),
            new[] { ("Sanitization 1", TuiPhaseState.Running, 42.4, "detail") },
            new[] { "log line" },
            null,
            false);

        var lines = TuiAbsoluteDestructiveModel.FormatProgress(snapshot, harness.Context, unicode: true);

        Assert.Equal(2, lines.Count);
        Assert.Contains("42%", lines[0]);
        Assert.Contains("zero fill + verify", lines[0]);
        Assert.Contains("100 MB/s", lines[0]);
        Assert.Contains("40°C", lines[0]);
        Assert.Contains("00:01:00", lines[1]);
        Assert.Contains("00:02:00", lines[1]);
        Assert.Contains("42 / 100 seeks", lines[1]);
        Assert.Contains("2", lines[1]);
    }

    [Fact]
    public void ResultLinesReportSanitizationSeeksCertificateAndPdfState()
    {
        using var harness = TestHarness.Create(language: "en");
        var sanitize1 = new SanitizationResult
        {
            Success = true, WriteSpeedMBps = 100, ReadSpeedMBps = 120, ErrorsDetected = 0
        };
        var sanitize2 = new SanitizationResult
        {
            Success = true, WriteSpeedMBps = 90, ReadSpeedMBps = 110, ErrorsDetected = 1
        };
        var seeks = new Dictionary<SeekTestType, SeekTestResult>
        {
            [SeekTestType.FullStroke] = new()
            {
                AverageLatencyMs = 1.23, P95LatencyMs = 2.5, ErrorCount = 0
            }
        };
        var certificate = new DiskCertificate { CertificateNumber = "DEST-1" };

        var lines = TuiAbsoluteDestructiveModel.FormatResult(
            "Done.", "A", 92.6, sanitize1, sanitize2, seeks, 35, 45,
            certificate, certificatePdfSaved: false, certificatePdfWarning: "disk full",
            harness.Context);

        Assert.Contains(lines, line => line.Contains("Grade: A") && line.Contains("93/100"));
        Assert.Contains(lines, line => line.Contains("Sanitization 1")
                                       && line.Contains("100") && line.Contains("120"));
        Assert.Contains(lines, line => line.Contains("Sanitization 2")
                                       && line.Contains("90") && line.Contains('1'));
        Assert.Contains(lines, line => line.Contains("1.23") && line.Contains("2.50"));
        Assert.Contains(lines, line => line.Contains("35–45 °C"));
        Assert.Contains(lines, line => line.Contains("DEST-1"));
        Assert.Contains(lines, line => line.Contains("PDF export failed") && line.Contains("disk full"));

        var noCert = TuiAbsoluteDestructiveModel.FormatResult(
            string.Empty, string.Empty, 0, null, null,
            new Dictionary<SeekTestType, SeekTestResult>(), 0, 0, null, false, null,
            harness.Context);
        Assert.Empty(noCert);
    }

    [Fact]
    public void NativeTextsAreLocalizedAcrossAllShippedLocales()
    {
        using var cs = TestHarness.Create(language: "cs");
        using var en = TestHarness.Create(language: "en");
        using var ar = TestHarness.Create(language: "ar");

        foreach (var harness in new[] { cs, en, ar })
        {
            var snapshot = new TuiProgressSnapshot(
                "t", "phase", "detail", 10, "00:00:10", "00:01:00", "50 MB/s", "30°C", 0,
                Array.Empty<(string, string)>(),
                Array.Empty<(string, TuiPhaseState, double, string)>(),
                Array.Empty<string>(), null, false);
            var texts = new List<string>
            {
                TuiAbsoluteDestructiveModel.Describe(harness.Context),
                TuiAbsoluteDestructiveModel.FormatProgress(snapshot, harness.Context, unicode: true)[0],
                string.Join("\n", TuiAbsoluteDestructiveModel.FormatResult(
                    harness.Context.L("Tui.AbsoluteDestructive.Status.Ready"), "B", 80,
                    null, null, new Dictionary<SeekTestType, SeekTestResult>(),
                    0, 0, null, false, null, harness.Context))
            };
            Assert.All(texts, text =>
            {
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.DoesNotContain("[[", text, StringComparison.Ordinal);
            });
        }

        Assert.NotEqual(TuiAbsoluteDestructiveModel.Describe(cs.Context),
            TuiAbsoluteDestructiveModel.Describe(en.Context));
    }
}
