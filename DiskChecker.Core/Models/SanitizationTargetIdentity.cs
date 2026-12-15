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
    bool SerialFromSmart = false)
{
    public static SanitizationTargetIdentity? FromDrive(CoreDriveInfo? drive)
    {
        if (drive == null || string.IsNullOrWhiteSpace(drive.Path) || drive.TotalSize <= 0)
        {
            return null;
        }

        var serial = NormalizeSerial(drive.SerialNumber);
        return serial.Length == 0
            ? null
            : new SanitizationTargetIdentity(drive.Path, drive.TotalSize, serial, drive.SerialNumberFromSmart);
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
