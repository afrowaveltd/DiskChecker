using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiBackupNativeTests
{
    private static CoreDriveInfo Disk(long bytes = 10L * 1024 * 1024 * 1024) => new()
    {
        Name = "Synthetic SSD", Path = "/dev/sdb", TotalSize = bytes
    };

    private static TuiBackupTarget Target(long freeBytes) =>
        new("D:\\", "Data (D:)", freeBytes, 500L * 1024 * 1024 * 1024);

    [Fact]
    public void ModeCycleStaysWithinRawAndVhdxAndLabelsAreLocalized()
    {
        using var harness = TestHarness.Create(language: "en");

        Assert.Equal(TuiBackupMode.VhdxImage, TuiBackupModel.NextMode(TuiBackupMode.RawImage));
        Assert.Equal(TuiBackupMode.RawImage, TuiBackupModel.NextMode(TuiBackupMode.VhdxImage));
        Assert.Equal(harness.Context.L("Backup.Mode.Raw"), TuiBackupModel.ModeLabel(TuiBackupMode.RawImage, harness.Context));
        Assert.Equal(harness.Context.L("Backup.Mode.Vhdx"), TuiBackupModel.ModeLabel(TuiBackupMode.VhdxImage, harness.Context));
    }

    [Fact]
    public void TargetRowUsesUnicodeOrAsciiSeparatorsAndRealSpace()
    {
        var target = Target(100L * 1024 * 1024 * 1024);

        var unicode = TuiBackupModel.FormatTargetRow(target, unicode: true);
        var ascii = TuiBackupModel.FormatTargetRow(target, unicode: false);

        Assert.Contains("Data (D:)", unicode);
        Assert.Contains("D:\\", unicode);
        Assert.Contains("107.37 GB", unicode);
        Assert.Contains(" · ", unicode);
        Assert.Contains(" | ", ascii);
        Assert.DoesNotContain(" · ", ascii);
    }

    [Fact]
    public void SummaryReportsReadyOnlyWhenTargetFitsAfterReserve()
    {
        using var harness = TestHarness.Create(language: "en");
        var disk = Disk();
        var big = Target(100L * 1024 * 1024 * 1024);

        var text = string.Join("\n",
            TuiBackupModel.FormatSummary(disk, TuiBackupMode.RawImage, big, harness.Context));

        Assert.Contains("Model: Synthetic SSD", text);
        Assert.Contains("Path: /dev/sdb", text);
        Assert.Contains("Size: 10.74 GB", text);
        Assert.Contains("Mode: Raw Image", text);
        Assert.Contains("Target: D:\\", text);
        Assert.Contains("Required space: 10.74 GB", text);
        Assert.Contains("Free space: 107.37 GB", text);
        Assert.Contains("System reserve: 4.29 GB", text);
        Assert.Contains("Fits after reserve: yes", text);
        Assert.Contains("Ready for backup in classic mode (source is read-only).", text);
        Assert.DoesNotContain("[[", text);
    }

    [Fact]
    public void SummaryRefusesLowSpaceAndMissingTargetWithoutInventingValues()
    {
        using var harness = TestHarness.Create(language: "en");
        var disk = Disk();

        var low = string.Join("\n",
            TuiBackupModel.FormatSummary(disk, TuiBackupMode.VhdxImage, Target(8L * 1024 * 1024 * 1024), harness.Context));
        Assert.Contains("Mode: VHDx image", low);
        Assert.Contains("Fits after reserve: no", low);
        Assert.Contains("Target has insufficient space after system reserve.", low);
        Assert.DoesNotContain("[[", low);

        var none = string.Join("\n",
            TuiBackupModel.FormatSummary(disk, TuiBackupMode.RawImage, null, harness.Context));
        Assert.Contains("Target: Not Available", none);
        Assert.Contains("Free space: Not Available", none);
        Assert.Contains("No target selected; backup cannot start.", none);
        Assert.DoesNotContain("[[", none);
    }
}
