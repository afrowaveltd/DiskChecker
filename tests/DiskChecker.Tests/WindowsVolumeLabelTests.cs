using System;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class WindowsVolumeLabelTests
{
    [Theory]
    [InlineData("Tested", "Tested")]
    [InlineData("  SCCM  ", "SCCM")]
    [InlineData("Disk 1 (test)", "Disk 1 (test)")]
    [InlineData("Český disk", "Český disk")]
    [InlineData("", "SCCM")]
    [InlineData("   ", "SCCM")]
    public void TryNormalizeVolumeLabel_AcceptsSafeLabelsAndDefaultsEmptyToSccm(string input, string expected)
    {
        Assert.True(WindowsDiskSanitizationService.TryNormalizeVolumeLabel(input, out var normalized, out var error));
        Assert.Equal(expected, normalized);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("bad\"label")]
    [InlineData("bad/label")]
    [InlineData("bad\\label")]
    [InlineData("bad:label")]
    [InlineData("bad;label")]
    [InlineData("bad*label")]
    [InlineData("bad?label")]
    [InlineData("bad|label")]
    [InlineData("bad<label")]
    [InlineData("bad>label")]
    [InlineData("bad\nlabel")]
    [InlineData("123456789012345678901234567890123")]
    public void TryNormalizeVolumeLabel_RejectsUnsafeOrTooLongLabels(string input)
    {
        Assert.False(WindowsDiskSanitizationService.TryNormalizeVolumeLabel(input, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void BuildDiskpartPartitionScript_UsesValidatedLabelInsteadOfHardcodedSccm()
    {
        Assert.True(WindowsDiskSanitizationService.TryNormalizeVolumeLabel("Tested", out var label, out _));

        var script = WindowsDiskSanitizationService.BuildDiskpartPartitionScript(7, format: true, label);

        Assert.Contains("select disk 7", script, StringComparison.Ordinal);
        Assert.Contains("label=\"Tested\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("label=\"SCCM\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDiskpartPartitionScript_WithoutFormatDoesNotFormatOrLabel()
    {
        var script = WindowsDiskSanitizationService.BuildDiskpartPartitionScript(3, format: false, "SCCM");

        Assert.Contains("create partition primary", script, StringComparison.Ordinal);
        Assert.DoesNotContain("format", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("label=", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildFormatStartInfo_UsesArgumentListAndRequestedLabel()
    {
        Assert.True(WindowsDiskSanitizationService.TryNormalizeVolumeLabel("Tested", out var label, out _));

        var startInfo = WindowsDiskSanitizationService.BuildFormatStartInfo('E', label);

        Assert.Equal("format.com", startInfo.FileName);
        Assert.Equal(string.Join("|", new[] { "E:", "/FS:NTFS", "/V:Tested", "/Q", "/Y" }),
            string.Join("|", startInfo.ArgumentList));
        Assert.Equal(string.Empty, startInfo.Arguments);
    }

    [Fact]
    public async Task SanitizeDisk_RejectsUnsafeVolumeLabelBeforeAnyDestructiveWork()
    {
        var service = new WindowsDiskSanitizationService();

        var result = await service.SanitizeDiskAsync(
            @"\\.\PhysicalDrive99", 1024, createPartition: true, format: true,
            volumeLabel: "bad\"label", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("štítek", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
