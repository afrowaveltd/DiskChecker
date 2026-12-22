namespace DiskChecker.TUI.Services;

/// <summary>Maps a terminal surface run report into the shared persisted surface result.</summary>
public static class TuiSurfaceResultMapper
{
    public static SurfaceTestResult Create(CoreDriveInfo disk, SmartaData? smart, TuiSurfaceTestReport report)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(report);

        return new SurfaceTestResult
        {
            StartedAtUtc = DateTime.UtcNow - report.Duration,
            CompletedAtUtc = DateTime.UtcNow,
            DriveModel = disk.Name,
            DriveSerialNumber = disk.SerialNumber,
            DriveTotalBytes = disk.TotalSize,
            DriveInterface = TuiFormats.BusTypeDisplay(disk),
            Operation = report.Operation == TuiSurfaceOperation.WriteVerify
                ? SurfaceTestOperation.WritePattern
                : SurfaceTestOperation.ReadOnly,
            FullDiskRead = report.Operation == TuiSurfaceOperation.ReadScan
                && report.TotalBytes == disk.TotalSize && report.Completed,
            Technology = smart?.DeviceType?.Contains("nvme", StringComparison.OrdinalIgnoreCase) == true
                ? DriveTechnology.Nvme
                : smart?.DeviceType?.Contains("ssd", StringComparison.OrdinalIgnoreCase) == true
                    ? DriveTechnology.Ssd
                    : DriveTechnology.Unknown,
            TotalBytesTested = report.ProcessedBytes,
            AverageSpeedMbps = report.AverageSpeedMbps,
            PeakSpeedMbps = report.MaxSpeedMbps,
            MinSpeedMbps = report.MinSpeedMbps,
            ErrorCount = report.ErrorCount,
            CurrentTemperatureCelsius = smart?.Temperature,
            PowerOnHours = smart?.PowerOnHours,
            ReallocatedSectors = smart?.ReallocatedSectorCount,
            Samples = report.Samples,
            FailureKind = report.FailureKind,
            FailureSide = report.FailureSide,
            FailureCode = report.FailureCode,
            FailureAdviceKey = report.FailureAdviceKey,
            Notes = report.FailureMessage,
        };
    }
}
