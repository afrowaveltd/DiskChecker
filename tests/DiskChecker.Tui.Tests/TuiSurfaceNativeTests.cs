using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiSurfaceNativeTests
{
    [Fact]
    public async Task WriteVerifySeparatesReadBackSamplesEvenBelowTheSamplingInterval()
    {
        var path = Path.GetTempFileName();
        try
        {
            const int size = 8192;
            var options = new TuiSurfaceTestOptions(TuiSurfaceOperation.WriteVerify,
                BlockSizeBytes: 4096, SampleIntervalBlocks: 64);
            var report = await TuiSurfaceTestRunner.RunAsync(path, size, options, null,
                TestContext.Current.CancellationToken);

            Assert.True(report.Completed, report.FailureMessage);
            Assert.Collection(report.Samples,
                write => { Assert.Equal("Write", write.Phase); Assert.Equal(size, write.OffsetBytes); },
                read => { Assert.Equal("Read", read.Phase); Assert.Equal(size, read.OffsetBytes); });
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static CoreDriveInfo Disk() => new()
    {
        Name = "Synthetic SSD", Path = "/dev/synth0", TotalSize = 10L * 1024 * 1024 * 1024,
        SerialNumber = "SYNTH-SURF-1", SupportsSmart = true, BusType = CoreBusType.Sata
    };

    private static SmartaData Smart() => new()
    {
        DeviceType = "nvme",
        Temperature = 41,
        PowerOnHours = 1000,
        ReallocatedSectorCount = 0
    };

    private static TuiSurfaceTestReport Report(TuiSurfaceOperation operation = TuiSurfaceOperation.ReadScan)
    {
        var report = new TuiSurfaceTestReport
        {
            TotalBytes = Disk().TotalSize,
            ProcessedBytes = Disk().TotalSize,
            Operation = operation,
            ErrorCount = 2,
            AverageSpeedMbps = 420.5,
            MaxSpeedMbps = 510.0,
            MinSpeedMbps = 300.0,
            Duration = TimeSpan.FromMinutes(2),
            Completed = true,
        };
        report.Samples.Add(new SurfaceTestSample { ThroughputMbps = 420.5 });
        return report;
    }

    [Fact]
    public void MapperPreservesRealReportMetricsAndFullDiskFlag()
    {
        var disk = Disk();
        var result = TuiSurfaceResultMapper.Create(disk, Smart(), Report());

        Assert.Equal("Synthetic SSD", result.DriveModel);
        Assert.Equal("SYNTH-SURF-1", result.DriveSerialNumber);
        Assert.Equal(disk.TotalSize, result.DriveTotalBytes);
        Assert.Equal(SurfaceTestOperation.ReadOnly, result.Operation);
        Assert.True(result.FullDiskRead);
        Assert.Equal(DriveTechnology.Nvme, result.Technology);
        Assert.Equal(disk.TotalSize, result.TotalBytesTested);
        Assert.Equal(420.5, result.AverageSpeedMbps);
        Assert.Equal(510.0, result.PeakSpeedMbps);
        Assert.Equal(300.0, result.MinSpeedMbps);
        Assert.Equal(2, result.ErrorCount);
        Assert.Equal(41, result.CurrentTemperatureCelsius);
        Assert.Equal(1000, result.PowerOnHours);
        Assert.Single(result.Samples);
    }

    [Fact]
    public async Task SurfaceWriteVerifyWritesZerosAndVerifiesThem()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dc-surface-{Guid.NewGuid():N}.bin");
        try
        {
            byte[] initial = Enumerable.Repeat((byte)0xA5, 64 * 1024).ToArray();
            await File.WriteAllBytesAsync(path, initial, TestContext.Current.CancellationToken);
            var report = await TuiSurfaceTestRunner.RunAsync(
                path, initial.Length,
                new TuiSurfaceTestOptions(TuiSurfaceOperation.WriteVerify, BlockSizeBytes: 4096),
                progress: null,
                TestContext.Current.CancellationToken);
            Assert.True(report.Completed);
            Assert.Equal(0, report.ErrorCount);
            byte[] after = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            Assert.All(after, b => Assert.Equal((byte)0, b));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MapperMarksWriteAndPartialRunsHonestly()
    {
        var disk = Disk();
        var write = TuiSurfaceResultMapper.Create(disk, Smart(), Report(TuiSurfaceOperation.WriteVerify));
        var partial = Report();
        partial.ProcessedBytes = 512L * 1024 * 1024;
        partial.TotalBytes = 512L * 1024 * 1024;

        var partialResult = TuiSurfaceResultMapper.Create(disk, Smart(), partial);

        Assert.Equal(SurfaceTestOperation.WritePattern, write.Operation);
        Assert.False(write.FullDiskRead);
        Assert.False(partialResult.FullDiskRead);
    }

    [Fact]
    public async Task TruncatedUsbSurfaceScanReportsDiagnosisAndNeverClaimsFullRead()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dc-truncated-{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllBytesAsync(path, new byte[4096], TestContext.Current.CancellationToken);
            var options = new TuiSurfaceTestOptions(TuiSurfaceOperation.ReadScan, BlockSizeBytes: 4096)
            {
                IsUsb = true,
            };

            var report = await TuiSurfaceTestRunner.RunAsync(path, 64 * 1024, options, null,
                TestContext.Current.CancellationToken);

            Assert.False(report.Completed);
            Assert.Contains("Unexpected end", report.FailureMessage ?? string.Empty);
            Assert.Equal(DiskChecker.Core.Services.DiskFailureKind.DeviceDisappeared, report.FailureKind);
            Assert.Equal(DiskChecker.Core.Services.DiskFailureSide.UsbBridgeOrCable, report.FailureSide);
            Assert.Equal(DiskChecker.Core.Services.DiskFailureClassifier.AdviceUsbDisconnected, report.FailureAdviceKey);

            var result = TuiSurfaceResultMapper.Create(Disk(), Smart(), report);
            Assert.False(result.FullDiskRead);
            Assert.Equal(report.FailureKind, result.FailureKind);
            Assert.Equal(report.FailureAdviceKey, result.FailureAdviceKey);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task ZeroSizeDeviceIsRejectedInsteadOfReportedAsCompleted()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dc-zero-{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllBytesAsync(path, Array.Empty<byte>(), TestContext.Current.CancellationToken);
            var report = await TuiSurfaceTestRunner.RunAsync(
                path, 0,
                new TuiSurfaceTestOptions(TuiSurfaceOperation.ReadScan, BlockSizeBytes: 4096),
                null,
                TestContext.Current.CancellationToken);

            Assert.False(report.Completed);
            Assert.False(string.IsNullOrWhiteSpace(report.FailureMessage));
            Assert.NotNull(report.FailureKind);
            Assert.NotNull(report.FailureAdviceKey);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ProgressStateFormatsRealProgress()
    {
        using var harness = TestHarness.Create(language: "en");
        var state = new TuiSurfaceProgressState();
        Assert.Contains("Ready to start", TuiSurfaceModel.FormatProgress(state.Snapshot(), harness.Context));

        state.Update(new SurfaceTestProgress
        {
            PercentComplete = 42.5,
            BytesProcessed = 5L * 1024 * 1024 * 1024,
            CurrentThroughputMbps = 123.4,
            TotalElapsed = TimeSpan.FromSeconds(5),
            Phase = "Read"
        });
        var text = TuiSurfaceModel.FormatProgress(state.Snapshot(), harness.Context);

        Assert.Contains("42.5 %", text);
        Assert.Contains("123.4 MB/s", text);
        Assert.Contains("00:00:05", text);
        Assert.Contains("5.00 GB", text);
    }

    [Fact]
    public void ResultFormattingUsesRealValuesAndNAForMissingSamples()
    {
        using var harness = TestHarness.Create(language: "en");
        var saved = new SurfacePersistenceOutcome(3, 77);

        var lines = TuiSurfaceModel.FormatResult(Report(), saved, harness.Context);
        var text = string.Join("\n", lines);
        Assert.Contains("avg 420.5 MB/s", text);
        Assert.Contains("min 300.0 MB/s", text);
        Assert.Contains("max 510.0 MB/s", text);
        Assert.Contains("errors 2", text);
        Assert.Contains("00:02:00", text);
        Assert.Contains("session 77", text);
        Assert.DoesNotContain("[[", text);

        var empty = Report();
        empty.Samples.Clear();
        empty.AverageSpeedMbps = 0;
        empty.MinSpeedMbps = 0;
        empty.MaxSpeedMbps = 0;
        var emptyText = string.Join("\n", TuiSurfaceModel.FormatResult(empty, null, harness.Context));
        Assert.Contains("N/A", emptyText);
        Assert.DoesNotContain("0.0 MB/s", emptyText);
    }
}
