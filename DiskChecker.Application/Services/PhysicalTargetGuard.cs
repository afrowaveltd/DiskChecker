using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.Application.Services;

/// <summary>A snapshot of the physical target selected before a destructive operation.</summary>
public sealed record PhysicalTargetIdentity(string Path, long Capacity, string Serial, bool WasSystemDisk, bool WasPhysical, bool SerialFromSmart = false, string? OsSerial = null)
{
    public static PhysicalTargetIdentity Capture(CoreDriveInfo drive)
    {
        var osSerialSource = !string.IsNullOrWhiteSpace(drive.OsSerialNumber)
            ? drive.OsSerialNumber
            : drive.SerialNumberFromSmart ? null : drive.SerialNumber;
        var osSerial = DriveIdentityResolver.NormalizeSerial(osSerialSource);
        return new(drive.Path, drive.TotalSize, DriveIdentityResolver.NormalizeSerial(drive.SerialNumber),
            drive.IsSystemDisk, drive.IsPhysical, drive.SerialNumberFromSmart,
            osSerial.Length > 0 ? osSerial : null);
    }
}

/// <summary>
/// Re-enumerates devices without using the UI cache before destructive I/O.
/// This is a phase-boundary check; it does not bind an OS handle to an identity.
/// </summary>
public sealed class PhysicalTargetGuard(IDiskDetectionService detection, ISettingsService settings, ISmartaProvider? smartProvider = null)
{
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public async Task VerifyAsync(PhysicalTargetIdentity expected, string requestedPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (expected.WasSystemDisk || !expected.WasPhysical || expected.Capacity <= 0 ||
            string.IsNullOrWhiteSpace(expected.Path) ||
            !string.Equals(expected.Path, requestedPath, PathComparison))
            throw new InvalidOperationException("Destructive operation refused: invalid or protected original target.");

        if (!DriveIdentityResolver.IsReliableSerialNumber(expected.Serial))
            throw new InvalidOperationException("Destructive operation refused: the original disk has no reliable serial number.");

        var locked = await settings.GetLockedDisksAsync();
        var expectedLockIdentifiers = new List<string> { expected.Path };
        if (DriveIdentityResolver.IsReliableSerialNumber(expected.Serial))
        {
            expectedLockIdentifiers.Add(
                DriveIdentityResolver.SerialIdentifierPrefix + DriveIdentityResolver.NormalizeSerial(expected.Serial));
        }
        if (locked.Any(identifier => expectedLockIdentifiers.Any(
                candidate => DriveIdentityResolver.IsSameDiskIdentifier(identifier, candidate))))
            throw new InvalidOperationException("Destructive operation refused: the selected disk is locked.");

        var live = await detection.GetDriveAsync(requestedPath, ct);
        ct.ThrowIfCancellationRequested();
        if (live == null || !live.IsPhysical || !live.IsReady || live.IsSystemDisk ||
            !string.Equals(live.Path, expected.Path, PathComparison))
            throw new InvalidOperationException("Destructive operation refused: the disk is absent, unavailable or protected.");

        if (live.TotalSize != expected.Capacity)
            throw new InvalidOperationException($"Destructive operation refused: OS-reported capacity changed (expected {expected.Capacity} bytes, current {live.TotalSize} bytes).");

        // An ATA serial from smartctl may differ from a USB bridge/WMI serial.
        // Verify using the original source, never accept a cached SMART identity,
        // and never fall back to a different identity if the selected source fails.
        string? currentSerial = live.SerialNumber;
        if (expected.SerialFromSmart)
        {
            var fresh = smartProvider == null ? null :
                await smartProvider.GetFreshSmartaDataAsync(requestedPath, ct);
            ct.ThrowIfCancellationRequested();
            if (fresh == null || fresh.IsFromCache)
                throw new InvalidOperationException("Destructive operation refused: fresh SMART identity is unavailable.");
            currentSerial = fresh.SerialNumber;
        }

        var source = expected.SerialFromSmart ? "SMART" : "OS";
        if (!DriveIdentityResolver.IsReliableSerialNumber(currentSerial))
            throw new InvalidOperationException($"Destructive operation refused: {source} serial number cannot be verified.");
        if (!string.Equals(DriveIdentityResolver.NormalizeSerial(currentSerial), expected.Serial, StringComparison.Ordinal))
            throw new InvalidOperationException($"Destructive operation refused: {source} serial number changed.");
    }
}
