using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiDiskSelectionNativeTests
{
    private static CoreDriveInfo Disk() => new()
    {
        Name = "Synthetic SSD", Path = "/dev/synth0", TotalSize = 512L * 1024 * 1024 * 1024,
        SerialNumber = "SYNTH-SEL-1", FirmwareVersion = "FW1", SupportsSmart = true,
        BusType = CoreBusType.Nvme
    };

    [Fact]
    public void FormatRowShowsRealDetectedFieldsAndHonorsAsciiSeparators()
    {
        using var harness = TestHarness.Create(language: "en");

        var unicode = TuiDiskSelectionModel.FormatRow(Disk(), harness.Context);
        var ascii = TuiDiskSelectionModel.FormatRow(Disk(), harness.Context, unicode: false);

        Assert.Contains("Synthetic SSD", unicode);
        Assert.Contains("/dev/synth0", unicode);
        Assert.Contains("SYNTH-SEL-1", unicode);
        Assert.Contains(" · ", unicode);
        Assert.DoesNotContain(" · ", ascii);
        Assert.Contains(" | ", ascii);
    }

    [Fact]
    public void FormatRowMarksMissingSerialAndNoSmartSupport()
    {
        using var harness = TestHarness.Create(language: "en");
        var disk = new CoreDriveInfo { Name = "Synthetic USB", Path = "/dev/synth1", SupportsSmart = false };

        var row = TuiDiskSelectionModel.FormatRow(disk, harness.Context);

        Assert.Contains("N/A", row);
        Assert.Contains("no SMART", row);
    }

    [Fact]
    public void FormatDetailShowsSmartGradeAndNeverInventsMissingValues()
    {
        using var harness = TestHarness.Create(language: "en");
        var smart = new SmartaData
        {
            SerialNumber = "SYNTH-SEL-1", Temperature = null, PowerOnHours = null, IsHealthy = true
        };
        var quality = new QualityRating(QualityGrade.B, 87.4);

        var text = TuiDiskSelectionModel.FormatDetail(Disk(), smart, quality, harness.Context);

        Assert.Contains("Temperature: N/A", text);
        Assert.Contains("Power-on: N/A", text);
        Assert.Contains("Grade: B", text);
        Assert.Contains("Score: 87/100", text);
        Assert.DoesNotContain("0°C", text);
    }

    [Fact]
    public void FormatDetailHasExplicitLoadingUnavailableAndNoDiskStates()
    {
        using var harness = TestHarness.Create(language: "en");
        var disk = Disk();

        var loading = TuiDiskSelectionModel.FormatDetail(disk, null, null, harness.Context, smartLoading: true);
        var unavailable = TuiDiskSelectionModel.FormatDetail(disk, null, null, harness.Context);
        var noDisk = TuiDiskSelectionModel.FormatDetail(null, null, null, harness.Context);

        Assert.Contains("Loading SMART data...", loading);
        Assert.DoesNotContain("Grade:", loading);
        Assert.Contains("SMART data: unavailable", unavailable);
        Assert.Contains("No disk available", noDisk);
    }
}
