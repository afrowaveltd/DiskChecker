using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class WindowsVolumeFormatGuardTests
{
    private static WindowsDiskSanitizationService CreateService(
        Func<string, IReadOnlyList<string>, CancellationToken, Task<CommandExecutionResult>> runner) =>
        new(null, null, null, runner);

    [Theory]
    [InlineData(@"\\.\PHYSICALDRIVE2", 2)]
    [InlineData(@"\\.\PhysicalDrive12", 12)]
    [InlineData(@"\\.\physicaldrive0", 0)]
    public void ParsePhysicalDriveNumber_AcceptsExplicitRawDiskPath(string path, int expected)
    {
        Assert.Equal(expected, WindowsDiskSanitizationService.ParsePhysicalDriveNumber(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/dev/sda")]
    [InlineData(@"\\.\PHYSICALDRIVE")]
    [InlineData(@"\\.\PHYSICALDRIVE1x")]
    [InlineData(@"\\.\PHYSICALDRIVE-1")]
    [InlineData(@"C:\\.\PhysicalDrive1")]
    [InlineData(@"\\.\HarddiskVolume1")]
    public void ParsePhysicalDriveNumber_RejectsAnythingElse(string? path)
    {
        Assert.Null(WindowsDiskSanitizationService.ParsePhysicalDriveNumber(path));
    }

    [Fact]
    public void BuildVolumeLookupScript_IsScopedToRequestedDisk()
    {
        var script = WindowsDiskSanitizationService.BuildVolumeLookupScript(3);

        Assert.Contains("Get-Disk -Number 3", script, StringComparison.Ordinal);
        Assert.Contains("Get-Partition -DiskNumber 3", script, StringComparison.Ordinal);
        Assert.DoesNotContain("list volume", script, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData('D', "Get-Partition -DriveLetter 'D'")]
    [InlineData('g', "Get-Partition -DriveLetter 'G'")]
    public void BuildVolumeMembershipScript_DoubleChecksDiskOwnership(char letter, string expectedFragment)
    {
        var script = WindowsDiskSanitizationService.BuildVolumeMembershipScript(letter);

        Assert.Contains(expectedFragment, script, StringComparison.Ordinal);
        Assert.Contains("DiskNumber", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData('1')]
    [InlineData('\\')]
    [InlineData('\'')]
    public void BuildVolumeMembershipScript_RejectsInvalidDriveLetter(char letter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => WindowsDiskSanitizationService.BuildVolumeMembershipScript(letter));
    }

    [Theory]
    [InlineData("F\n", "F")]
    [InlineData(" d \r\n", "D")]
    [InlineData("", null)]
    [InlineData("F\nG\n", null)]
    [InlineData("F\nf\n", "F")]
    [InlineData("1\n", null)]
    [InlineData("Volume 1 E RAW\n", null)]
    public void ParseSingleVolumeLetter_AcceptsOnlyOneUnambiguousDriveLetter(string output, string? expected)
    {
        Assert.Equal(expected, WindowsDiskSanitizationService.ParseSingleVolumeLetter(output));
    }

    [Theory]
    [InlineData("2\n", 2)]
    [InlineData("12\r\n", 12)]
    [InlineData("", null)]
    [InlineData("2\n3\n", null)]
    [InlineData("not-a-number", null)]
    [InlineData("-1\n", null)]
    public void ParseSingleDiskNumber_AcceptsOnlyOneNonNegativeNumber(string output, int? expected)
    {
        Assert.Equal(expected, WindowsDiskSanitizationService.ParseSingleDiskNumber(output));
    }

    [Fact]
    public async Task FindNewVolume_NeverFallsBackToDiskpartListVolume()
    {
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var service = CreateService((file, args, _) =>
        {
            calls.Add((file, args));
            // Simulates a failed/empty PowerShell lookup while an unrelated RAW volume exists.
            return Task.FromResult(new CommandExecutionResult(0, "Volume 1  E  RAW  Primary  500 GB  Healthy\n", ""));
        });

        var letter = await service.FindNewVolumeAsync(2, TestContext.Current.CancellationToken);

        Assert.Null(letter);
        var call = Assert.Single(calls);
        Assert.Equal("powershell.exe", call.File);
        Assert.Contains(call.Args, arg => arg.Contains("Get-Partition -DiskNumber 2", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, c => c.File.Equals("diskpart.exe", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(calls.SelectMany(c => c.Args), arg => arg.Contains("list volume", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FindNewVolume_ReturnsScopedLetterFromPowerShell()
    {
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var service = CreateService((file, args, _) =>
        {
            calls.Add((file, args));
            return Task.FromResult(new CommandExecutionResult(0, "F\r\n", ""));
        });

        var letter = await service.FindNewVolumeAsync(2, TestContext.Current.CancellationToken);

        Assert.Equal("F", letter);
        Assert.Equal("powershell.exe", Assert.Single(calls).File);
    }

    [Fact]
    public async Task FindNewVolume_PowerShellFailureReturnsNullWithoutOtherCommands()
    {
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var service = CreateService((file, args, _) =>
        {
            calls.Add((file, args));
            return Task.FromResult(new CommandExecutionResult(1, "E\n", "access denied"));
        });

        var letter = await service.FindNewVolumeAsync(2, TestContext.Current.CancellationToken);

        Assert.Null(letter);
        Assert.Single(calls);
    }

    [Fact]
    public async Task VerifyVolumeBelongsToDisk_AcceptsOnlyMatchingDiskNumber()
    {
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var service = CreateService((file, args, _) =>
        {
            calls.Add((file, args));
            return Task.FromResult(new CommandExecutionResult(0, "2\n", ""));
        });

        Assert.True(await service.VerifyVolumeBelongsToDiskAsync("G", 2, TestContext.Current.CancellationToken));
        Assert.Contains(calls.SelectMany(c => c.Args), arg => arg.Contains("Get-Partition -DriveLetter 'G'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyVolumeBelongsToDisk_RejectsMismatchedVolume()
    {
        var service = CreateService((_, _, _) =>
            Task.FromResult(new CommandExecutionResult(0, "3\n", "")));

        Assert.False(await service.VerifyVolumeBelongsToDiskAsync("G", 2, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("GG")]
    [InlineData("1")]
    [InlineData("G:")]
    public async Task VerifyVolumeBelongsToDisk_RejectsInvalidLetterWithoutRunningCommands(string letter)
    {
        var called = false;
        var service = CreateService((_, _, _) =>
        {
            called = true;
            return Task.FromResult(new CommandExecutionResult(0, "2\n", ""));
        });

        Assert.False(await service.VerifyVolumeBelongsToDiskAsync(letter, 2, TestContext.Current.CancellationToken));
        Assert.False(called);
    }
}
