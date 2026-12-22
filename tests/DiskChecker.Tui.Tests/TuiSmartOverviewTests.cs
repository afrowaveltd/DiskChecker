using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiSmartOverviewTests
{
    private static CoreDriveInfo Disk() => new()
    {
        Name = "Synthetic SSD", Path = "/dev/synth0", TotalSize = 1024L * 1024 * 1024,
        SupportsSmart = true
    };

    private static SmartaData Smart() => new()
    {
        SerialNumber = "SYNTH-ATTR-1",
        Temperature = 37,
        PowerOnHours = 1234,
        IsHealthy = true,
        FailurePrediction = "Predicted failure <24h",
        Attributes = new List<SmartaAttributeItem>
        {
            new SmartaAttributeItem { Id = 5, Name = "Reallocated_Sector_Ct", Value = 100, Worst = 100, Threshold = 10, RawValue = 2, IsOk = true },
            new SmartaAttributeItem { Id = 190, Name = "Airflow_Temperature_Cel", Value = 60, Worst = 40, Threshold = 45, RawValue = 37, IsOk = false, WhenFailed = "In_the_past" }
        }
    };

    [Fact]
    public void OverviewShowsRealSmartSummaryAndAttributesSortedById()
    {
        using var harness = TestHarness.Create(language: "en");

        var data = TuiSmartOverviewModel.Build(Disk(), Smart(), harness.Context);

        Assert.Contains("Synthetic SSD", data.Header);
        Assert.Contains("/dev/synth0", data.Header);
        Assert.Contains("Temperature: 37°C", string.Join("\n", data.SummaryLines));
        Assert.Contains("Health: healthy", string.Join("\n", data.SummaryLines));
        Assert.Contains("Power-on: 1234 h", string.Join("\n", data.SummaryLines));
        Assert.Contains("Serial: SYNTH-ATTR-1", string.Join("\n", data.SummaryLines));
        Assert.Contains("Predicted failure <24h", string.Join("\n", data.SummaryLines));
        Assert.Equal(2, data.AttributeRows.Count);
        Assert.Contains("5", data.AttributeRows[0]);
        Assert.Contains("Reallocated_Sector_Ct", data.AttributeRows[0]);
        Assert.Contains("OK", data.AttributeRows[0]);
        Assert.Contains("190", data.AttributeRows[1]);
        Assert.Contains("FAIL", data.AttributeRows[1]);
        Assert.Contains("In_the_past", data.AttributeRows[1]);
    }

    [Fact]
    public void OverviewNeverInventsMissingSmartValues()
    {
        using var harness = TestHarness.Create(language: "en");
        var smart = new SmartaData
        {
            Temperature = null,
            PowerOnHours = null,
            SerialNumber = "",
            IsHealthy = true,
            Attributes = new List<SmartaAttributeItem>()
        };

        var data = TuiSmartOverviewModel.Build(Disk(), smart, harness.Context);
        var summary = string.Join("\n", data.SummaryLines);

        Assert.Contains("Temperature: N/A", summary);
        Assert.Contains("Power-on: N/A", summary);
        Assert.Contains("Serial: N/A", summary);
        Assert.DoesNotContain("0°C", summary);
        Assert.Single(data.AttributeRows);
        Assert.Contains("No SMART attributes", data.AttributeRows[0]);
    }

    [Fact]
    public void MissingSmartDataAndMissingDiskUseExplicitStates()
    {
        using var harness = TestHarness.Create(language: "en");

        var unavailable = TuiSmartOverviewModel.Build(Disk(), null, harness.Context);
        var noDisk = TuiSmartOverviewModel.Build(null, null, harness.Context);

        Assert.Contains("SMART data: unavailable", unavailable.SummaryLines[0]);
        Assert.Contains("No SMART attributes", unavailable.AttributeRows[0]);
        Assert.Contains("No disk selected", noDisk.Header);
        Assert.Empty(noDisk.SummaryLines);
        Assert.Empty(noDisk.AttributeRows);
    }

    private static SmartTrendReport TrendReport(int snapshots, params SmartMetricTrend[] trends) => new()
    {
        DiskCardId = 1,
        SnapshotCount = snapshots,
        FirstSnapshot = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        LastSnapshot = new DateTime(2026, 1, 5, 3, 4, 5, DateTimeKind.Utc),
        Trends = trends.ToList()
    };

    private static SmartMetricTrend Trend(double? ratePerDay, double? daysUntilCritical) => new()
    {
        MetricName = "Synthetic", Unit = "%", RatePerDay = ratePerDay,
        DaysUntilCritical = daysUntilCritical,
        Points = new List<SmartTrendPoint>
        {
            new() { Timestamp = DateTime.UtcNow, Value = 10 }
        }
    };

    [Fact]
    public void TrendFormattingHasExplicitLoadingAndUnavailableStates()
    {
        using var harness = TestHarness.Create(language: "en");

        var loading = string.Join("\n", TuiSmartOverviewModel.FormatTrends(null, false, true, harness.Context));
        var noCard = string.Join("\n", TuiSmartOverviewModel.FormatTrends(null, false, false, harness.Context));
        var zero = string.Join("\n", TuiSmartOverviewModel.FormatTrends(TrendReport(0), true, false, harness.Context));

        Assert.Contains("Loading SMART trends...", loading);
        Assert.Contains("SMART trends are not available.", noCard);
        Assert.Contains("SMART trends are not available.", zero);
    }

    [Fact]
    public void TrendFormattingShowsSnapshotRangeAndNeedsTwoSnapshots()
    {
        using var harness = TestHarness.Create(language: "en");

        var text = string.Join("\n", TuiSmartOverviewModel.FormatTrends(TrendReport(1), true, false, harness.Context));

        Assert.Contains("1 snapshots", text);
        Assert.Contains("2026-01-02", text);
        Assert.Contains("2026-01-05", text);
        Assert.Contains("At least 2 snapshots are required", text);
        Assert.DoesNotContain("degradation", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TrendFormattingCountsDegradingAndCriticalMetrics()
    {
        using var harness = TestHarness.Create(language: "en");
        var degradingReport = TrendReport(4,
            Trend(0.5, 30),
            Trend(0.1, 250),
            Trend(0, null));

        var text = string.Join("\n", TuiSmartOverviewModel.FormatTrends(degradingReport, true, false, harness.Context));
        var stable = string.Join("\n", TuiSmartOverviewModel.FormatTrends(
            TrendReport(4, Trend(0, null), Trend(-0.1, 100)), true, false, harness.Context));

        Assert.Contains("2 metrics show degradation (1 critical)", text);
        Assert.Contains("4 snapshots", text);
        Assert.Contains("No degradation trend detected", stable);
        Assert.DoesNotContain("metrics show degradation", stable);
    }

    [Fact]
    public void SelfTestDescriptionMapsLatestEntryAndExplicitMissingStates()
    {
        using var harness = TestHarness.Create(language: "en");

        Assert.Contains("Self-test status unavailable",
            TuiSmartOverviewModel.DescribeSelfTest(null, harness.Context));
        Assert.Contains("No self-test recorded",
            TuiSmartOverviewModel.DescribeSelfTest(new SmartaData(), harness.Context));

        var smart = new SmartaData
        {
            SelfTests = new List<SmartaSelfTestEntry>
            {
                new() { Number = 2, Type = SmartaSelfTestType.ShortTest, Status = SmartaSelfTestStatus.CompletedWithoutError },
                new() { Number = 1, Type = SmartaSelfTestType.Extended, Status = SmartaSelfTestStatus.InProgress }
            }
        };
        var text = TuiSmartOverviewModel.DescribeSelfTest(smart, harness.Context);

        Assert.Contains("Last self-test: Short (completed without errors)", text);
        Assert.DoesNotContain("In progress", text);
    }

    [Fact]
    public void SelfTestStatusDescriptionCoversAllStatesAcrossShippedLocales()
    {
        using var cs = TestHarness.Create(language: "cs");
        using var en = TestHarness.Create(language: "en");
        using var ar = TestHarness.Create(language: "ar");

        foreach (var harness in new[] { cs, en, ar })
        {
            var values = new[]
            {
                TuiSmartOverviewModel.DescribeSelfTestStatus(null, harness.Context),
                TuiSmartOverviewModel.DescribeSelfTestStatus(SmartaSelfTestStatus.InProgress, harness.Context),
                TuiSmartOverviewModel.DescribeSelfTestStatus(SmartaSelfTestStatus.CompletedWithoutError, harness.Context),
                TuiSmartOverviewModel.DescribeSelfTestStatus(SmartaSelfTestStatus.ErrorRead, harness.Context),
                TuiSmartOverviewModel.DescribeSelfTestStatus(SmartaSelfTestStatus.AbortedByUser, harness.Context),
                TuiSmartOverviewModel.DescribeSelfTestStatus(SmartaSelfTestStatus.Unknown, harness.Context)
            };
            Assert.All(values, value =>
            {
                Assert.False(string.IsNullOrWhiteSpace(value));
                Assert.DoesNotContain("[[", value, StringComparison.Ordinal);
            });
        }

        Assert.Equal("in progress", TuiSmartOverviewModel.DescribeSelfTestStatus(
            SmartaSelfTestStatus.InProgress, en.Context));
        Assert.Equal("completed without errors", TuiSmartOverviewModel.DescribeSelfTestStatus(
            SmartaSelfTestStatus.CompletedWithoutError, en.Context));
    }
}
