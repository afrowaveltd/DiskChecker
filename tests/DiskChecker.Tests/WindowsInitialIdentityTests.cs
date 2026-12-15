using System;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class WindowsInitialIdentityTests
{
    private const long Capacity = 1024;

    private static SmartaData Smart(string? serial = "MEDIA-1234") => new()
    {
        SerialNumber = serial ?? string.Empty,
        TotalSize = Capacity,
        IsFromCache = false,
        IsDiagnosticInvalid = false
    };

    private static WindowsUsbReadRecovery.Descriptor Descriptor(
        string? serial = "MEDIA-1234", long capacity = Capacity, bool isUsb = true) =>
        new(serial, capacity, isUsb);

    [Fact]
    public void MatchingNativeAndFreshSmartIdentityAllowsWrite()
    {
        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(Descriptor(), Smart(), Capacity));
    }

    [Fact]
    public void MatchingNonUsbDescriptorAlsoAllowsWrite()
    {
        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("MEDIA-1234", Capacity, isUsb: false), Smart(), Capacity));
    }

    [Theory]
    [InlineData("BRIDGE-1234", Capacity, "MEDIA-1234")]
    [InlineData("MEDIA-1234", Capacity, "OTHER-1234")]
    [InlineData("MEDIA-1234", 2048, "MEDIA-1234")]
    [InlineData("00000000", Capacity, "MEDIA-1234")]
    public void MismatchedSerialOrCapacityRefusesWrite(
        string? nativeSerial, long nativeCapacity, string? smartSerial)
    {
        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor(nativeSerial, nativeCapacity), Smart(smartSerial), Capacity);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("UNKNOWN")]
    [InlineData("MEDIA-1234")]
    public void MissingNativeDescriptorRefusesWrite(string? _)
    {
        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(null, Smart(), Capacity);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingFreshSmartRefusesWrite()
    {
        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(Descriptor(), null, Capacity);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UsbBridgeCapacityReportingDifferenceWithinToleranceAllowsWrite()
    {
        const long handleCapacity = 2_000_398_934_016;
        const long reportedTargetCapacity = 2_000_396_321_280; // ~2.5 MiB smaller (WMI vs handle)
        var smart = new SmartaData
        {
            SerialNumber = "MEDIA-1234",
            TotalSize = handleCapacity,
            IsFromCache = false,
            IsDiagnosticInvalid = false
        };

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("MEDIA-1234", handleCapacity, isUsb: true), smart, reportedTargetCapacity));
    }

    [Fact]
    public void HandleCapacitySmallerThanConfirmedTargetRefusesWrite()
    {
        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("MEDIA-1234", 1024, isUsb: true), Smart(), 1024 + 2048);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CapacityDifferenceBeyondReportingToleranceRefusesWrite()
    {
        const long handleCapacity = 2_000_398_934_016;
        const long reportedTargetCapacity = 2_000_398_934_016 - (64L * 1024 * 1024);
        var smart = new SmartaData
        {
            SerialNumber = "MEDIA-1234",
            TotalSize = handleCapacity,
            IsFromCache = false,
            IsDiagnosticInvalid = false
        };

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("MEDIA-1234", handleCapacity, isUsb: true), smart, reportedTargetCapacity);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FreshSmartCapacityBeyondReportingToleranceRefusesWrite()
    {
        const long capacity = 2_000_398_934_016;
        var smart = new SmartaData
        {
            SerialNumber = "MEDIA-1234",
            TotalSize = capacity - (64L * 1024 * 1024),
            IsFromCache = false,
            IsDiagnosticInvalid = false
        };

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("MEDIA-1234", capacity, isUsb: true), smart, capacity);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, false, "MEDIA-1234")]
    [InlineData(false, true, "MEDIA-1234")]
    [InlineData(false, false, null)]
    [InlineData(false, false, "UNKNOWN")]
    public void CachedInvalidOrUnreliableSmartRefusesWrite(
        bool cached, bool diagnosticInvalid, string? serial)
    {
        var smart = new SmartaData
        {
            SerialNumber = serial ?? string.Empty,
            TotalSize = Capacity,
            IsFromCache = cached,
            IsDiagnosticInvalid = diagnosticInvalid
        };

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(Descriptor(), smart, Capacity);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }
}
