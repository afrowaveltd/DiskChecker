using System.Collections.Generic;
using System.Linq;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>
/// Calculates quality rating based on SMART data with media-specific weighting.
/// </summary>
public class QualityCalculator : IQualityCalculator
{
    // Product policy, not a guaranteed safe sector count.
    public const int ReallocationWarningLimit = 10;

    private readonly ILocaleProvider? _locale;

    /// <summary>Creates the calculator; an optional locale provider localizes explanatory warnings.</summary>
    public QualityCalculator(ILocaleProvider? locale = null)
    {
        _locale = locale;
    }

    private const string HistoricalThermalFailureExplanation =
        "SMART zaznamenal v minulosti překročení povoleného teplotního limitu. " +
        "Tato událost je historická a zůstává zaznamenána. " +
        "Aktuální měření a kompletní fyzické testy však neprokázaly chybu média ani aktuální kritický stav disku. " +
        "Hodnocení bylo proto sníženo kvůli historii tepelného namáhání, nikoli klasifikováno jako aktuální selhání.";

    private string GetHistoricalThermalFailureExplanation() =>
        _locale?.GetString("Quality.Warning.HistoricalThermalFailure",
            HistoricalThermalFailureExplanation) ?? HistoricalThermalFailureExplanation;

    private enum MediaCategory
    {
        Hdd,
        SataSsd,
        Nvme
    }

    public QualityRating? CalculateQuality(SmartaData? smartaData)
    {
        // SMART data unavailable — this is NOT a fault of the disk, but it also means
        // the disk cannot be graded. Many USB adapters / RAID controllers don't pass
        // SMART through. Returning null keeps the grade empty (N/A); inventing an "A"
        // here would claim an excellent condition based on no evidence at all.
        if (smartaData == null)
        {
            return null;
        }

        // Devices that explicitly report "SMART not available" have no usable data.
        if (!smartaData.IsSmartAvailable)
        {
            return null;
        }

        var category = GetMediaCategory(smartaData);
        var warnings = new List<string>();
        var score = 100.0;

        ApplyAgePenalty(smartaData, category, warnings, ref score);
        ApplyPowerCyclePenalty(smartaData, category, warnings, ref score);
        ApplyTemperaturePenalty(smartaData, category, warnings, ref score);
        ApplyMagneticMediaPenalty(smartaData, category, warnings, ref score);
        ApplyFlashWearPenalty(smartaData, category, warnings, ref score);

        if (!smartaData.IsHealthy)
        {
            score -= category == MediaCategory.Hdd ? 18 : 14;
            warnings.Add("Drive self-reported SMART health issue");
        }

        score = Math.Clamp(score, 0, 100);

        if (HasCriticalSmartFailure(smartaData))
        {
            score = Math.Min(score, 34);
            warnings.Add(smartaData.IsDiagnosticInvalid
                ? "SMART diagnostic data is inconsistent; drive health cannot be determined"
                : "Critical SMART failure detected");
            return new QualityRating(QualityGrade.F, score) { Warnings = warnings };
        }

        if (IsHistoricalTemperatureOnlyFailure(smartaData))
        {
            score = Math.Clamp(score - 15, 0, 100);
            warnings.Add(GetHistoricalThermalFailureExplanation());
        }

        var grade = score switch
        {
            >= 94 => QualityGrade.A,
            >= 86 => QualityGrade.B,
            >= 76 => QualityGrade.C,
            >= 64 => QualityGrade.D,
            >= 50 => QualityGrade.E,
            _ => QualityGrade.F
        };

        var ceilingReasons = new List<string>();
        grade = ApplyGradeCeilings(smartaData, category, grade, ceilingReasons);
        return new QualityRating(grade, score)
        {
            Warnings = warnings,
            GradeCeilingReasons = ceilingReasons
        };
    }

    private string Localize(string key, string fallback, params object[] args)
    {
        var template = _locale?.GetString(key, fallback) ?? fallback;
        return args.Length == 0
            ? template
            : string.Format(System.Globalization.CultureInfo.InvariantCulture, template, args);
    }

    private static MediaCategory GetMediaCategory(SmartaData smartaData)
    {
        if (!string.IsNullOrWhiteSpace(smartaData.DeviceType))
        {
            var declared = smartaData.DeviceType;
            if (declared.Contains("nvme", StringComparison.OrdinalIgnoreCase))
                return MediaCategory.Nvme;
            if (declared.Contains("ssd", StringComparison.OrdinalIgnoreCase) ||
                declared.Contains("solid", StringComparison.OrdinalIgnoreCase))
                return MediaCategory.SataSsd;
            if (declared.Contains("hdd", StringComparison.OrdinalIgnoreCase) ||
                declared.Contains("rotational", StringComparison.OrdinalIgnoreCase))
                return MediaCategory.Hdd;
        }

        // smartctl reports rotation_rate=0 for solid-state media and >0 for spinning disks.
        if (smartaData.RotationRate is > 0)
            return MediaCategory.Hdd;
        if (smartaData.RotationRate == 0)
            return MediaCategory.SataSsd;

        var names = smartaData.Attributes?
            .Select(attribute => attribute.Name ?? string.Empty)
            .ToArray() ?? Array.Empty<string>();

        // Rotational evidence wins over vendor wear-looking attributes on HDDs.
        if (HasAttribute(names, "Spin_Up_Time") ||
            HasAttribute(names, "Head_Flying_Hours") ||
            HasAttribute(names, "Seek_Error_Rate") ||
            HasAttribute(names, "Rotation_Rate"))
        {
            return MediaCategory.Hdd;
        }

        if (smartaData.AvailableSpare.HasValue ||
            smartaData.PercentageUsed.HasValue ||
            smartaData.WearLevelingCount.HasValue ||
            HasAttribute(names, "Media_Wearout_Indicator") ||
            HasAttribute(names, "SSD_Life_Left") ||
            HasAttribute(names, "Available_Reservd_Space") ||
            HasAttribute(names, "Endurance_Remaining") ||
            HasAttribute(names, "Total_LBAs_Written") ||
            HasAttribute(names, "NAND_Writes_1GiB") ||
            HasAttribute(names, "Host_Writes_32MiB") ||
            HasAttribute(names, "Host_Reads_32MiB") ||
            HasAttribute(names, "Percent_Lifetime_Remain"))
        {
            return MediaCategory.SataSsd;
        }

        return MediaCategory.Hdd;
    }

    private static bool HasAttribute(IReadOnlyList<string> names, string name) =>
        names.Any(candidate => string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase));

    private static void ApplyAgePenalty(SmartaData smartaData, MediaCategory category, List<string> warnings, ref double score)
    {
        if (smartaData.PowerOnHours is not > 0)
        {
            return;
        }

        var hours = smartaData.PowerOnHours.Value;
        var penalty = category switch
        {
            MediaCategory.Hdd => hours switch
            {
                <= 8_000 => 0,
                <= 15_000 => 5,
                <= 25_000 => 11,
                <= 35_000 => 19,
                <= 45_000 => 29,
                _ => 39
            },
            MediaCategory.SataSsd => hours switch
            {
                <= 10_000 => 0,
                <= 20_000 => 3,
                <= 30_000 => 8,
                <= 45_000 => 15,
                <= 60_000 => 24,
                _ => 34
            },
            _ => hours switch
            {
                <= 12_000 => 0,
                <= 25_000 => 2,
                <= 40_000 => 6,
                <= 55_000 => 12,
                <= 70_000 => 20,
                _ => 28
            }
        };

        score -= penalty;
        if (penalty > 0)
        {
            warnings.Add($"Power-on time: {hours:N0} h");
        }
    }

    private static void ApplyPowerCyclePenalty(SmartaData smartaData, MediaCategory category, List<string> warnings, ref double score)
    {
        if (smartaData.PowerCycleCount <= 0)
        {
            return;
        }

        var cycles = smartaData.PowerCycleCount;
        var penalty = category switch
        {
            MediaCategory.Hdd => cycles switch
            {
                <= 2_000 => 0,
                <= 5_000 => 2,
                <= 10_000 => 5,
                <= 20_000 => 9,
                _ => 13
            },
            MediaCategory.SataSsd => cycles switch
            {
                <= 3_000 => 0,
                <= 8_000 => 1,
                <= 15_000 => 4,
                <= 25_000 => 7,
                _ => 11
            },
            _ => cycles switch
            {
                <= 5_000 => 0,
                <= 10_000 => 1,
                <= 20_000 => 3,
                <= 40_000 => 6,
                _ => 10
            }
        };

        score -= penalty;
        if (penalty > 0)
        {
            warnings.Add($"Power cycles: {cycles:N0}");
        }
    }

    private static void ApplyTemperaturePenalty(SmartaData smartaData, MediaCategory category, List<string> warnings, ref double score)
    {
        if (smartaData.Temperature is not > 0)
        {
            return;
        }

        var temp = smartaData.Temperature.Value;
        double penalty = category switch
        {
            MediaCategory.Hdd => temp switch
            {
                <= 42 => 0,
                <= 50 => (temp - 42) * 0.6,
                <= 55 => 5 + ((temp - 50) * 1.2),
                <= 60 => 11 + ((temp - 55) * 1.8),
                _ => 20 + ((temp - 60) * 2.2)
            },
            MediaCategory.SataSsd => temp switch
            {
                <= 45 => 0,
                <= 50 => (temp - 45) * 0.8,
                <= 55 => 4 + ((temp - 50) * 1.4),
                <= 60 => 11 + ((temp - 55) * 2.0),
                _ => 21 + ((temp - 60) * 2.4)
            },
            _ => temp switch
            {
                <= 50 => 0,
                <= 60 => (temp - 50) * 0.9,
                <= 70 => 9 + ((temp - 60) * 1.6),
                _ => 25 + ((temp - 70) * 2.0)
            }
        };

        // Current temperature is important, but do not let one historical/high reading alone
        // turn an otherwise usable disk into an "imminent failure" result.
        penalty = Math.Min(24, penalty);
        score -= penalty;
        if (penalty > 0)
        {
            warnings.Add($"Temperature: {temp}°C");
        }
    }

    private static void ApplyMagneticMediaPenalty(SmartaData smartaData, MediaCategory category, List<string> warnings, ref double score)
    {
        if (smartaData.ReallocatedSectorCount is > 0)
        {
            var value = smartaData.ReallocatedSectorCount.Value;
            var penalty = value switch
            {
                < ReallocationWarningLimit => category == MediaCategory.Hdd ? value : Math.Min(value, 8),
                <= 19 => category == MediaCategory.Hdd ? 18 : 14,
                <= 99 => category == MediaCategory.Hdd ? 30 : 24,
                _ => 40
            };
            score -= penalty;
            warnings.Add($"Reallocated sectors: {value}");
        }

        if (smartaData.PendingSectorCount is > 0)
        {
            var value = smartaData.PendingSectorCount.Value;
            var penalty = value switch
            {
                <= 2 => 20,
                <= 10 => 32,
                _ => 42
            };
            score -= penalty;
            warnings.Add($"Pending sectors: {value}");
        }

        if (smartaData.UncorrectableErrorCount is > 0)
        {
            var value = smartaData.UncorrectableErrorCount.Value;
            var penalty = value switch
            {
                <= 2 => 16,
                <= 10 => 26,
                _ => 38
            };
            score -= penalty;
            warnings.Add($"Uncorrectable errors: {value}");
        }
    }

    private static void ApplyFlashWearPenalty(SmartaData smartaData, MediaCategory category, List<string> warnings, ref double score)
    {
        if (category == MediaCategory.Hdd)
        {
            return;
        }

        if (smartaData.WearLevelingCount is > 0 and < 95)
        {
            var wearLevel = smartaData.WearLevelingCount.Value;
            var penalty = wearLevel switch
            {
                >= 80 => 2,
                >= 60 => 7,
                >= 40 => 14,
                >= 20 => 24,
                _ => 34
            };
            score -= penalty;
            warnings.Add($"SSD health / wear indicator: {wearLevel}%");
        }

        if (smartaData.PercentageUsed is > 0)
        {
            var used = smartaData.PercentageUsed.Value;
            var penalty = used switch
            {
                <= 10 => 0,
                <= 20 => 2,
                <= 40 => 7,
                <= 60 => 14,
                <= 80 => 22,
                <= 90 => 30,
                _ => 38
            };
            score -= penalty;
            if (penalty > 0)
            {
                warnings.Add($"SSD/NVMe life used: {used}%");
            }
        }

        if (smartaData.AvailableSpare is < 100)
        {
            var spare = smartaData.AvailableSpare.Value;
            var penalty = spare switch
            {
                >= 98 => 0,
                >= 95 => 2,
                >= 90 => 6,
                >= 85 => 12,
                >= 80 => 20,
                >= 70 => 30,
                _ => 40
            };
            score -= penalty;
            if (penalty > 0)
            {
                warnings.Add($"Available spare: {spare}%");
            }
        }

        if (smartaData.MediaErrors is > 0)
        {
            var errors = smartaData.MediaErrors.Value;
            var penalty = errors switch
            {
                <= 2 => 12,
                <= 10 => 22,
                _ => 36
            };
            score -= penalty;
            warnings.Add($"Media errors: {errors}");
        }

        if (smartaData.UnsafeShutdowns is > 0)
        {
            var value = smartaData.UnsafeShutdowns.Value;
            var penalty = value switch
            {
                <= 100 => 0,
                <= 500 => 2,
                <= 2_000 => 5,
                _ => 9
            };
            score -= penalty;
            if (penalty > 0)
            {
                warnings.Add($"Unsafe shutdowns: {value}");
            }
        }
    }

    private QualityGrade ApplyGradeCeilings(
        SmartaData smartaData,
        MediaCategory category,
        QualityGrade grade,
        List<string> reasons)
    {
        QualityGrade Cap(QualityGrade max, string reason)
        {
            var capped = MaxGrade(grade, max);
            if (capped > grade)
                reasons.Add(reason);
            return capped;
        }

        if (!smartaData.IsHealthy)
        {
            grade = Cap(QualityGrade.E, Localize(
                "Quality.Ceiling.SmartUnhealthy",
                "SMART overall health reports a problem (grade capped at E)."));
        }

        if (smartaData.PendingSectorCount is > 0 || smartaData.UncorrectableErrorCount is > 0 || smartaData.MediaErrors is > 0)
        {
            grade = Cap(QualityGrade.E, Localize(
                "Quality.Ceiling.PendingOrMediaErrors",
                "Pending reallocated sectors, uncorrectable errors or media errors were reported (grade capped at E)."));
        }

        if (category == MediaCategory.Hdd)
        {
            if (smartaData.ReallocatedSectorCount is >= ReallocationWarningLimit)
            {
                grade = Cap(QualityGrade.E, Localize(
                    "Quality.Ceiling.HddReallocated",
                    "Reallocated sector count reached {0} (grade capped at E).",
                    smartaData.ReallocatedSectorCount.Value));
            }
            if (smartaData.PowerOnHours is > 45_000)
            {
                grade = Cap(QualityGrade.D, Localize(
                    "Quality.Ceiling.HddAge",
                    "Power-on hours {0} exceed 45,000 (grade capped at D).",
                    smartaData.PowerOnHours.Value));
            }
        }
        else
        {
            var used = smartaData.PercentageUsed.HasValue
                ? smartaData.PercentageUsed.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "N/A";
            var spare = smartaData.AvailableSpare.HasValue
                ? smartaData.AvailableSpare.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "N/A";
            string WearReason(string cap) => Localize(
                "Quality.Ceiling.SsdWear",
                "SSD wear {0} % / available spare {1} % (grade capped at {2}).",
                used, spare, cap);

            if (smartaData.PercentageUsed is > 50 || smartaData.AvailableSpare is < 90)
            {
                grade = Cap(QualityGrade.C, WearReason("C"));
            }
            if (smartaData.PercentageUsed is > 70 || smartaData.AvailableSpare is < 85)
            {
                grade = Cap(QualityGrade.D, WearReason("D"));
            }
            if (smartaData.PercentageUsed is > 85 || smartaData.AvailableSpare is < 80)
            {
                grade = Cap(QualityGrade.E, WearReason("E"));
            }
        }

        return grade;
    }

    private static bool HasCriticalSmartFailure(SmartaData smartaData)
    {
        if (IsHistoricalTemperatureOnlyFailure(smartaData))
        {
            return false;
        }

        return smartaData.IsFailing ||
               smartaData.Attributes.Any(a => !a.IsOk && !string.IsNullOrWhiteSpace(a.WhenFailed)) ||
               smartaData.PendingSectorCount is > 0 ||
               smartaData.UncorrectableErrorCount is > 0 ||
               smartaData.MediaErrors is > 0 ||
               smartaData.ReallocatedSectorCount is > 50 ||
               smartaData.PercentageUsed is >= 100 ||
               smartaData.AvailableSpare is <= 1;
    }

    /// <summary>
    /// Returns true only when the sole SMART failure is a historical temperature
    /// threshold crossing (e.g. Airflow_Temperature_Cel / attribute 190 with
    /// WHEN_FAILED = In_the_past) and there are no active critical media or
    /// mechanical indicators. This is intentionally narrow: historical failures of
    /// other critical attributes are NOT exempted.
    /// </summary>
    public static bool IsHistoricalTemperatureOnlyFailure(SmartaData smartaData)
    {
        if (!smartaData.IsHealthy)
        {
            return false;
        }

        // Active critical indicators always take priority over the exemption.
        if (smartaData.PendingSectorCount is > 0 ||
            smartaData.UncorrectableErrorCount is > 0 ||
            smartaData.MediaErrors is > 0 ||
            smartaData.ReallocatedSectorCount is > 50 ||
            smartaData.PercentageUsed is >= 100 ||
            smartaData.AvailableSpare is <= 1)
        {
            return false;
        }

        var failingAttributes = smartaData.Attributes
            .Where(a => !a.IsOk && !string.IsNullOrWhiteSpace(a.WhenFailed))
            .ToList();

        if (failingAttributes.Count == 0)
        {
            return false;
        }

        // Every failing attribute must be a temperature attribute that failed only
        // in the past and is not currently below threshold.
        foreach (var attr in failingAttributes)
        {
            if (!IsTemperatureAttribute(attr.Id))
            {
                return false;
            }

            if (!attr.WhenFailed.Contains("In_the_past", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Currently still below threshold -> treat as active, not historical.
            if (attr.Threshold > 0 && attr.Value < attr.Threshold)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsTemperatureAttribute(int attributeId)
    {
        // 190 = Airflow_Temperature_Cel, 194 = Temperature_Celsius.
        return attributeId is 190 or 194;
    }

    private static QualityGrade MaxGrade(QualityGrade current, QualityGrade minimum)
    {
        return (QualityGrade)Math.Max((int)current, (int)minimum);
    }
}
