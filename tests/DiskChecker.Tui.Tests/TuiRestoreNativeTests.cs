using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiRestoreNativeTests
{
    private static TuiRestoreEntry Entry(
        string model = "Synthetic SSD", string drive = "\\\\.\\PhysicalDrive1", string date = "2026-12-16T10:00:00",
        string mode = "RawImage", long size = 2L * 1024 * 1024 * 1024, int parts = 2,
        long unreadable = 0, string? sha = "abc123", string? image = "C:\\backup\\disk.img") => new(
        "C:\\backup\\DiskChecker_RawBackup_20261216", "C:\\backup\\DiskChecker_RawBackup_20261216\\backup_manifest.json",
        drive, model, date, mode, size, parts, unreadable, sha, image);

    [Fact]
    public void FromDiscoveredPreservesAllManifestFields()
    {
        var discovered = new TuiDiscoveredBackup(
            "C:\\b\\manifest.json", "C:\\b", "/dev/sda", "Synthetic HDD", "2026-12-15T08:00:00",
            "RawImage", 1000, 3, 7, "deadbeef", 123, "/dev/sda.img");

        var entry = TuiRestoreModel.FromDiscovered(discovered);

        Assert.Equal(discovered.BackupRoot, entry.BackupRoot);
        Assert.Equal(discovered.SourceDrive, entry.SourceDrive);
        Assert.Equal(discovered.SourceModel, entry.SourceModel);
        Assert.Equal(discovered.BackupDate, entry.BackupDate);
        Assert.Equal(discovered.Mode, entry.Mode);
        Assert.Equal(discovered.TotalBytes, entry.TotalBytes);
        Assert.Equal(discovered.Parts, entry.Parts);
        Assert.Equal(discovered.UnreadableBytes, entry.UnreadableBytes);
        Assert.Equal(discovered.Sha256, entry.Sha256);
        Assert.Equal(discovered.ImagePath, entry.ImagePath);
    }

    [Fact]
    public void FilterMatchesModelDriveDateModeAndRoot()
    {
        var entries = new[]
        {
            Entry(),
            Entry("Synthetic HDD", "/dev/sdb", "2026-12-15T09:00:00", "VhdxImage")
        };

        Assert.Equal(2, TuiRestoreModel.Filter(entries, "  ").Count);
        Assert.Single(TuiRestoreModel.Filter(entries, "ssd"), e => e.SourceModel == "Synthetic SSD");
        Assert.Single(TuiRestoreModel.Filter(entries, "/dev/sdb"), e => e.Mode == "VhdxImage");
        Assert.Single(TuiRestoreModel.Filter(entries, "2026-12-15"), e => e.SourceModel == "Synthetic HDD");
        Assert.Empty(TuiRestoreModel.Filter(entries, "missing"));
    }

    [Fact]
    public void RowUsesUnicodeOrAsciiSeparatorsAndRealValues()
    {
        var entry = Entry();

        var unicode = TuiRestoreModel.FormatRow(entry, unicode: true);
        var ascii = TuiRestoreModel.FormatRow(entry, unicode: false);

        Assert.Contains("Synthetic SSD", unicode);
        Assert.Contains("RawImage", unicode);
        Assert.Contains("2.15 GB", unicode);
        Assert.Contains(" · ", unicode);
        Assert.Contains(" | ", ascii);
        Assert.DoesNotContain(" · ", ascii);
    }

    [Fact]
    public void DetailShowsRealValuesAndHonestMissingMetadata()
    {
        using var harness = TestHarness.Create(language: "en");
        var entry = Entry(sha: null, image: null, unreadable: 4096);

        var detail = string.Join("\n", TuiRestoreModel.FormatDetail(entry, harness.Context));

        Assert.Contains("Model: Synthetic SSD", detail);
        Assert.Contains("Source drive: \\\\.\\PhysicalDrive1", detail);
        Assert.Contains("Backup date: 2026-12-16T10:00:00", detail);
        Assert.Contains("Mode: RawImage", detail);
        Assert.Contains("Size: 2.15 GB", detail);
        Assert.Contains("Parts: 2", detail);
        Assert.Contains("Unreadable bytes: 4.1 KB", detail);
        Assert.Contains("SHA-256: N/A", detail);
        Assert.Contains("Disk image available: no", detail);
        Assert.Contains("Backup folder:", detail);
        Assert.DoesNotContain("[[", detail);
    }
}
