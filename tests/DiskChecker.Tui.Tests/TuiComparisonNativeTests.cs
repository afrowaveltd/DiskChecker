using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiComparisonNativeTests
{
    private static TuiComparisonCard Card(
        int id = 1, string model = "Synthetic SSD", string serial = "SYNTH-CMP-1",
        string grade = "A", double score = 95, int tests = 3, long capacity = 500L * 1024 * 1024 * 1024) =>
        new(id, model, serial, grade, score, tests, capacity);

    [Fact]
    public void FromCardMapsRealCardFieldsAndFilterMatches()
    {
        var card = new DiskCard
        {
            Id = 7, ModelName = "Synthetic SSD", SerialNumber = "SYNTH-CMP-7",
            OverallGrade = "B", OverallScore = 84, TestCount = 5, Capacity = 1000
        };
        var entries = new[] { TuiComparisonModel.FromCard(card), Card(2, "Synthetic HDD", "SYNTH-CMP-2", "D") };

        var mapped = entries[0];
        Assert.Equal(7, mapped.Id);
        Assert.Equal("Synthetic SSD", mapped.Model);
        Assert.Equal(84, mapped.Score);
        Assert.Equal(1000, mapped.Capacity);
        Assert.Single(TuiComparisonModel.Filter(entries, "synth-cmp-2"));
        Assert.Single(TuiComparisonModel.Filter(entries, "grade".Length > 0 ? "d" : "x"), e => e.Grade == "D");
        Assert.Equal(2, TuiComparisonModel.Filter(entries, "").Count);
        Assert.Empty(TuiComparisonModel.Filter(entries, "missing"));
    }

    [Fact]
    public void RowUsesUnicodeOrAsciiSeparatorsAndRealValues()
    {
        var entry = Card();

        var unicode = TuiComparisonModel.FormatRow(entry, unicode: true);
        var ascii = TuiComparisonModel.FormatRow(entry, unicode: false);

        Assert.Contains("Synthetic SSD", unicode);
        Assert.Contains("500.0 GB", unicode);
        Assert.Contains(" · ", unicode);
        Assert.Contains(" | ", ascii);
        Assert.DoesNotContain(" · ", ascii);
    }

    [Fact]
    public void ResultFormattingHonorsMeasuredFlagsAndNeverInventsZero()
    {
        using var harness = TestHarness.Create(language: "en");
        var results = new[]
        {
            new DiskComparisonResult
            {
                Disk = new DiskCard { ModelName = "Synthetic SSD" },
                Rank = 1, Grade = "A", Score = 95, ErrorCount = 0,
                HasWriteMeasurement = true, AvgWriteSpeed = 210.5,
                HasReadMeasurement = false, AvgReadSpeed = 0,
                Recommendation = "Recommended"
            }
        };

        var text = string.Join("\n", TuiComparisonModel.FormatResults(results, harness.Context));

        Assert.Contains("#1 Synthetic SSD", text);
        Assert.Contains("grade A", text);
        Assert.Contains("score 95", text);
        Assert.Contains("write 210.5 MB/s", text);
        Assert.Contains("read N/A", text);
        Assert.Contains("errors 0", text);
        Assert.Contains("Recommendation: Recommended", text);
        Assert.DoesNotContain("0.0 MB/s", text);
        Assert.DoesNotContain("[[", text);
    }

    [Fact]
    public void PerformanceFormattingUsesRealComparisonValues()
    {
        using var harness = TestHarness.Create(language: "en");
        var comparison = new PerformanceComparison
        {
            FasterDisk = "Synthetic SSD",
            MoreReliableDisk = "Synthetic SSD",
            RecommendedDisk = "Synthetic SSD",
            WriteSpeedDifference = 55.5,
            SpeedAdvantagePercent = 25,
            ReadSpeedDifference = 12.34,
            Summary = "Summary text"
        };

        var text = string.Join("\n", TuiComparisonModel.FormatPerformance(comparison, harness.Context));

        Assert.Contains("Faster disk: Synthetic SSD", text);
        Assert.Contains("55.5 MB/s (25 %)", text);
        Assert.Contains("Read difference: 12.3 MB/s", text);
        Assert.Contains("More reliable: Synthetic SSD", text);
        Assert.Contains("Recommendation: Synthetic SSD", text);
        Assert.Contains("Summary text", text);
        Assert.DoesNotContain("[[", text);
    }
}
