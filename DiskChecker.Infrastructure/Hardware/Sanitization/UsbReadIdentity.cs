using System;
using System.Linq;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>
/// Reopening is permitted only when the original native handle exposed the
/// actual media serial, corroborated by a fresh SMART identity and exact size.
/// A bridge-only or placeholder serial is not sufficient.
/// </summary>
internal sealed record UsbReadIdentity(string Serial, long Capacity)
{
    internal static UsbReadIdentity? Bind(string? nativeSerial, long nativeCapacity,
        string? smartSerial, long? smartCapacity, long expectedCapacity)
    {
        var serial = Normalize(nativeSerial);
        return expectedCapacity > 0 && nativeCapacity == expectedCapacity
            && smartCapacity.HasValue && CapacitiesMatch(smartCapacity.Value, expectedCapacity)
            && IsReliable(serial) && serial == Normalize(smartSerial)
            ? new UsbReadIdentity(serial, expectedCapacity) : null;
    }

    /// <summary>
    /// Windows APIs can report slightly different capacities for the same USB bridge
    /// (Win32_DiskDrive vs IOCTL_DISK_GET_LENGTH_INFO); accept a small documented tolerance
    /// for real disks while keeping tiny synthetic/test capacities exact.
    /// </summary>
    internal const long CapacityReportingToleranceBytes = 32L * 1024 * 1024;

    internal static bool CapacitiesMatch(long first, long second)
    {
        if (first <= 0 || second <= 0) return false;
        if (first == second) return true;
        if (Math.Min(first, second) < 1024L * 1024L) return false;
        return Math.Abs(first - second) <= CapacityReportingToleranceBytes;
    }

    internal bool Matches(string? nativeSerial, long capacity)
        => capacity == Capacity && Normalize(nativeSerial) == Serial;

    internal static bool IsReliableSerial(string? value)
    {
        var serial = Normalize(value);
        return IsReliable(serial);
    }

    internal static string Normalize(string? value) => string.Concat((value ?? string.Empty)
        .Where(ch => !char.IsWhiteSpace(ch) && ch != '-' && ch != '_')).ToUpperInvariant();

    private static bool IsReliable(string value) => value.Length >= 4
        && !value.All(ch => ch == value[0])
        && !value.StartsWith("NOSN", StringComparison.Ordinal)
        && value is not ("UNKNOWN" or "N/A" or "NONE" or "NOTAVAILABLE" or "TOBEFILLED"
            or "NOTSPECIFIED" or "SERIALNUMBER" or "1234567890" or "12345678901234567890"
            or "0123456789ABCDEF" or "DEADBEEF" or "NODEVICE" or "GENERIC" or "DEFAULT"
            or "USBDISK" or "USBMASSSTORAGE" or "MASSSTORAGE" or "STORAGEDEVICE"
            or "SCSIDISK" or "ATADISK" or "GENERICSTORAGE" or "000000000000");
}
