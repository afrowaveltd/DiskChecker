using System.ComponentModel;
using System.IO;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>Coarse classification of a disk I/O failure for user-facing guidance.</summary>
public enum DiskFailureKind
{
    /// <summary>Not enough information to classify the failure.</summary>
    Unknown,
    /// <summary>The device disappeared, disconnected or stopped being enumerated.</summary>
    DeviceDisappeared,
    /// <summary>Device exists but is not ready (initialising, reset or transient USB state).</summary>
    DeviceNotReady,
    /// <summary>CRC, transport reset or communication failure indicative of a cable/bridge path.</summary>
    UsbBridgeCommunication,
    /// <summary>An I/O operation exceeded its response deadline.</summary>
    IoTimeout,
    /// <summary>Media read/write error (surface, EIO or CRC on a non-USB path).</summary>
    MediaReadError,
    /// <summary>Verification found a data integrity mismatch.</summary>
    DataIntegrity,
    /// <summary>Access denied or insufficient privileges.</summary>
    AccessDenied,
    /// <summary>Device or volume is in use by another process.</summary>
    DeviceBusy,
    /// <summary>Device could not be opened for direct I/O.</summary>
    OpenFailed,
    /// <summary>Invalid parameter or unsupported operation for this device.</summary>
    InvalidOperation
}

/// <summary>Which side of the I/O path is the most likely source of the failure.</summary>
public enum DiskFailureSide
{
    /// <summary>Cause cannot be attributed from the available evidence.</summary>
    Unknown,
    /// <summary>Likely the disk/device or its media.</summary>
    Device,
    /// <summary>Likely the USB bridge/adapter, cable, port or power delivery.</summary>
    UsbBridgeOrCable,
    /// <summary>Likely host configuration, privileges or a competing process.</summary>
    HostOrPermission
}

/// <summary>Diagnosis of a disk failure with a localization key for actionable advice.</summary>
public sealed record DiskFailureDiagnosis(
    DiskFailureKind Kind,
    DiskFailureSide LikelySide,
    bool IsDeviceUnavailable,
    bool RetryMayHelp,
    string AdviceKey,
    string? Code = null,
    int? NativeErrorCode = null);

/// <summary>
/// Classifies native and managed disk I/O failures so callers can tell a
/// disappeared disk from a USB bridge/cable/power problem, permissions or busy
/// device issues, and show actionable guidance instead of a raw exception.
/// </summary>
public static class DiskFailureClassifier
{
    public const string AdviceDeviceDisappeared = "DiskFailure.Advice.DeviceDisappeared";
    public const string AdviceUsbDisconnected = "DiskFailure.Advice.UsbDisconnected";
    public const string AdviceDeviceNotReady = "DiskFailure.Advice.DeviceNotReady";
    public const string AdviceUsbBridge = "DiskFailure.Advice.UsbBridge";
    public const string AdviceUsbTimeout = "DiskFailure.Advice.UsbTimeout";
    public const string AdviceDeviceTimeout = "DiskFailure.Advice.DeviceTimeout";
    public const string AdviceMediaError = "DiskFailure.Advice.MediaError";
    public const string AdviceDataIntegrity = "DiskFailure.Advice.DataIntegrity";
    public const string AdviceAccessDenied = "DiskFailure.Advice.AccessDenied";
    public const string AdviceDeviceBusy = "DiskFailure.Advice.DeviceBusy";
    public const string AdviceOpenFailed = "DiskFailure.Advice.OpenFailed";
    public const string AdviceInvalidOperation = "DiskFailure.Advice.InvalidOperation";
    public const string AdviceUnknown = "DiskFailure.Advice.Unknown";

    // Codes emitted by sanitization/safe workflow error details.
    public const string CodeDeviceDisappeared = "DEVICE_DISAPPEARED";
    public const string CodeUsbCommRetry = "USB_COMM_RETRY";
    public const string CodeUsbTransition = "USB_TRANSITION_RECOVERY";
    public const string CodeNonZeroData = "NON_ZERO_DATA";
    public const string CodeUnreadable = "DEVICE_UNREADABLE";

    /// <summary>Classifies an exception using native error codes and message fallbacks.</summary>
    public static DiskFailureDiagnosis Classify(Exception? exception, bool isUsb = false, string? errorCode = null)
    {
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            var byCode = ClassifyFailure(errorCode, exception?.Message, isUsb, ExtractNativeCode(exception));
            if (byCode.Kind != DiskFailureKind.Unknown)
            {
                return byCode;
            }
        }

        if (exception is null)
        {
            return Unknown(isUsb);
        }

        if (exception is UnauthorizedAccessException)
        {
            return new DiskFailureDiagnosis(
                DiskFailureKind.AccessDenied, DiskFailureSide.HostOrPermission, false, false,
                AdviceAccessDenied, null, null);
        }

        if (exception is TimeoutException)
        {
            return Timeout(isUsb, message: exception.Message);
        }

        var win32 = FindWin32(exception);
        if (win32 is not null)
        {
            var classified = ClassifyNativeCode(win32.NativeErrorCode, isUsb, exception.Message, windowsCodes: true);
            if (classified.Kind != DiskFailureKind.Unknown)
            {
                return classified;
            }
        }

        int? native = ExtractNativeCode(exception);
        if (native is { } code)
        {
            var classified = ClassifyNativeCode(code, isUsb, exception.Message);
            if (classified.Kind != DiskFailureKind.Unknown)
            {
                return classified;
            }
        }

        if (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return DeviceLost(isUsb, exception.Message);
        }

        var byMessage = ClassifyMessage(exception.Message, isUsb, exception is IOException ? "IO" : null);
        if (byMessage.Kind != DiskFailureKind.Unknown)
        {
            return byMessage;
        }

        return Unknown(isUsb);
    }

    /// <summary>Classifies a sanitizer/test error code and optional message.</summary>
    public static DiskFailureDiagnosis ClassifyFailure(
        string? errorCode,
        string? message,
        bool isUsb = false,
        int? nativeErrorCode = null)
    {
        string code = (errorCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length > 0)
        {
            if (code is CodeDeviceDisappeared or "DEVICE_NOT_CONNECTED" or "USB_DISCONNECTED" or "DISCONNECTED")
            {
                return DeviceLost(isUsb, message);
            }

            if (code is "USB_TIMEOUT" or "SEEK_TIMEOUT" or "TIMEOUT" or "TIMEOUT_ERROR")
            {
                return Timeout(isUsb, message);
            }

            if (code is CodeUsbCommRetry or CodeUsbTransition or "USB_COMM_ERROR")
            {
                return UsbBridgeCommunication(isUsb, message);
            }

            if (code is CodeNonZeroData or "VERIFY_FAILED" or "DATA_INTEGRITY")
            {
                return new DiskFailureDiagnosis(
                    DiskFailureKind.DataIntegrity, DiskFailureSide.Device, false, false,
                    AdviceDataIntegrity, code, nativeErrorCode);
            }

            if (code is "ZERO_BYTE_READ" or "ZERO_BYTES_READ" or "PARTIAL_READ" or "READ_FAILED")
            {
                return new DiskFailureDiagnosis(
                    DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                    AdviceMediaError, code, nativeErrorCode);
            }

            if (code is "ZERO_BYTE_WRITE" or "PARTIAL_WRITE" or "WRITE_FAILED")
            {
                return new DiskFailureDiagnosis(
                    DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                    AdviceMediaError, code, nativeErrorCode);
            }

            if (code is "ACCESS_DENIED" or "RAW_OPEN_ACCESS_DENIED")
            {
                return new DiskFailureDiagnosis(
                    DiskFailureKind.AccessDenied, DiskFailureSide.HostOrPermission, false, false,
                    AdviceAccessDenied, code, nativeErrorCode);
            }

            if (code is "DEVICE_BUSY" or "SHARING_VIOLATION")
            {
                return new DiskFailureDiagnosis(
                    DiskFailureKind.DeviceBusy, DiskFailureSide.HostOrPermission, false, false,
                    AdviceDeviceBusy, code, nativeErrorCode);
            }

            if (code is "OPEN_FAILED")
            {
                return OpenFailed(isUsb, nativeErrorCode, message);
            }
        }

        if (nativeErrorCode is { } native)
        {
            var byNative = ClassifyNativeCode(native, isUsb, message);
            if (byNative.Kind != DiskFailureKind.Unknown)
            {
                return byNative;
            }
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            var byMessage = ClassifyMessage(message, isUsb, errorCode);
            if (byMessage.Kind != DiskFailureKind.Unknown)
            {
                return byMessage;
            }
        }

        return Unknown(isUsb);
    }

    /// <summary>Classifies a native Win32 or errno error code.</summary>
    public static DiskFailureDiagnosis ClassifyNative(int nativeErrorCode, bool isUsb, string? message = null) =>
        ClassifyNativeCode(nativeErrorCode, isUsb, message);

    /// <summary>Classifies a failure to open a device for direct I/O.</summary>
    public static DiskFailureDiagnosis ClassifyOpenFailure(int nativeErrorCode, bool isUsb, string? message = null)
    {
        var diagnosis = ClassifyNativeCode(nativeErrorCode, isUsb, message);
        return diagnosis.Kind == DiskFailureKind.Unknown
            ? new DiskFailureDiagnosis(
                DiskFailureKind.OpenFailed,
                isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Unknown,
                false, false, AdviceOpenFailed, "OPEN_FAILED",
                nativeErrorCode == 0 ? null : nativeErrorCode)
            : diagnosis with { Code = "OPEN_FAILED" };
    }

    /// <summary>Classifies an unexpected end-of-device / premature EOF read.</summary>
    public static DiskFailureDiagnosis ClassifyPrematureEnd(bool isUsb, string? message = null)
    {
        return new DiskFailureDiagnosis(
            DiskFailureKind.DeviceDisappeared,
            isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Device,
            true,
            true,
            isUsb ? AdviceUsbDisconnected : AdviceDeviceDisappeared,
            "UNEXPECTED_END_OF_DEVICE",
            null);
    }

    private static DiskFailureDiagnosis ClassifyNativeCode(int code, bool isUsb, string? message, bool? windowsCodes = null)
    {
        if (!(windowsCodes ?? OperatingSystem.IsWindows()))
        {
            return ClassifyErrno(code, isUsb, message);
        }

        switch (code)
        {
            case 1167: // ERROR_DEVICE_NOT_CONNECTED
            case 64:   // ERROR_NETNAME_DELETED (USB device path vanished)
                return DeviceLost(isUsb, message, code);

            case 21: // ERROR_NOT_READY
            case 31 when !isUsb: // ERROR_GEN_FAILURE on non-USB path often means media/device fault
                return isUsb
                    ? new DiskFailureDiagnosis(
                        DiskFailureKind.DeviceNotReady, DiskFailureSide.UsbBridgeOrCable, true, true,
                        AdviceDeviceNotReady, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code)
                    : new DiskFailureDiagnosis(
                        DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                        AdviceMediaError, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code);

            case 31:
            case 1117: // ERROR_REQUEST_ABORTED
                return isUsb
                    ? UsbBridgeCommunication(isUsb, message, code)
                    : new DiskFailureDiagnosis(
                        DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                        AdviceMediaError, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code);

            case 121: // ERROR_SEM_TIMEOUT
            case 258: // WAIT_TIMEOUT
            case 1460: // ERROR_TIMEOUT
                return Timeout(isUsb, message, code);

            case 23: // ERROR_CRC
                return isUsb
                    ? UsbBridgeCommunication(isUsb, message, code)
                    : new DiskFailureDiagnosis(
                        DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                        AdviceMediaError, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code);

            case 5:  // ERROR_ACCESS_DENIED
                return new DiskFailureDiagnosis(
                    DiskFailureKind.AccessDenied, DiskFailureSide.HostOrPermission, false, false,
                    AdviceAccessDenied, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code);

            case 32: // ERROR_SHARING_VIOLATION
            case 33: // ERROR_LOCK_VIOLATION
                return new DiskFailureDiagnosis(
                    DiskFailureKind.DeviceBusy, DiskFailureSide.HostOrPermission, false, false,
                    AdviceDeviceBusy, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code);

            case 87: // ERROR_INVALID_PARAMETER
                return new DiskFailureDiagnosis(
                    DiskFailureKind.InvalidOperation, DiskFailureSide.HostOrPermission, false, false,
                    AdviceInvalidOperation, code.ToString(System.Globalization.CultureInfo.InvariantCulture), code);

            default:
                return Unknown(isUsb, nativeErrorCode: code);
        }
    }

    private static DiskFailureDiagnosis ClassifyErrno(int errno, bool isUsb, string? message)
    {
        switch (errno)
        {
            case 6:   // ENXIO
            case 9:   // EBADF
            case 19:  // ENODEV
                return DeviceLost(isUsb, message, errno);

            case 5:   // EIO
                return isUsb
                    ? UsbBridgeCommunication(isUsb, message, errno)
                    : new DiskFailureDiagnosis(
                        DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                        AdviceMediaError, errno.ToString(System.Globalization.CultureInfo.InvariantCulture), errno);

            case 110: // ETIMEDOUT
                return Timeout(isUsb, message, errno);

            case 1:   // EPERM
            case 13:  // EACCES
                return new DiskFailureDiagnosis(
                    DiskFailureKind.AccessDenied, DiskFailureSide.HostOrPermission, false, false,
                    AdviceAccessDenied, errno.ToString(System.Globalization.CultureInfo.InvariantCulture), errno);

            case 16:  // EBUSY
                return new DiskFailureDiagnosis(
                    DiskFailureKind.DeviceBusy, DiskFailureSide.HostOrPermission, false, false,
                    AdviceDeviceBusy, errno.ToString(System.Globalization.CultureInfo.InvariantCulture), errno);

            case 22:  // EINVAL
            case 95:  // EOPNOTSUPP
                return new DiskFailureDiagnosis(
                    DiskFailureKind.InvalidOperation, DiskFailureSide.HostOrPermission, false, false,
                    AdviceInvalidOperation, errno.ToString(System.Globalization.CultureInfo.InvariantCulture), errno);

            default:
                return Unknown(isUsb, nativeErrorCode: errno);
        }
    }

    private static DiskFailureDiagnosis ClassifyMessage(string? message, bool isUsb, string? code)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return Unknown(isUsb);
        }

        string text = message.ToLowerInvariant();
        if (ContainsAny(text, "device is not connected", "no such device", "device disappeared",
                "device not found", "is not present", "device unavailable", "no such file",
                "could not find file", "enodev", "enxio"))
        {
            return DeviceLost(isUsb, message);
        }

        if (ContainsAny(text, "semaphore timeout", "timed out", "timeout", "did not respond",
                "not respond", "unresponsive", "waited too long", "etimedout"))
        {
            return Timeout(isUsb, message);
        }

        if (ContainsAny(text, "cyclic redundancy", " crc", "crc ", "data error", "io error",
                "i/o error", "input/output error", "eio"))
        {
            return isUsb
                ? UsbBridgeCommunication(isUsb, message)
                : new DiskFailureDiagnosis(
                    DiskFailureKind.MediaReadError, DiskFailureSide.Device, false, false,
                    AdviceMediaError, code, null);
        }

        if (ContainsAny(text, "access is denied", "access denied", "permission denied", "unauthorized",
                "odmítnut", "odepřen"))
        {
            return new DiskFailureDiagnosis(
                DiskFailureKind.AccessDenied, DiskFailureSide.HostOrPermission, false, false,
                AdviceAccessDenied, code, null);
        }

        if (ContainsAny(text, "sharing violation", "being used by another process", "locked",
                "is busy", "busy", "používán jiným"))
        {
            return new DiskFailureDiagnosis(
                DiskFailureKind.DeviceBusy, DiskFailureSide.HostOrPermission, false, false,
                AdviceDeviceBusy, code, null);
        }

        if (ContainsAny(text, "non-zero", "nonzero", "pattern mismatch", "verification failed",
                "nesouhlasí", "nenulová"))
        {
            return new DiskFailureDiagnosis(
                DiskFailureKind.DataIntegrity, DiskFailureSide.Device, false, false,
                AdviceDataIntegrity, code, null);
        }

        if (ContainsAny(text, "unexpected end", "premature end", "short read", "end of stream",
                "not ready", "není připraven"))
        {
            return text.Contains("not ready", StringComparison.Ordinal) || text.Contains("není připraven", StringComparison.Ordinal)
                ? new DiskFailureDiagnosis(
                    DiskFailureKind.DeviceNotReady,
                    isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Device,
                    true, true, AdviceDeviceNotReady, code, null)
                : ClassifyPrematureEnd(isUsb, message);
        }

        if (text.Contains("usb", StringComparison.Ordinal) &&
            ContainsAny(text, "reset", "disconnect", "communication", "bridge", "můstek"))
        {
            return UsbBridgeCommunication(isUsb, message);
        }

        return Unknown(isUsb);
    }

    private static DiskFailureDiagnosis DeviceLost(bool isUsb, string? message, int? native = null) =>
        new(
            DiskFailureKind.DeviceDisappeared,
            isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Device,
            true,
            true,
            isUsb ? AdviceUsbDisconnected : AdviceDeviceDisappeared,
            null,
            native);

    private static DiskFailureDiagnosis Timeout(bool isUsb, string? message, int? native = null) =>
        new(
            DiskFailureKind.IoTimeout,
            isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Device,
            false,
            true,
            isUsb ? AdviceUsbTimeout : AdviceDeviceTimeout,
            native?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            native);

    private static DiskFailureDiagnosis UsbBridgeCommunication(bool isUsb, string? message, int? native = null) =>
        new(
            DiskFailureKind.UsbBridgeCommunication,
            isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Device,
            false,
            true,
            isUsb ? AdviceUsbBridge : AdviceMediaError,
            native?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            native);

    private static DiskFailureDiagnosis OpenFailed(bool isUsb, int? native, string? message) =>
        new(
            DiskFailureKind.OpenFailed,
            isUsb ? DiskFailureSide.UsbBridgeOrCable : DiskFailureSide.Unknown,
            false,
            false,
            AdviceOpenFailed,
            "OPEN_FAILED",
            native);
    private static DiskFailureDiagnosis Unknown(bool isUsb, int? nativeErrorCode = null) =>
        new(
            DiskFailureKind.Unknown,
            DiskFailureSide.Unknown,
            false,
            false,
            AdviceUnknown,
            null,
            nativeErrorCode);

    private static bool ContainsAny(string text, params string[] values) =>
        values.Any(value => text.Contains(value, StringComparison.Ordinal));

    private static Win32Exception? FindWin32(Exception exception)
    {
        for (int depth = 0; depth < 8; depth++)
        {
            if (exception is Win32Exception win32)
            {
                return win32;
            }
            if (exception.InnerException is null)
            {
                break;
            }
            exception = exception.InnerException;
        }
        return null;
    }

    private static int? ExtractNativeCode(Exception? exception)
    {
        for (int depth = 0; exception is not null && depth < 8; depth++, exception = exception.InnerException)
        {
            if (exception is Win32Exception win32)
            {
                return win32.NativeErrorCode;
            }
        }

        if (exception is null)
        {
            return null;
        }

        int low = exception.HResult & 0xFFFF;
        return low is 1 or 5 or 6 or 9 or 13 or 16 or 19 or 21 or 22 or 23 or 31 or 32 or 33 or 64 or 110
            or 121 or 258 or 1117 or 1167 or 1460 or 87 or 95
            ? low
            : null;
    }
}
