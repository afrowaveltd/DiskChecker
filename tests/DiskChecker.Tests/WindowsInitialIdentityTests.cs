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

    [Fact]
    public void UsbBridgeSerialMismatchWithMatchingOsSerialAndSmartTargetAllowsWrite()
    {
        const long capacity = 2_000_398_934_016;
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", capacity, "MEDIA-1234",
            SerialFromSmart: true, OsSerial: "BRIDGE-1234");
        var smart = new SmartaData
        {
            SerialNumber = "MEDIA-1234",
            TotalSize = capacity,
            IsFromCache = false,
            IsDiagnosticInvalid = false
        };

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", capacity, isUsb: true), smart, capacity, expected));
    }

    [Fact]
    public void UsbBridgeSerialMismatchWithMatchingOsTargetAllowsWrite()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "BRIDGE-1234", SerialFromSmart: false);

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", Capacity, isUsb: true), Smart("MEDIA-1234"), Capacity, expected));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("OTHER-9999")]
    public void UsbBridgeSerialMismatchWithoutMatchingOsSerialRefusesWrite(string? osSerial)
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "MEDIA-1234",
            SerialFromSmart: true, OsSerial: osSerial);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", Capacity, isUsb: true), Smart("MEDIA-1234"), Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NonUsbDescriptorSerialMismatchStillRefusesWriteEvenWithTarget()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "BRIDGE-1234", SerialFromSmart: false);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", Capacity, isUsb: false), Smart("MEDIA-1234"), Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingSmartWithReliableOsTargetSerialAllowsWriteForUsbDrive()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "BRIDGE-1234", SerialFromSmart: false, OsSerial: "BRIDGE-1234");

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", Capacity, isUsb: true), null, Capacity, expected));
    }

    [Fact]
    public void MissingSmartWithReliableOsTargetSerialAllowsWriteForDirectOldDisk()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "OLD-1234", SerialFromSmart: false);

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("OLD-1234", Capacity, isUsb: false), null, Capacity, expected));
    }

    [Fact]
    public void MissingSmartWithSmartBoundTargetStillRefusesWrite()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "MEDIA-1234",
            SerialFromSmart: true, OsSerial: "BRIDGE-1234");

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", Capacity, isUsb: true), null, Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("SMART", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingSmartWithMismatchedOsSerialRefusesWrite()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "OTHER-1234", SerialFromSmart: false);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("BRIDGE-1234", Capacity, isUsb: true), null, Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("USBDISK")]
    [InlineData("00000000")]
    public void MissingSmartWithGenericHandleSerialRefusesWrite(string? serial)
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, serial ?? "", SerialFromSmart: false);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor(serial, Capacity, isUsb: true), null, Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("identit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StaleSmartWithOsBoundTargetUsesOsIdentityFallback()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "OLD-1234", SerialFromSmart: false);
        var staleSmart = new SmartaData
        {
            SerialNumber = "MEDIA-1234",
            TotalSize = Capacity,
            IsFromCache = true,
            IsDiagnosticInvalid = false
        };

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("OLD-1234", Capacity, isUsb: true), staleSmart, Capacity, expected));
    }

    [Fact]
    public void EliminationTargetWithUnreliableHandleSerialAllowsWriteWithoutSmart()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "USBDISK", SerialFromSmart: false,
            OsSerial: null, UseEliminationIdentity: true);

        Assert.Null(WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("USBDISK", Capacity, isUsb: true), null, Capacity, expected));
    }

    [Fact]
    public void EliminationTargetRefusesWhenHandleSuddenlyExposesReliableSerial()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "USBDISK", SerialFromSmart: false,
            OsSerial: null, UseEliminationIdentity: true);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("MEDIA-1234", Capacity, isUsb: true), null, Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("vylučov", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EliminationTargetRefusesChangedRawPlaceholderSerial()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "USBDISK", SerialFromSmart: false,
            OsSerial: null, UseEliminationIdentity: true);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("00000000", Capacity, isUsb: true), null, Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("změnil", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EliminationTargetRefusesSmartBoundTarget()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "MEDIA-1234", SerialFromSmart: true,
            OsSerial: null, UseEliminationIdentity: true);

        var error = WindowsDiskSanitizationService.EvaluateInitialIdentity(
            Descriptor("USBDISK", Capacity, isUsb: true), null, Capacity, expected);

        Assert.NotNull(error);
        Assert.Contains("SMART", error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EvaluateExpectedTargetAcceptsEliminationTargetWithoutSerial()
    {
        var expected = new SanitizationTargetIdentity(
            @"\\.\PHYSICALDRIVE2", Capacity, "", SerialFromSmart: false,
            OsSerial: null, UseEliminationIdentity: true);

        Assert.Null(WindowsDiskSanitizationService.EvaluateExpectedTarget(
            @"\\.\PHYSICALDRIVE2", Capacity, expected,
            Descriptor("USBDISK", Capacity, isUsb: true), null));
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
