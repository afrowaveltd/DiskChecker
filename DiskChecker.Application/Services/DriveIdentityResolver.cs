using System.Security.Cryptography;
using System.Text;
using System.Linq;
using DiskChecker.Core.Models;

namespace DiskChecker.Application.Services;

/// <summary>
/// Helper for building unique drive identity keys.
/// </summary>
public static class DriveIdentityResolver
{
    /// <summary>Prefix of a stable serial-based lock identifier.</summary>
    public const string SerialIdentifierPrefix = "SERIAL:";

    private const int MaxIdentityLength = 120;
    private static readonly string[] UnreliableSerialTokens =
    [
        "UNKNOWN",
        "N/A",
        "NONE",
        "NOTAVAILABLE",
        "TOBEFILLED",
        "NOTSPECIFIED",
        "SERIALNUMBER",
        "00000000",
        "0000000000000000",
        "00000000000000000000",
        "12345678901234567890",
        "0123456789ABCDEF",
        "FFFFFFFF",
        "DEADBEEF",
        "NODEVICE",
        "GENERIC",
        "DEFAULT"
    ];

    /// <summary>
    /// Builds an identity key from drive information.
    /// </summary>
    public static string BuildIdentityKey(string drivePath, string? serialNumber, string deviceModel, string? firmwareVersion)
    {
        var normalizedSerial = NormalizeSerial(serialNumber);

        if (IsReliableSerialNumber(normalizedSerial))
        {
            return LimitLength(normalizedSerial);
        }

        var fingerprint = string.Concat(
            NormalizeToken(drivePath), "|",
            NormalizeToken(deviceModel), "|",
            NormalizeToken(firmwareVersion));

        var hash = ComputeHashHex(fingerprint);
        return $"NOSN-{hash[..24]}";
    }

    internal static string BuildLegacyIdentityKey(string drivePath, string? serialNumber, string deviceModel, string? firmwareVersion)
    {
        // Use serial number as primary identifier if available
        var normalizedSerial = NormalizeSerial(serialNumber);
        if (IsReliableSerialNumber(normalizedSerial))
        {
            return $"{normalizedSerial}_{NormalizeToken(deviceModel)}_{NormalizeToken(firmwareVersion)}";
        }
        
        // Fall back to path-based identifier
        if (!string.IsNullOrWhiteSpace(deviceModel))
        {
            return $"{NormalizeToken(deviceModel)}_{NormalizeToken(drivePath).Replace("\\", "_").Replace("/", "_")}_{NormalizeToken(firmwareVersion)}";
        }
        
        // Final fallback to path only
        return NormalizeToken(drivePath);
    }

    public static string NormalizeSerial(string? serialNumber)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
        {
            return string.Empty;
        }

        var trimmed = serialNumber.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if (!char.IsWhiteSpace(ch) && ch != '-' && ch != '_')
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Builds the lock identifier for a drive: a reliable serial ("SERIAL:...") when
    /// available, otherwise the exact normalized device path. Never derives a number
    /// from arbitrary digits in a path.
    /// </summary>
    public static string BuildLockIdentifier(CoreDriveInfo drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        return BuildLockIdentifier(drive.Path, drive.SerialNumber);
    }

    /// <summary>Builds a lock identifier from a path and optional serial number.</summary>
    public static string BuildLockIdentifier(string? drivePath, string? serialNumber)
    {
        var normalizedSerial = NormalizeSerial(serialNumber);
        if (IsReliableSerialNumber(normalizedSerial))
        {
            return SerialIdentifierPrefix + normalizedSerial;
        }

        return drivePath?.Trim() ?? string.Empty;
    }

    /// <summary>
    /// Checks whether any stored lock identifier matches the drive by stable serial
    /// identity or by exact path (legacy locks).
    /// </summary>
    public static bool IsLockedByAny(IEnumerable<string>? lockedIdentifiers, CoreDriveInfo drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (lockedIdentifiers == null)
        {
            return false;
        }

        var lockIdentifier = BuildLockIdentifier(drive);
        return lockedIdentifiers.Any(stored =>
            IsSameDiskIdentifier(stored, lockIdentifier) ||
            IsSameDiskIdentifier(stored, drive.Path));
    }

    /// <summary>
    /// Compares two disk lock identifiers without digit-extraction heuristics.
    /// Serial identifiers match only normalized reliable serials; path identifiers
    /// match only the exact same path family (Windows device paths case-insensitively,
    /// Linux /dev paths ordinally). A serial identifier never matches a path identifier.
    /// </summary>
    public static bool IsSameDiskIdentifier(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return false;
        }

        var a = first.Trim();
        var b = second.Trim();
        var aIsSerial = a.StartsWith(SerialIdentifierPrefix, StringComparison.OrdinalIgnoreCase);
        var bIsSerial = b.StartsWith(SerialIdentifierPrefix, StringComparison.OrdinalIgnoreCase);
        if (aIsSerial || bIsSerial)
        {
            if (!aIsSerial || !bIsSerial)
            {
                return false;
            }

            var serialA = NormalizeSerial(a[SerialIdentifierPrefix.Length..]);
            var serialB = NormalizeSerial(b[SerialIdentifierPrefix.Length..]);
            if (!IsReliableSerialNumber(serialA) || !IsReliableSerialNumber(serialB))
            {
                return false;
            }

            return string.Equals(serialA, serialB, StringComparison.Ordinal);
        }

        var comparison = IsWindowsDevicePath(a) && IsWindowsDevicePath(b)
            ? StringComparison.OrdinalIgnoreCase
            : a.StartsWith("/dev/", StringComparison.Ordinal) || b.StartsWith("/dev/", StringComparison.Ordinal)
                ? StringComparison.Ordinal
                : OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return string.Equals(a, b, comparison);
    }

    private static bool IsWindowsDevicePath(string value) =>
        value.StartsWith(@"\\.\", StringComparison.Ordinal);

    public static bool IsReliableSerialNumber(string? serialNumber)
    {
        var normalized = NormalizeSerial(serialNumber);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        if (normalized.StartsWith("NOSN", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (normalized.Length < 4)
        {
            return false;
        }

        if (UnreliableSerialTokens.Any(t => string.Equals(normalized, t, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Reject obvious placeholders like 00000000 or XXXXXXXX.
        if (normalized.All(ch => ch == normalized[0]))
        {
            return false;
        }

        return true;
    }

    private static string NormalizeToken(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
    }

    private static string LimitLength(string value)
    {
        if (value.Length <= MaxIdentityLength)
        {
            return value;
        }

        var hash = ComputeHashHex(value)[..16];
        var prefixLength = MaxIdentityLength - (hash.Length + 1);
        return $"{value[..prefixLength]}-{hash}";
    }

    private static string ComputeHashHex(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash);
    }
}
