using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiReportsNativeTests
{
    private static TuiReportEntry Entry(
        int id, string model, string serial, string type, string grade, double score, int errors,
        int? startTemp = 31, int? maxTemp = 45, double? avgTemp = 36.5) => new(
        id, 1, new DateTime(2026, 12, 16, 10, 0, 0), "16.12.2026 10:00",
        model, serial, type, grade, score, errors, DiskChecker.Core.Models.TestResult.Pass, TimeSpan.FromMinutes(4),
        1024L * 1024 * 1024, 512L * 1024 * 1024,
        210.5, 150.0, 240.0, 195.5, 130.0, 220.0,
        0, 0, 0, startTemp, maxTemp, avgTemp);

    [Fact]
    public void FilterMatchesModelSerialTypeGradeAndDate()
    {
        var entries = new[]
        {
            Entry(1, "Synthetic SSD", "SYNTH-AAA", "Surface", "A", 95, 0),
            Entry(2, "Synthetic HDD", "SYNTH-BBB", "Seek", "C", 72, 3)
        };

        Assert.Equal(2, TuiReportsModel.Filter(entries, "  ").Count);
        Assert.Single(TuiReportsModel.Filter(entries, "ssd"));
        Assert.Single(TuiReportsModel.Filter(entries, "SYNTH-BBB"));
        Assert.Single(TuiReportsModel.Filter(entries, "seek"));
        Assert.Equal(2, TuiReportsModel.Filter(entries, "16.12.2026").Count);
        Assert.Empty(TuiReportsModel.Filter(entries, "missing"));
    }

    [Fact]
    public void RowAndDetailUseRealValuesAndNAForMissingTemperatures()
    {
        using var harness = TestHarness.Create(language: "en");
        var entry = Entry(1, "Synthetic SSD", "SYNTH-AAA", "Surface", "A", 95, 0,
            startTemp: null, maxTemp: null, avgTemp: null);

        var row = TuiReportsModel.FormatRow(entry, unicode: false);
        var rowUnicode = TuiReportsModel.FormatRow(entry, unicode: true);
        var detail = string.Join("\n", TuiReportsModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Synthetic SSD", row);
        Assert.Contains("Surface", row);
        Assert.Contains("A", row);
        Assert.Contains("95", row);
        Assert.Contains(" | ", row);
        Assert.DoesNotContain(" · ", row);
        Assert.Contains(" · ", rowUnicode);
        Assert.Contains("Score 95", detail);
        Assert.Contains("Grade A", detail);
        Assert.Contains("Temperature start/avg/max: N/A / N/A / N/A", detail);
        Assert.DoesNotContain("0°C", detail);
        Assert.Contains("Write avg/min/max", detail);
    }

    [Fact]
    public void DetailUsesRealTemperaturesWhenPresent()
    {
        using var harness = TestHarness.Create(language: "en");
        var entry = Entry(1, "Synthetic SSD", "SYNTH-AAA", "Surface", "B", 85, 2);

        var detail = string.Join("\n", TuiReportsModel.FormatDetail(entry, harness.Context));

        Assert.Contains("31°C", detail);
        Assert.Contains("37°C", detail);
        Assert.Contains("45°C", detail);
    }
}
