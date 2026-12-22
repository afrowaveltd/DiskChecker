using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiMeasurementActivityTests
{
    [Fact]
    public void TrackerReportsUpdatesAndClearsOnComplete()
    {
        TuiMeasurementActivityTracker.Complete();
        try
        {
            TuiMeasurementActivityTracker.Start("Seek", "Synthetic SSD");
            TuiMeasurementActivityTracker.Report(25.5, phase: "Read", throughputMbps: 120.5, latencyMs: 8.2,
                eta: TimeSpan.FromSeconds(30));

            var snapshot = TuiMeasurementActivityTracker.Current;
            Assert.NotNull(snapshot);
            Assert.Equal("Seek", snapshot!.TestType);
            Assert.Equal("Synthetic SSD", snapshot.DiskModel);
            Assert.Equal(25.5, snapshot.ProgressPercent);
            Assert.Equal("Read", snapshot.Phase);
            Assert.Equal(120.5, snapshot.ThroughputMbps);
            Assert.Equal(8.2, snapshot.LatencyMs);
            Assert.Equal(TimeSpan.FromSeconds(30), snapshot.Eta);

            TuiMeasurementActivityTracker.Complete();
            Assert.Null(TuiMeasurementActivityTracker.Current);
        }
        finally
        {
            TuiMeasurementActivityTracker.Complete();
        }
    }

    [Fact]
    public void TrackerAccumulatesBoundedLiveSeriesAndClearsOnComplete()
    {
        TuiMeasurementActivityTracker.Complete();
        try
        {
            TuiMeasurementActivityTracker.Start("Surface", "Synthetic SSD");
            TuiMeasurementActivityTracker.Report(10, phase: "Read", throughputMbps: 100, latencyMs: 5);
            TuiMeasurementActivityTracker.Report(20, phase: "Read", throughputMbps: null, latencyMs: 10);

            var (throughput, latency) = TuiMeasurementActivityTracker.GetSeriesSnapshots();
            Assert.Equal(new double?[] { 100, null }, throughput);
            Assert.Equal(new double?[] { 5, 10 }, latency);

            TuiMeasurementActivityTracker.Complete();
            var cleared = TuiMeasurementActivityTracker.GetSeriesSnapshots();
            Assert.Empty(cleared.Throughput);
            Assert.Empty(cleared.Latency);
        }
        finally
        {
            TuiMeasurementActivityTracker.Complete();
        }
    }

    [Fact]
    public void DashboardLiveChartsShowRealSamplesMissingGapsAndHonestIdleState()
    {
        using var harness = TestHarness.Create(language: "en");
        var snapshot = new TuiMeasurementActivitySnapshot(
            "Surface", "Synthetic SSD", 42.5, "Read", 150.0, 12.3, null);

        var idle = TuiDashboardModel.FormatActivityCharts(null,
            Array.Empty<double?>(), Array.Empty<double?>(), harness.Context, 60, unicode: true);
        Assert.Contains("Live chart: no active measurement", idle);

        var unicode = TuiDashboardModel.FormatActivityCharts(snapshot,
            new double?[] { 100, null, 120 }, new double?[] { 8, 10, 12 }, harness.Context, 60, unicode: true);
        Assert.Contains("Throughput:", unicode);
        Assert.Contains("Latency:", unicode);
        Assert.Contains(" ", unicode); // null/missing sample stays a real gap
        Assert.DoesNotContain("[[", unicode);

        var ascii = TuiDashboardModel.FormatActivityCharts(snapshot,
            new double?[] { 100, 110, 120 }, Array.Empty<double?>(), harness.Context, 60, unicode: false);
        Assert.Contains("Throughput:", ascii);
        Assert.Contains("Latency: N/A", ascii);
        Assert.DoesNotContain("▁", ascii);
    }

    [Fact]
    public void DashboardActivityShowsIdleWithoutMeasurement()
    {
        using var harness = TestHarness.Create(language: "en");

        var text = TuiDashboardModel.FormatActivity(null, harness.Context);

        Assert.Contains("Live measurement: no active measurement", text);
        Assert.DoesNotContain("[[", text);
    }

    [Fact]
    public void DashboardActivityShowsRealValuesAndNAForMissingFields()
    {
        using var harness = TestHarness.Create(language: "en");
        var snapshot = new TuiMeasurementActivitySnapshot(
            "Surface", "Synthetic SSD", 42.5, "Read", null, 12.3, null);

        var text = TuiDashboardModel.FormatActivity(snapshot, harness.Context);

        Assert.Contains("Live measurement: Surface: Synthetic SSD", text);
        Assert.Contains("Read", text);
        Assert.Contains("42.5 %", text);
        Assert.Contains("latency 12.30 ms", text);
        Assert.Contains("N/A", text);
        Assert.DoesNotContain("0.0 MB/s", text);
        Assert.DoesNotContain("[[", text);
    }
}
