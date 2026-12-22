using System.ComponentModel;
using System.IO;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class DiskFailureClassifierTests
{
    [Fact]
    public void WindowsDeviceNotConnectedOnUsbIsDiagnosedAsUsbDisconnect()
    {
        var ex = new IOException("ReadFile failed", new Win32Exception(1167));

        var diagnosis = DiskFailureClassifier.Classify(ex, isUsb: true);

        Assert.Equal(DiskFailureKind.DeviceDisappeared, diagnosis.Kind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, diagnosis.LikelySide);
        Assert.True(diagnosis.IsDeviceUnavailable);
        Assert.Equal(1167, diagnosis.NativeErrorCode);
        Assert.Equal(DiskFailureClassifier.AdviceUsbDisconnected, diagnosis.AdviceKey);
    }

    [Fact]
    public void WindowsDeviceNotConnectedOnInternalDiskIsDiagnosedAsDeviceDisappearance()
    {
        var ex = new IOException("ReadFile failed", new Win32Exception(1167));

        var diagnosis = DiskFailureClassifier.Classify(ex, isUsb: false);

        Assert.Equal(DiskFailureKind.DeviceDisappeared, diagnosis.Kind);
        Assert.Equal(DiskFailureSide.Device, diagnosis.LikelySide);
        Assert.True(diagnosis.IsDeviceUnavailable);
        Assert.Equal(DiskFailureClassifier.AdviceDeviceDisappeared, diagnosis.AdviceKey);
    }

    [Fact]
    public void UsbTimeoutAndCrcAreAttributedToUsbBridgeRatherThanMedia()
    {
        var timeout = DiskFailureClassifier.Classify(
            new IOException("ReadFile failed", new Win32Exception(121)), isUsb: true);
        var crc = DiskFailureClassifier.Classify(
            new IOException("ReadFile failed", new Win32Exception(23)), isUsb: true);

        Assert.Equal(DiskFailureKind.IoTimeout, timeout.Kind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, timeout.LikelySide);
        Assert.Equal(DiskFailureClassifier.AdviceUsbTimeout, timeout.AdviceKey);

        Assert.Equal(DiskFailureKind.UsbBridgeCommunication, crc.Kind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, crc.LikelySide);
        Assert.Equal(DiskFailureClassifier.AdviceUsbBridge, crc.AdviceKey);
    }

    [Fact]
    public void NonUsbCrcAndTimeoutAreAttributedToDevice()
    {
        var crc = DiskFailureClassifier.Classify(
            new IOException("ReadFile failed", new Win32Exception(23)), isUsb: false);
        var timeout = DiskFailureClassifier.Classify(
            new IOException("ReadFile failed", new Win32Exception(121)), isUsb: false);

        Assert.Equal(DiskFailureKind.MediaReadError, crc.Kind);
        Assert.Equal(DiskFailureSide.Device, crc.LikelySide);
        Assert.Equal(DiskFailureClassifier.AdviceMediaError, crc.AdviceKey);

        Assert.Equal(DiskFailureKind.IoTimeout, timeout.Kind);
        Assert.Equal(DiskFailureSide.Device, timeout.LikelySide);
        Assert.Equal(DiskFailureClassifier.AdviceDeviceTimeout, timeout.AdviceKey);
    }

    [Fact]
    public void PermissionAndBusyErrorsAreNotMisdiagnosedAsHardwareFailure()
    {
        var denied = DiskFailureClassifier.Classify(
            new UnauthorizedAccessException("Access is denied."), isUsb: true);
        var busy = DiskFailureClassifier.Classify(
            new IOException("Sharing violation", new Win32Exception(32)), isUsb: true);

        Assert.Equal(DiskFailureKind.AccessDenied, denied.Kind);
        Assert.Equal(DiskFailureSide.HostOrPermission, denied.LikelySide);
        Assert.False(denied.IsDeviceUnavailable);
        Assert.Equal(DiskFailureClassifier.AdviceAccessDenied, denied.AdviceKey);

        Assert.Equal(DiskFailureKind.DeviceBusy, busy.Kind);
        Assert.Equal(DiskFailureSide.HostOrPermission, busy.LikelySide);
        Assert.Equal(DiskFailureClassifier.AdviceDeviceBusy, busy.AdviceKey);
    }

    [Fact]
    public void SanitizationErrorCodesKeepTheirDiagnosticMeaning()
    {
        var disappeared = DiskFailureClassifier.ClassifyFailure(
            "DEVICE_DISAPPEARED", "Device disappeared during read", isUsb: true);
        var usbRetry = DiskFailureClassifier.ClassifyFailure(
            "USB_COMM_RETRY", "CRC retry", isUsb: true);
        var nonZero = DiskFailureClassifier.ClassifyFailure(
            "NON_ZERO_DATA", "Ověření našlo nenulová data", isUsb: false);

        Assert.Equal(DiskFailureKind.DeviceDisappeared, disappeared.Kind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, disappeared.LikelySide);
        Assert.Equal(DiskFailureKind.UsbBridgeCommunication, usbRetry.Kind);
        Assert.Equal(DiskFailureClassifier.AdviceUsbBridge, usbRetry.AdviceKey);
        Assert.Equal(DiskFailureKind.DataIntegrity, nonZero.Kind);
        Assert.Equal(DiskFailureClassifier.AdviceDataIntegrity, nonZero.AdviceKey);
    }

    [Fact]
    public void MessageFallbackRecognizesDeviceLossAndTimeouts()
    {
        var lost = DiskFailureClassifier.Classify(
            new IOException("Device is not connected"), isUsb: false);
        var timeout = DiskFailureClassifier.Classify(
            new TimeoutException("Device did not respond during Read at offset 0."), isUsb: true);
        var eof = DiskFailureClassifier.ClassifyPrematureEnd(isUsb: true);

        Assert.Equal(DiskFailureKind.DeviceDisappeared, lost.Kind);
        Assert.Equal(DiskFailureClassifier.AdviceDeviceDisappeared, lost.AdviceKey);

        Assert.Equal(DiskFailureKind.IoTimeout, timeout.Kind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, timeout.LikelySide);
        Assert.Equal(DiskFailureClassifier.AdviceUsbTimeout, timeout.AdviceKey);

        Assert.Equal(DiskFailureKind.DeviceDisappeared, eof.Kind);
        Assert.Equal(DiskFailureSide.UsbBridgeOrCable, eof.LikelySide);
        Assert.Equal("UNEXPECTED_END_OF_DEVICE", eof.Code);
    }

    [Fact]
    public void UnknownFailureStillCarriesActionableGenericAdvice()
    {
        var diagnosis = DiskFailureClassifier.Classify(new InvalidOperationException("unexpected"), isUsb: false);

        Assert.Equal(DiskFailureKind.Unknown, diagnosis.Kind);
        Assert.False(diagnosis.IsDeviceUnavailable);
        Assert.Equal(DiskFailureClassifier.AdviceUnknown, diagnosis.AdviceKey);
    }
}
