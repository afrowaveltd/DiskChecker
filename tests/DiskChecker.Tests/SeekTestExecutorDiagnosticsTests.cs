using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Hardware;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SeekTestExecutorDiagnosticsTests
{
    [Theory]
    [InlineData(DiskFailureKind.DeviceDisappeared, 1, true)]
    [InlineData(DiskFailureKind.DeviceNotReady, 1, true)]
    [InlineData(DiskFailureKind.AccessDenied, 1, true)]
    [InlineData(DiskFailureKind.DeviceBusy, 1, true)]
    [InlineData(DiskFailureKind.OpenFailed, 1, true)]
    [InlineData(DiskFailureKind.UsbBridgeCommunication, 1, false)]
    [InlineData(DiskFailureKind.UsbBridgeCommunication, 3, true)]
    [InlineData(DiskFailureKind.IoTimeout, 2, false)]
    [InlineData(DiskFailureKind.IoTimeout, 3, true)]
    [InlineData(DiskFailureKind.MediaReadError, 10, false)]
    public void FatalSeekFailuresAbortBeforeAllSeeksAreWasted(DiskFailureKind kind, int consecutive, bool expected)
    {
        Assert.Equal(expected, SeekTestExecutor.ShouldAbortSeekLoop(kind, consecutive));
    }

    [Fact]
    public async Task UnopenableDeviceIsReportedAsAbortedFailureWithDiagnosisInsteadOfCompleted()
    {
        var executor = new SeekTestExecutor();
        string missing = Path.Combine(Path.GetTempPath(), $"dc-missing-seek-{Guid.NewGuid():N}");
        var request = new SeekTestRequest
        {
            Drive = new CoreDriveInfo
            {
                Path = missing,
                Name = "Missing device",
                TotalSize = 16 * 1024 * 1024,
                IsPhysical = true,
                BusType = CoreBusType.Usb,
            },
            TestType = SeekTestType.Random,
            SeekCount = 5,
            BlockSizeBytes = 4096,
            TimeoutSeconds = 5,
        };

        var result = await executor.ExecuteAsync(request, null, TestContext.Current.CancellationToken);

        Assert.False(result.IsCompleted);
        Assert.True(result.WasAborted);
        Assert.False(string.IsNullOrWhiteSpace(result.Notes));
        Assert.NotNull(result.FailureKind);
        Assert.NotNull(result.FailureAdviceKey);
        Assert.Equal(DiskFailureKind.OpenFailed, result.FailureKind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, result.FailureSide);
        Assert.Equal(DiskFailureClassifier.AdviceOpenFailed, result.FailureAdviceKey);
        Assert.NotEmpty(result.Samples);
        Assert.All(result.Samples, sample => Assert.True(sample.HasError));
    }
}
