using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiHistoryNativeTests
{
    private static TuiHistoryEntry Entry(
        string disk = "Synthetic SSD", string serial = "SYNTH-HIST-1", string testType = "Surface",
        string grade = "A", int errors = 0, string? notes = "Poznámka", string? duration = "00:12:00") => new(
        Guid.NewGuid(), new DateTime(2026, 12, 16, 13, 45, 0), "16.12.2026 13:45",
        disk, testType, grade, 91, errors, serial, TuiFormats.HealthStatus(grade), duration, notes);

    [Fact]
    public void FilterMatchesDiskSerialTypeGradeAndDate()
    {
        var entries = new[]
        {
            Entry(),
            Entry("Synthetic HDD", "SYNTH-HIST-2", "Seek", "D", errors: 4)
        };

        Assert.Equal(2, TuiHistoryModel.Filter(entries, " ").Count);
        Assert.Single(TuiHistoryModel.Filter(entries, "ssd"), e => e.Disk == "Synthetic SSD");
        Assert.Single(TuiHistoryModel.Filter(entries, "synth-hist-2"), e => e.Grade == "D");
        Assert.Single(TuiHistoryModel.Filter(entries, "seek"), e => e.TestType == "Seek");
        Assert.Single(TuiHistoryModel.Filter(entries, "16.12.2026"), e => e.Errors == 0);
        Assert.Empty(TuiHistoryModel.Filter(entries, "missing"));
    }

    [Fact]
    public void RowUsesUnicodeOrAsciiSeparatorsAndRealValues()
    {
        var entry = Entry();

        var unicode = TuiHistoryModel.FormatRow(entry, unicode: true);
        var ascii = TuiHistoryModel.FormatRow(entry, unicode: false);

        Assert.Contains("16.12.2026 13:45", unicode);
        Assert.Contains("Synthetic SSD", unicode);
        Assert.Contains("Surface", unicode);
        Assert.Contains(" · ", unicode);
        Assert.Contains(" | ", ascii);
        Assert.DoesNotContain(" · ", ascii);
    }

    [Fact]
    public void DetailShowsRealValuesAndNAForMissingOptionalFields()
    {
        using var harness = TestHarness.Create(language: "en");
        var entry = Entry(notes: null, duration: null);

        var detail = string.Join("\n", TuiHistoryModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Date: 16.12.2026 13:45", detail);
        Assert.Contains("Disk: Synthetic SSD", detail);
        Assert.Contains("Test type: Surface", detail);
        Assert.Contains("Rating: A (91)", detail);
        Assert.Contains("Errors: 0", detail);
        Assert.Contains("Duration: N/A", detail);
        Assert.Contains("Serial number: SYNTH-HIST-1", detail);
        Assert.DoesNotContain("Notes:", detail);
        Assert.DoesNotContain("[[", detail);
    }

    [Fact]
    public void DetailIncludesNotesAndDurationWhenPresent()
    {
        using var harness = TestHarness.Create(language: "cs");
        var entry = Entry(notes: "Test dokončen bez chyb", duration: "00:12:00");

        var detail = string.Join("\n", TuiHistoryModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Trvání: 00:12:00", detail);
        Assert.Contains("Poznámky: Test dokončen bez chyb", detail);
        Assert.DoesNotContain("[[", detail);
    }
}
