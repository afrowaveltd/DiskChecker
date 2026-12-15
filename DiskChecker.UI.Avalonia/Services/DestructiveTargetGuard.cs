using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.UI.Avalonia.Services;

/// <summary>A snapshot of the physical target selected before a destructive operation.</summary>
public sealed record DestructiveTargetIdentity(string Path, long Capacity, string Serial, bool WasSystemDisk, bool WasPhysical, bool SerialFromSmart = false, string? OsSerial = null, bool UseEliminationIdentity = false)
{
    public static DestructiveTargetIdentity Capture(CoreDriveInfo drive)
    {
        var osSerialSource = !string.IsNullOrWhiteSpace(drive.OsSerialNumber)
            ? drive.OsSerialNumber
            : drive.SerialNumberFromSmart ? null : drive.SerialNumber;
        var osSerial = DriveIdentityResolver.NormalizeSerial(osSerialSource);
        var serial = DriveIdentityResolver.NormalizeSerial(drive.SerialNumber);
        if (!DriveIdentityResolver.IsReliableSerialNumber(drive.SerialNumber) &&
            !DriveIdentityResolver.IsReliableSerialNumber(osSerialSource))
        {
            return new(drive.Path, drive.TotalSize, serial,
                drive.IsSystemDisk, drive.IsPhysical, false, null, UseEliminationIdentity: true);
        }

        return new(drive.Path, drive.TotalSize, serial,
            drive.IsSystemDisk, drive.IsPhysical, drive.SerialNumberFromSmart,
            osSerial.Length > 0 ? osSerial : null);
    }
}

/// <summary>
/// Re-enumerates devices without using the UI cache before destructive I/O.
/// This is a phase-boundary check; it does not bind an OS handle to an identity.
/// </summary>
public sealed class DestructiveTargetGuard(IDiskDetectionService detection, ISettingsService settings, ISmartaProvider? smartProvider = null)
{
    private readonly PhysicalTargetGuard _shared = new(detection, settings, smartProvider);

    public Task VerifyAsync(DestructiveTargetIdentity expected, string requestedPath, CancellationToken ct)
        => _shared.VerifyAsync(new PhysicalTargetIdentity(expected.Path, expected.Capacity, expected.Serial,
            expected.WasSystemDisk, expected.WasPhysical, expected.SerialFromSmart, expected.OsSerial,
            expected.UseEliminationIdentity), requestedPath, ct);
}
