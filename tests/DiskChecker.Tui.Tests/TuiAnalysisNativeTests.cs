using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiAnalysisNativeTests
{
    private static TestAnalysisSummary Summary(
        string model = "Synthetic SSD", string serial = "SYNTH-AN-1", string grade = "A") => new()
    {
        TestSessionId = 11, DiskCardId = 3, DiskModel = model, SerialNumber = serial,
        TestType = TestType.SurfaceScan, StartedAt = new DateTime(2026, 12, 16, 14, 0, 0),
        Duration = TimeSpan.FromMinutes(5), Grade = grade, Score = 94,
        TelemetrySampleCount = 120, AnomalyCount = 1, StallCount = 1, SeekSampleCount = 0
    };

    private static TestAnalysisData Data() => new()
    {
        Session = new TestSession { Id = 11, TestType = TestType.SurfaceScan, Score = 94, Grade = "A" },
        TelemetrySamples = new List<TestTelemetrySample> { new() },
        AnomalyEvents = new List<TestAnomalyEvent>
        {
            new()
            {
                Phase = TelemetrySamplePhase.Read, StartProgressPercent = 10.5, EndProgressPercent = 12.5,
                AvgSpeedMBps = 150.2, MaxSpeedMBps = 180.4, MaxDeviationPercent = 22.5,
                SeverityScore = 7.5, DefectType = "SpeedDrop"
            }
        },
        StallEvents = new List<TestStallEvent>
        {
            new()
            {
                Phase = TelemetrySamplePhase.Write, StartProgressPercent = 40, EndProgressPercent = 41,
                DurationMs = 2500.5, BytesProcessed = 1024L * 1024 * 1024
            }
        },
        SmartReport = new SmartAnalysisReport { Summary = "SMART summary" }
    };

    [Fact]
    public void FilterMatchesModelSerialTypeAndGrade()
    {
        var items = new[] { Summary(), Summary("Synthetic HDD", "SYNTH-AN-2", "D") };

        Assert.Equal(2, TuiAnalysisModel.Filter(items, "").Count);
        Assert.Single(TuiAnalysisModel.Filter(items, "ssd"), s => s.DiskModel == "Synthetic SSD");
        Assert.Single(TuiAnalysisModel.Filter(items, "synth-an-2"), s => s.Grade == "D");
        Assert.Single(TuiAnalysisModel.Filter(items, "surfacescan"), s => s.SerialNumber == "SYNTH-AN-1");
        Assert.Empty(TuiAnalysisModel.Filter(items, "missing"));
    }

    [Fact]
    public void RowUsesUnicodeOrAsciiSeparatorsAndRealValues()
    {
        var summary = Summary();

        var unicode = TuiAnalysisModel.FormatRow(summary, unicode: true);
        var ascii = TuiAnalysisModel.FormatRow(summary, unicode: false);

        Assert.Contains("Synthetic SSD", unicode);
        Assert.Contains("SurfaceScan", unicode);
        Assert.Contains("120", unicode);
        Assert.Contains(" · ", unicode);
        Assert.Contains(" | ", ascii);
        Assert.DoesNotContain(" · ", ascii);
    }

    [Fact]
    public void OverviewShowsRealCountsAnomaliesStallsSmartAndTrends()
    {
        using var harness = TestHarness.Create(language: "en");
        var trends = new SmartTrendReport { DiskCardId = 3, SnapshotCount = 4, Summary = "Trend summary" };

        var lines = TuiAnalysisModel.FormatOverview(Summary(), Data(), trends, harness.Context);
        var text = string.Join("\n", lines);

        Assert.Contains("Disk: Synthetic SSD · serial: SYNTH-AN-1", text);
        Assert.Contains("Measurement: SurfaceScan · grade A · score 94 · duration 00:05:00", text);
        Assert.Contains("Telemetry: 120 · anomalies: 1 · stalls: 1 · seek samples: 0", text);
        Assert.Contains("SMART: SMART summary", text);
        Assert.Contains("SMART trends: Trend summary", text);
        Assert.Contains("Anomalies (top 1):", text);
        Assert.Contains("Read · 10.5–12.5 %", text);
        Assert.Contains("avg 150.2 MB/s", text);
        Assert.Contains("max 180.4 MB/s", text);
        Assert.Contains("deviation 22.5 %", text);
        Assert.Contains("severity 7.5", text);
        Assert.Contains("SpeedDrop", text);
        Assert.Contains("Stalls (top 1):", text);
        Assert.Contains("Write · 40.0–41.0 %", text);
        Assert.Contains("duration 2500.5 ms", text);
        Assert.DoesNotContain("[[", text);
    }

    [Fact]
    public void OverviewHandlesMissingDataSmartAndTrendsHonestly()
    {
        using var harness = TestHarness.Create(language: "en");
        var summary = Summary();

        var noData = string.Join("\n", TuiAnalysisModel.FormatOverview(summary, null, null, harness.Context));
        Assert.Contains("Measurement data are unavailable.", noData);
        Assert.DoesNotContain("[[", noData);

        var data = Data();
        data.SmartReport.Summary = "";
        var text = string.Join("\n", TuiAnalysisModel.FormatOverview(summary, data, null, harness.Context));
        Assert.Contains("SMART: N/A", text);
        Assert.Contains("SMART trends are not available", text);
        Assert.DoesNotContain("[[", text);
    }
}
