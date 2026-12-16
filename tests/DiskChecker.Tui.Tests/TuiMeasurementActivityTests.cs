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
