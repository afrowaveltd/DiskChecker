using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Finds the persisted disk card for a detected drive. Serial numbers are the identity; a
/// device path is a transient OS slot, so it may only be reused when the model and capacity
/// still match and the stored card itself has no reliable serial number.
/// </summary>
internal static class TuiDiskCardLookup
{
    public static async Task<DiskCard?> FindAsync(
        IDiskCardRepository repository, CoreDriveInfo drive, SmartaData? smart)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(drive);

        string serial = DriveIdentityResolver.IsReliableSerialNumber(smart?.SerialNumber)
            ? smart!.SerialNumber
            : drive.SerialNumber ?? string.Empty;
        string model = !string.IsNullOrWhiteSpace(smart?.DeviceModel) ? smart!.DeviceModel : drive.Name ?? "Unknown";
        string firmware = !string.IsNullOrWhiteSpace(smart?.FirmwareVersion) ? smart!.FirmwareVersion : drive.FirmwareVersion ?? string.Empty;

        string identityKey = DriveIdentityResolver.BuildIdentityKey(drive.Path, serial, model, firmware);
        DiskCard? bySerial = await repository.GetBySerialNumberAsync(identityKey).ConfigureAwait(false);
        if (bySerial is not null)
        {
            return bySerial;
        }

        if (DriveIdentityResolver.IsReliableSerialNumber(serial))
        {
            return null;
        }

        DiskCard? byPath = await repository.GetByDevicePathAsync(drive.Path).ConfigureAwait(false);
        if (byPath is null)
        {
            return null;
        }

        bool sameModel = string.Equals(
            NormalizeToken(byPath.ModelName),
            NormalizeToken(model),
            StringComparison.Ordinal);
        bool sameCapacity = byPath.Capacity <= 0
            || drive.TotalSize <= 0
            || Math.Abs(byPath.Capacity - drive.TotalSize) < 32L * 1024L * 1024L;
        bool pathFallbackAllowed = sameModel && sameCapacity && !DriveIdentityResolver.IsReliableSerialNumber(byPath.SerialNumber);
        return pathFallbackAllowed ? byPath : null;
    }

    private static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();
}
