namespace DiskChecker.Core.Models;

/// <summary>
/// Identity of the physical target the user explicitly confirmed before a destructive
/// operation. Sanitizers verify fresh OS/SMART evidence against this snapshot before
/// any write, partition or format; a missing snapshot is not treated as a match.
/// </summary>
public sealed record SanitizationTargetIdentity(
    string Path,
    long Capacity,
    string Serial,
    bool SerialFromSmart = false,
    string? OsSerial = null,
    bool UseEliminationIdentity = false)
{
    public static SanitizationTargetIdentity? FromDrive(CoreDriveInfo? drive)
    {
        if (drive == null || string.IsNullOrWhiteSpace(drive.Path) || drive.TotalSize <= 0)
        {
            return null;
        }

        var serial = NormalizeSerial(drive.SerialNumber);
        var osSerialSource = !string.IsNullOrWhiteSpace(drive.OsSerialNumber)
            ? drive.OsSerialNumber
            : drive.SerialNumberFromSmart ? null : drive.SerialNumber;
        var osSerial = NormalizeSerial(osSerialSource);
        if (!IsReliableSerial(drive.SerialNumber) && !IsReliableSerial(osSerialSource))
        {
            return new SanitizationTargetIdentity(
                drive.Path, drive.TotalSize, serial, SerialFromSmart: false, OsSerial: null,
                UseEliminationIdentity: true);
        }

        return new SanitizationTargetIdentity(
            drive.Path, drive.TotalSize, serial, drive.SerialNumberFromSmart,
            osSerial.Length > 0 ? osSerial : null);
    }

    /// <summary>True when the serial is present, non-placeholder and unique enough to identify a disk.</summary>
    public static bool IsReliableSerial(string? serialNumber)
    {
        var normalized = NormalizeSerial(serialNumber);
        if (normalized.Length < 4) return false;
        if (normalized.StartsWith("NOSN", StringComparison.OrdinalIgnoreCase)) return false;
        if (normalized.All(ch => ch == normalized[0])) return false;
        return normalized is not ("UNKNOWN" or "N/A" or "NONE" or "NOTAVAILABLE" or "TOBEFILLED"
            or "NOTSPECIFIED" or "SERIALNUMBER" or "00000000" or "0000000000000000"
            or "00000000000000000000" or "1234567890" or "12345678901234567890"
            or "0123456789ABCDEF" or "FFFFFFFF" or "DEADBEEF" or "NODEVICE" or "GENERIC"
            or "DEFAULT" or "USBDISK" or "USBMASSSTORAGE" or "MASSSTORAGE"
            or "STORAGEDEVICE" or "SCSIDISK" or "ATADISK" or "GENERICSTORAGE" or "000000000000");
    }

    public static string NormalizeSerial(string? serialNumber)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(serialNumber.Length);
        foreach (var ch in serialNumber.Trim())
        {
            if (!char.IsWhiteSpace(ch) && ch != '-' && ch != '_')
            {
                builder.Append(char.ToUpperInvariant(ch));
            }
        }

        return builder.ToString();
    }
}
