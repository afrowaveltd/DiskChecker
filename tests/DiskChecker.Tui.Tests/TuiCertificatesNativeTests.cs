using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiCertificatesNativeTests
{
    private static TuiCertificateEntry Entry(
        int id, string number, string model, string serial, string grade, bool recommended = true,
        string? notes = "Disk v pořádku") => new(
        id, 1, number, model, serial, grade, 92, "Surface",
        new DateTime(2026, 12, 16, 9, 30, 0), "16.12.2026 09:30",
        recommended, "500 GB", "SATA", TimeSpan.FromMinutes(12), 0, notes);

    [Fact]
    public void FilterMatchesModelSerialNumberAndGrade()
    {
        var entries = new[]
        {
            Entry(1, "CERT-AAA", "Synthetic SSD", "SYNTH-001", "A"),
            Entry(2, "CERT-BBB", "Synthetic HDD", "SYNTH-002", "F")
        };

        Assert.Equal(2, TuiCertificatesModel.Filter(entries, "  ").Count);
        Assert.Single(TuiCertificatesModel.Filter(entries, "ssd"));
        Assert.Single(TuiCertificatesModel.Filter(entries, "synth-002"));
        Assert.Single(TuiCertificatesModel.Filter(entries, "cert-aaa"));
        Assert.Single(TuiCertificatesModel.Filter(entries, "f"), e => e.Id == 2);
        Assert.Empty(TuiCertificatesModel.Filter(entries, "missing"));
    }

    [Fact]
    public void RowSupportsUnicodeAndAsciiSeparators()
    {
        var entry = Entry(1, "CERT-AAA", "Synthetic SSD", "SYNTH-001", "A");

        var unicode = TuiCertificatesModel.FormatRow(entry, unicode: true);
        var ascii = TuiCertificatesModel.FormatRow(entry, unicode: false);

        Assert.Contains("CERT-AAA", unicode);
        Assert.Contains("Synthetic SSD", unicode);
        Assert.Contains("SYNTH-001", unicode);
        Assert.Contains(" · ", unicode);
        Assert.Contains(" | ", ascii);
        Assert.DoesNotContain(" · ", ascii);
    }

    [Fact]
    public void DetailUsesRealCertificateValuesAndHonestRecommendation()
    {
        using var harness = TestHarness.Create(language: "en");
        var entry = Entry(1, "CERT-AAA", "Synthetic SSD", "SYNTH-001", "B",
            recommended: false, notes: null);

        var detail = string.Join("\n", TuiCertificatesModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Certificate number: CERT-AAA", detail);
        Assert.Contains("Disk: Synthetic SSD · SYNTH-001 · 500 GB", detail);
        Assert.Contains("Test: Surface · grade B · score 92", detail);
        Assert.Contains("Generated: 16.12.2026 09:30", detail);
        Assert.Contains("Duration: 00:12:00 · errors: 0", detail);
        Assert.Contains("Recommended: no", detail);
        Assert.DoesNotContain("Notes:", detail);
        Assert.DoesNotContain("[[", detail);
    }

    [Fact]
    public void DetailShowsNotesAndLocalizedRecommendationInCzech()
    {
        using var harness = TestHarness.Create(language: "cs");
        var entry = Entry(1, "CERT-AAA", "Synthetic SSD", "SYNTH-001", "A");

        var detail = string.Join("\n", TuiCertificatesModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Doporučeno: ano", detail);
        Assert.Contains("Poznámky: Disk v pořádku", detail);
        Assert.DoesNotContain("[[", detail);
    }
}
