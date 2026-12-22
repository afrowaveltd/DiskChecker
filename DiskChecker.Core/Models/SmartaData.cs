using System.Collections.Generic;

namespace DiskChecker.Core.Models
{
    /// <summary>
    /// Complete SMART data for a drive. Supports ATA/SATA, NVMe, and SCSI/SAS drives.
    /// </summary>
    public class SmartaData
    {
        // Drive identification
        public string? ModelFamily { get; set; }
        public string DeviceModel { get; set; } = "";
        public string SerialNumber { get; set; } = "";
        public string FirmwareVersion { get; set; } = "";
        public string DeviceType { get; set; } = "Unknown";
        /// <summary>Reported spindle rotation rate in RPM; 0 indicates a solid-state device when smartctl reports it.</summary>
        public int? RotationRate { get; set; }
        
        // Drive capacity
        public long? TotalSize { get; set; }
        
        // SMART status

        /// <summary>
        /// False when smartctl explicitly reported that the device does not expose SMART
        /// (<c>smart_support.available == false</c>), e.g. USB flash drives or USB bridges
        /// without SMART passthrough. Such a device must not receive a quality grade.
        /// Defaults to <c>true</c> for unknown/legacy data to preserve previous behaviour.
        /// </summary>
        public bool IsSmartAvailable { get; set; } = true;

        /// <summary>True when the diagnostic payload is internally inconsistent. This is not proof of media failure.</summary>
        public bool IsDiagnosticInvalid { get; set; }

        /// <summary>Validation findings retained with the SMART snapshot.</summary>
        public List<string> DiagnosticIssues { get; set; } = new();

        public bool IsHealthy { get; set; }
        public bool SmartEnabled { get; set; }
        
        /// <summary>
        /// True when SMART overall-health check FAILED or critical attributes are below threshold.
        /// This means the drive is predicted to fail soon — backup immediately.
        /// </summary>
        public bool IsFailing { get; set; }
        
        /// <summary>
        /// Human-readable failure prediction summary (e.g. "Disk selže do 24 hodin").
        /// Empty if the drive is healthy.
        /// </summary>
        public string FailurePrediction { get; set; } = string.Empty;
        
        /// <summary>
        /// List of SMART attributes that are currently in FAILING_NOW or prefail state.
        /// </summary>
        public List<string> FailingAttributes { get; set; } = new();
        
        // Basic metrics (all drive types)
        public int? Temperature { get; set; }
        public int? PowerOnHours { get; set; }
        public int PowerCycleCount { get; set; }
        
        // ATA/SATA specific
        public int? ReallocatedSectorCount { get; set; }
        public int? PendingSectorCount { get; set; }
        public int? UncorrectableErrorCount { get; set; }
        public int? WearLevelingCount { get; set; }
        
        // NVMe specific
        public int? AvailableSpare { get; set; }
        public int? PercentageUsed { get; set; }
        public int? MediaErrors { get; set; }
        public int? UnsafeShutdowns { get; set; }
        
        // Raw attributes
        public List<SmartaAttributeItem> Attributes { get; set; } = new();
        public List<SmartaSelfTestEntry> SelfTests { get; set; } = new();
        
        // Current self-test status
        public bool SelfTestInProgress { get; set; }
        public int? SelfTestProgressPercent { get; set; }
        
        // Computed properties for display
        public string TemperatureDisplay => Temperature > 0 ? $"{Temperature}°C" : "N/A";
        public string PowerOnHoursDisplay => PowerOnHours > 0 ? $"{PowerOnHours:N0} h" : "N/A";
        public string PowerCycleCountDisplay => PowerCycleCount > 0 ? $"{PowerCycleCount:N0}" : "N/A";
        public string HealthStatus => IsDiagnosticInvalid ? "⚠️ Neplatná diagnostika" : IsHealthy ? "✅ Zdravý" : "⚠️ Pozor";
        
        public string TemperatureStatus
        {
            get
            {
                if (Temperature == null || Temperature == 0) return "N/A";
                if (Temperature < 35) return "❄️ Studený";
                if (Temperature < 50) return "✅ Normální";
                if (Temperature < 60) return "⚠️ Teplý";
                if (Temperature < 70) return "🔥 Horký";
                return "🔥🔥 Přehřívání!";
            }
        }
        
        public string LifetimeStatus
        {
            get
            {
                if (PowerOnHours == null || PowerOnHours == 0) return "N/A";
                var years = PowerOnHours.Value / (365.25 * 24);
                if (years < 1) return "Nový (< 1 rok)";
                if (years < 3) return "Mladý (1-3 roky)";
                if (years < 5) return "Středně starý (3-5 let)";
                return $"Starý ({years:F1} let)";
            }
        }

        // Metadata set by providers
        /// <summary>
        /// Timestamp (UTC) when this SmartaData was retrieved (or when cached data was recorded).
        /// </summary>
        public DateTime? RetrievedAtUtc { get; set; }

        /// <summary>
        /// Whether this SmartaData was served from provider cache.
        /// </summary>
        public bool IsFromCache { get; set; }
    }
}