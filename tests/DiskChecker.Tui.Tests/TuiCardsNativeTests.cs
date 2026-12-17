using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiCardsNativeTests
{
    private static TuiCardEntry Entry(
        int id = 1, string model = "Synthetic SSD", string serial = "SYNTH-CARD-1",
        string grade = "A", bool archived = false, bool locked = false,
        string? notes = "Testovací poznámka", string? archiveReason = null,
        DateTime? lastTested = null) => new(
        id, model, serial, "/dev/synth0", "SSD", "SATA", 500L * 1024 * 1024 * 1024,
        grade, 93.5, 4, new DateTime(2026, 1, 1, 8, 0, 0),
        lastTested ?? new DateTime(2026, 12, 16, 11, 20, 0), archived, locked,
        archiveReason, notes);

    [Fact]
    public void FilterMatchesModelSerialNotesAndGradeAndKeepsArchived()
    {
        var entries = new[]
        {
            Entry(1),
            Entry(2, "Synthetic HDD", "SYNTH-CARD-2", "D", archived: true, notes: "vadný sektor", lastTested: default)
        };

        Assert.Equal(2, TuiCardsModel.Filter(entries, "").Count);
        Assert.Single(TuiCardsModel.Filter(entries, "ssd"), e => e.Id == 1);
        Assert.Single(TuiCardsModel.Filter(entries, "synth-card-2"), e => e.Id == 2);
        Assert.Single(TuiCardsModel.Filter(entries, "vadný"), e => e.Id == 2);
        Assert.Single(TuiCardsModel.Filter(entries, "d"), e => e.Id == 2);
        Assert.Empty(TuiCardsModel.Filter(entries, "missing"));
    }

    [Fact]
    public void RowAddsArchivedAndLockedTagsOnlyWhenSet()
    {
        using var harness = TestHarness.Create(language: "en");
        var active = Entry();
        var archived = Entry(archived: true, locked: true);

        var activeRow = TuiCardsModel.FormatRow(active, harness.Context, unicode: false);
        var archivedRow = TuiCardsModel.FormatRow(archived, harness.Context, unicode: false);
        var unicodeRow = TuiCardsModel.FormatRow(archived, harness.Context, unicode: true);

        Assert.Contains("Synthetic SSD", activeRow);
        Assert.Contains("SYNTH-CARD-1", activeRow);
        Assert.Contains("500.0 GB", activeRow);
        Assert.Contains(" | ", activeRow);
        Assert.DoesNotContain("archived", activeRow);
        Assert.Contains("archived", archivedRow);
        Assert.Contains("locked", archivedRow);
        Assert.Contains(" · ", unicodeRow);
    }

    [Fact]
    public void DetailUsesRealMetadataAndNAForMissingDatesOrNotes()
    {
        using var harness = TestHarness.Create(language: "en");
        var entry = Entry(archived: true, notes: null, archiveReason: "Failed") with
        {
            LastTestedAt = default
        };

        var detail = string.Join("\n", TuiCardsModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Name: Synthetic SSD", detail);
        Assert.Contains("Serial: SYNTH-CARD-1", detail);
        Assert.Contains("Path: /dev/synth0", detail);
        Assert.Contains("Capacity: 500.0 GB", detail);
        Assert.Contains("Type / interface: SSD / SATA", detail);
        Assert.Contains("Grade: A · score 94", detail);
        Assert.Contains("Test count: 4", detail);
        Assert.Contains("Last tested: N/A", detail);
        Assert.Contains("Archived: yes", detail);
        Assert.Contains("Archive reason: Failed", detail);
        Assert.DoesNotContain("Notes:", detail);
        Assert.DoesNotContain("[[", detail);
    }

    [Fact]
    public void SelectionSyncPointsClassicHandoffToSelectedCard()
    {
        using var harness = TestHarness.Create();
        TuiCardsModel.SynchronizeSelection(harness.Context, Entry(42));

        Assert.Equal(42, harness.Context.Selection.SelectedDiskCardId);
    }
}
