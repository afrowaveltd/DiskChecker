using System.ComponentModel.DataAnnotations;

namespace DiskChecker.Core.Models;

/// <summary>
/// Core information about a disk/drive detected by the system.
/// </summary>
public class CoreDriveInfo
{
    /// <summary>
    /// Unique identifier for this drive instance.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    
    /// <summary>
    /// Drive path (e.g., /dev/sda, C:\, \\.\PhysicalDrive0).
    /// </summary>
    [MaxLength(500)]
    public string Path { get; set; } = string.Empty;
    
    /// <summary>
    /// Human-readable drive name (e.g., "Samsung SSD 850 EVO 250GB").
    /// </summary>
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;
    
    /// <summary>
    /// Total size of the drive in bytes.
    /// </summary>
    public long TotalSize { get; set; }
    
    /// <summary>
    /// Available free space in bytes (if applicable).
    /// </summary>
    public long FreeSpace { get; set; }
    
    /// <summary>
    /// File system type (e.g., "NTFS", "ext4", "FAT32").
    /// </summary>
    [MaxLength(50)]
    public string FileSystem { get; set; } = string.Empty;
    
    /// <summary>
    /// Drive interface type (e.g., "SATA", "NVMe", "USB").
    /// </summary>
    [MaxLength(50)]
    public string Interface { get; set; } = string.Empty;
    
    /// <summary>
    /// Serial number of the drive.
    /// </summary>
    [MaxLength(100)]
    public string? SerialNumber { get; set; }

    /// <summary>True when the selected serial was supplied by SMART rather than OS enumeration.</summary>
    public bool SerialNumberFromSmart { get; set; }

    /// <summary>
    /// OS/bus serial captured during enumeration, preserved when <see cref="SerialNumber"/>
    /// is enriched with the SMART media serial. Used to bind an open device handle to the
    /// confirmed target even when a USB bridge reports a different serial than SMART.
    /// </summary>
    [MaxLength(100)]
    public string? OsSerialNumber { get; set; }
    
    /// <summary>
    /// Manufacturer model name.
    /// </summary>
    [MaxLength(200)]
    public string? Model { get; set; }
    
    /// <summary>
    /// Firmware version string.
    /// </summary>
    [MaxLength(50)]
    public string? FirmwareVersion { get; set; }
    
    /// <summary>
    /// Whether this is a physical drive or a logical/partition.
    /// </summary>
    public bool IsPhysical { get; set; }
    
    /// <summary>
    /// Whether the drive is removable.
    /// </summary>
    public bool IsRemovable { get; set; }
    
    /// <summary>
    /// Whether the drive is ready for I/O operations.
    /// </summary>
    public bool IsReady { get; set; }
    
    /// <summary>
    /// Additional metadata about the drive.
    /// </summary>
    public Dictionary<string, object> Metadata { get; set; } = new();

    /// <summary>
    /// Logical volumes (partitions) that belong to this physical drive.
    /// Populated when logical drives are associated with physical devices.
    /// </summary>
    public List<CoreDriveInfo> Volumes { get; set; } = new();
    
    /// <summary>
    /// Media type of the disk (e.g., "Fixed hard disk media", "Removable").
    /// </summary>
    public string? MediaType { get; set; }
    
    /// <summary>
    /// Indicates whether the drive is detected as solid-state (SSD/NVMe).
    /// </summary>
    public bool? IsSolidState { get; set; }

    /// <summary>
    /// Indicates whether the drive is detected as rotational (HDD spindle based).
    /// </summary>
    public bool? IsRotational { get; set; }

    /// <summary>
    /// Bus/connection type for this disk.
    /// </summary>
    public CoreBusType BusType { get; set; } = CoreBusType.Unknown;

    /// <summary>
    /// Maximum theoretical transfer rate of the connection in Mbps.
    /// Examples: USB 2.0 = 480, SATA 3 = 6000, NVMe Gen3 x4 = 32000.
    /// Null if unknown.
    /// </summary>
    public int? ConnectionSpeedMbps { get; set; }

    /// <summary>
    /// Human-readable connection speed description (e.g., "USB 2.0 (480 Mbps)", "SATA 6 Gb/s").
    /// </summary>
    public string? ConnectionSpeedDescription { get; set; }
    
    /// <summary>
    /// Firmware revision string (alias for FirmwareVersion).
    /// </summary>
    public string? FirmwareRevision 
    { 
        get => FirmwareVersion; 
        set => FirmwareVersion = value; 
    }
    
    /// <summary>
    /// Whether this drive supports SMART monitoring.
    /// When false, all SMART queries should be skipped to avoid
    /// device contention (e.g., "device is busy" errors on Linux).
    /// Set during initial disk detection; persists for the lifetime
    /// of the drive info instance.
    /// </summary>
    public bool SupportsSmart { get; set; } = true;
    
    // Legacy compatibility properties
    public string? VolumeInfo { get; set; }
    public bool IsSystemDisk { get; set; }
}