using System;
using System.Collections.Generic;
using System.Linq;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>
/// Fail-closed identity rules for disks that cannot present any reliable serial number.
/// Such a target is accepted only when it is the single unidentified physical disk in a
/// freshly enumerated system of at least <see cref="MinimumPhysicalDisks"/> disks and every
/// other disk has a unique reliable serial. Any ambiguity or change refuses the operation.
/// </summary>
public static class UnidentifiedTargetElimination
{
    public const int MinimumPhysicalDisks = 2;

    public static string? Validate(
        string targetPath,
        long targetCapacity,
        string? expectedRawSerial,
        IReadOnlyList<CoreDriveInfo>? drives)
    {
        var all = drives ?? Array.Empty<CoreDriveInfo>();
        var physical = all.Where(d => d.IsPhysical).ToList();
        if (physical.Count < MinimumPhysicalDisks)
        {
            return $"Vylučovací identifikace cíle vyžaduje alespoň {MinimumPhysicalDisks} fyzické disky " +
                   $"(nalezeno {physical.Count}); operace odmítnuta.";
        }

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var matching = physical.Where(d =>
            string.Equals(d.Path, targetPath, pathComparison)).ToList();
        if (matching.Count != 1)
        {
            return "Cílový disk nebyl v čerstvém výčtu jednoznačně nalezen; vylučovací identifikace odmítnuta.";
        }

        var target = matching[0];
        if (target.IsSystemDisk)
        {
            return "Vylučovací identifikace odmítnuta: cílový disk je systémový.";
        }

        if (targetCapacity <= 0 || target.TotalSize != targetCapacity)
        {
            return $"Vylučovací identifikace odmítnuta: kapacita cíle se změnila " +
                   $"(očekáváno {targetCapacity} B, aktuálně {target.TotalSize} B).";
        }

        var targetSerialSource = !string.IsNullOrWhiteSpace(target.SerialNumber)
            ? target.SerialNumber
            : target.OsSerialNumber;
        if (SanitizationTargetIdentity.IsReliableSerial(target.SerialNumber) ||
            SanitizationTargetIdentity.IsReliableSerial(target.OsSerialNumber))
        {
            return "Vylučovací identifikace odmítnuta: cílový disk mezitím poskytl spolehlivé sériové číslo; " +
                   "identita cíle se změnila.";
        }

        var expectedNormalized = SanitizationTargetIdentity.NormalizeSerial(expectedRawSerial);
        var actualNormalized = SanitizationTargetIdentity.NormalizeSerial(targetSerialSource);
        if (expectedNormalized.Length > 0 && expectedNormalized != actualNormalized)
        {
            return "Vylučovací identifikace odmítnuta: nespolehlivé sériové číslo cíle se změnilo.";
        }

        var peerSerials = new HashSet<string>(StringComparer.Ordinal);
        foreach (var disk in physical.Where(d => !ReferenceEquals(d, target)))
        {
            var serialSource = !string.IsNullOrWhiteSpace(disk.OsSerialNumber)
                ? disk.OsSerialNumber
                : disk.SerialNumber;
            if (!SanitizationTargetIdentity.IsReliableSerial(serialSource))
            {
                return "Vylučovací identifikace odmítnuta: jiný fyzický disk nemá spolehlivé sériové číslo; " +
                       "cílový disk nelze jednoznačně určit.";
            }

            var normalized = SanitizationTargetIdentity.NormalizeSerial(serialSource);
            if (!peerSerials.Add(normalized))
            {
                return "Vylučovací identifikace odmítnuta: sériová čísla ostatních disků nejsou jedinečná.";
            }
        }

        return null;
    }
}
