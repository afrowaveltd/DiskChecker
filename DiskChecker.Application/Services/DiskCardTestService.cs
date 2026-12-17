using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DiskChecker.Application.Services;

/// <summary>
/// An existing, completed SMART measurement proposed for explicit manual reuse
/// when another disk adapter cannot provide SMART. It is not live telemetry.
/// </summary>
public sealed record ReusableSmartSnapshot(
   int SourceSessionId,
   int SourceDiskCardId,
   DateTime MeasuredAtUtc,
   string SourceModel,
   string? SourceSerial,
   long CapacityBytes,
   SmartaData Data,
   bool ConflictingSerial);

/// <summary>
/// Service for saving test results to disk cards. Ensures all tests (SMART, surface, sanitization) are properly
/// recorded.
/// </summary>
public class DiskCardTestService
{
   private readonly DiskCheckerDbContext _dbContext;
   private readonly IQualityCalculator _qualityCalculator;
   private readonly ILogger<DiskCardTestService>? _logger;
   private readonly ICertificateGenerator _certificateGenerator;

   private const double SignificantSpeedDropRatio = 0.55d;
   private const double CriticalSpeedDropRatio = 0.75d;

   internal sealed class SurfaceScoreBreakdown
   {
      public double Score { get; init; }
      public string Grade { get; init; } = "F";
      public HealthAssessment Health { get; init; } = HealthAssessment.Critical;
      public List<string> Findings { get; init; } = new();
   }

   /// <summary>
   /// Minimal fields required to compute the disk's overall grade.
   /// Unlike TestSession entities, this cannot trigger EF Core owned
   /// collection auto-includes or cartesian joins over stored telemetry.
   /// </summary>
   internal sealed record CardGradeSnapshot(TestType TestType, double Score, string Grade);

   /// <summary>
   /// Safe query for the last ten grades. Kept separate so SQLite SQL shape
   /// can be regression-tested without allocating any historical sample data.
   /// </summary>
   internal static IQueryable<CardGradeSnapshot> RecentCardGrades(
       DiskCheckerDbContext context, int diskCardId)
   {
      ArgumentNullException.ThrowIfNull(context);
      return context.TestSessions
          .AsNoTracking()
          .Where(t => t.DiskCardId == diskCardId)
          .OrderByDescending(t => t.StartedAt)
          .Take(10)
          .Select(t => new CardGradeSnapshot(t.TestType, t.Score, t.Grade));
   }

   private sealed record PerformanceHistorySnapshot(
       double AverageWriteSpeedMBps,
       double AverageReadSpeedMBps,
       double MaxWriteSpeedMBps,
       double MaxReadSpeedMBps,
       double Score,
       string Grade,
       DateTime StartedAt);

   private sealed record SpeedStabilityAnalysis(
       int SignificantDrops,
       int CriticalDrops,
       double WorstDropRatio,
       double VariationCoefficient,
       double Penalty,
       List<string> Findings);

   private static readonly Action<ILogger, string, string, Exception?> LogCardCreated =
       LoggerMessage.Define<string, string>(
           LogLevel.Information,
           new EventId(1, nameof(DiskCardTestService)),
           "Created new disk card for {Model} (S/N: {Serial})");

   private static readonly Action<ILogger, int, string, Exception?> LogSmartSaved =
       LoggerMessage.Define<int, string>(
           LogLevel.Information,
           new EventId(2, nameof(DiskCardTestService)),
           "Saved SMART check for disk card {CardId}: Grade {Grade}");

   private static readonly Action<ILogger, int, string, int, Exception?> LogSurfaceSaved =
       LoggerMessage.Define<int, string, int>(
           LogLevel.Information,
           new EventId(3, nameof(DiskCardTestService)),
           "Saved surface test for disk card {CardId}: Grade {Grade}, Errors {Errors}");

   private static readonly Action<ILogger, int, bool, int, Exception?> LogSanitizationSaved =
       LoggerMessage.Define<int, bool, int>(
           LogLevel.Information,
           new EventId(4, nameof(DiskCardTestService)),
           "Saved sanitization for disk card {CardId}: Success {Success}, Errors {Errors}");

   private static readonly Action<ILogger, int, Exception?> LogChartSaveFailed =
       LoggerMessage.Define<int>(
           LogLevel.Warning,
           new EventId(5, nameof(DiskCardTestService)),
           "Sanitization session {SessionId} was persisted, but optional chart generation failed");

   public DiskCardTestService(
       DiskCheckerDbContext dbContext,
       IQualityCalculator qualityCalculator,
       ILogger<DiskCardTestService>? logger,
       ICertificateGenerator certificateGenerator)
   {
      _dbContext = dbContext;
      _qualityCalculator = qualityCalculator;
      _logger = logger;
      _certificateGenerator = certificateGenerator;
   }

   /// <summary>
   /// Readiness check of the actual configured persistence backend before
   /// destructive sanitization. SQLite checks perform a rollback-only write.
   /// </summary>
   public Task<DatabaseWritePreflightResult> CheckDatabaseWriteReadyAsync(
       CancellationToken cancellationToken = default)
       => DatabaseWritePreflight.CheckAsync(_dbContext, cancellationToken);

   /// <summary>
   /// Get or create a disk card for a drive.
   /// </summary>
   public async Task<DiskCard> GetOrCreateCardAsync(CoreDriveInfo drive, SmartaData? smartaData = null, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(drive);

      var serialKey = BuildIdentityKey(drive, smartaData);
      var legacyKey = DriveIdentityResolver.BuildLegacyIdentityKey(
          drive.Path,
          GetPreferredSerialNumber(drive, smartaData),
          GetPreferredModelName(drive, smartaData),
          GetPreferredFirmwareVersion(drive, smartaData));
      var preferredModelName = GetPreferredModelName(drive, smartaData);
      var preferredFirmwareVersion = GetPreferredFirmwareVersion(drive, smartaData);
      var hasReliableIdentity = HasReliableSerialNumber(smartaData?.SerialNumber) || HasReliableSerialNumber(drive.SerialNumber);

      DiskCard? card = await _dbContext.DiskCards
          .FirstOrDefaultAsync(c =>
              c.SerialNumber == serialKey ||
              c.SerialNumber == legacyKey,
              cancellationToken);

      if(card == null && !hasReliableIdentity)
      {
         var byPath = await _dbContext.DiskCards
             .FirstOrDefaultAsync(c => c.DevicePath == drive.Path, cancellationToken);

         if(byPath != null)
         {
            var sameModel = string.Equals(NormalizeComparableToken(byPath.ModelName), NormalizeComparableToken(preferredModelName), StringComparison.Ordinal);
            var sameCapacity = byPath.Capacity <= 0 || drive.TotalSize <= 0 || Math.Abs(byPath.Capacity - drive.TotalSize) < 32L * 1024L * 1024L;
            var pathFallbackAllowed = sameModel && sameCapacity && !HasReliableSerialNumber(byPath.SerialNumber);
            if(pathFallbackAllowed)
            {
               card = byPath;
            }
         }
      }

      if(card == null)
      {
         var manufacturer = ManufacturerExtractor.ExtractManufacturer(smartaData);
         card = new DiskCard
         {
            ModelName = preferredModelName,
            Manufacturer = manufacturer,
            ModelFamily = smartaData?.ModelFamily,
            SerialNumber = serialKey,
            DevicePath = drive.Path,
            DiskType = DetermineDiskType(drive, smartaData),
            InterfaceType = DetermineInterfaceType(drive),
            Capacity = drive.TotalSize,
            FirmwareVersion = preferredFirmwareVersion,
            ConnectionType = drive.IsRemovable ? "External" : "Internal",
            CreatedAt = DateTime.UtcNow,
            LastTestedAt = DateTime.UtcNow,
            OverallGrade = "?",
            OverallScore = 0,
            TestCount = 0,
            IsArchived = false
         };

         _dbContext.DiskCards.Add(card);
         await _dbContext.SaveChangesAsync(cancellationToken);

         if(_logger != null)
         {
            LogCardCreated(_logger, card.ModelName, card.SerialNumber, null);
         }

         return card;
      }

      var cardChanged = false;

      if(!string.Equals(card.SerialNumber, serialKey, StringComparison.Ordinal))
      {
         var serialKeyTaken = await _dbContext.DiskCards
             .AnyAsync(c => c.Id != card.Id && c.SerialNumber == serialKey, cancellationToken);

         if(!serialKeyTaken)
         {
            card.SerialNumber = serialKey;
            cardChanged = true;
         }
      }

      if(!hasReliableIdentity && !string.Equals(card.DevicePath, drive.Path, StringComparison.OrdinalIgnoreCase))
      {
         card.DevicePath = drive.Path;
         cardChanged = true;
      }
      else if(string.IsNullOrWhiteSpace(card.DevicePath))
      {
         card.DevicePath = drive.Path;
         cardChanged = true;
      }

      if(!string.Equals(card.ModelName, preferredModelName, StringComparison.Ordinal))
      {
         card.ModelName = preferredModelName;
         cardChanged = true;
      }

      // Update manufacturer from SMART when available (SMART is the authoritative source)
      if(smartaData != null)
      {
         var smartManufacturer = ManufacturerExtractor.ExtractManufacturer(smartaData);
         if(!string.IsNullOrWhiteSpace(smartManufacturer) && !string.Equals(card.Manufacturer, smartManufacturer, StringComparison.Ordinal))
         {
            card.Manufacturer = smartManufacturer;
            cardChanged = true;
         }

         if(!string.IsNullOrWhiteSpace(smartaData.ModelFamily) && !string.Equals(card.ModelFamily, smartaData.ModelFamily, StringComparison.Ordinal))
         {
            card.ModelFamily = smartaData.ModelFamily;
            cardChanged = true;
         }
      }

      if(!string.Equals(card.FirmwareVersion, preferredFirmwareVersion, StringComparison.Ordinal))
      {
         card.FirmwareVersion = preferredFirmwareVersion;
         cardChanged = true;
      }

      var detectedType = DetermineDiskType(drive, smartaData);
      if(detectedType != "Unknown" && card.DiskType != detectedType)
      {
         card.DiskType = detectedType;
         cardChanged = true;
      }
      var detectedInterface = DetermineInterfaceType(drive);
      if(detectedInterface != "Unknown" && card.InterfaceType != detectedInterface)
      {
         card.InterfaceType = detectedInterface;
         cardChanged = true;
      }

      if(card.Capacity <= 0 && drive.TotalSize > 0)
      {
         card.Capacity = drive.TotalSize;
         cardChanged = true;
      }

      if(card.IsArchived)
      {
         ReactivateCardForTesting(card);
         cardChanged = true;
      }

      if(cardChanged)
      {
         await _dbContext.SaveChangesAsync(cancellationToken);
      }

      return card;
   }

   private static string NormalizeComparableToken(string? value)
   {
      return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();
   }

   /// <summary>
   /// Find the most recent completed SMART check with exactly the same device
   /// capacity. Do NOT infer disk identity from capacity: callers MUST ask the
   /// user to confirm this is the same physical disk after moving adapters.
   /// Only original SMART checks are candidates (never previously borrowed data).
   /// </summary>
   public async Task<ReusableSmartSnapshot?> FindLatestReusableSmartAsync(
       CoreDriveInfo target,
       CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(target);
      if(target.TotalSize <= 0) return null;

      // Recent measurement only: a snapshot taken months ago must not be
      // silently presented as an adequate current health assessment.
      var cutoff = DateTime.UtcNow.AddDays(-30);
      var candidates = await _dbContext.TestSessions
          .AsNoTracking()
          .Where(s => s.Status == TestStatus.Completed &&
              (s.TestType == TestType.SmartShort ||
               s.TestType == TestType.SmartExtended ||
               s.TestType == TestType.SmartConveyance) &&
              s.SmartBeforeJson != null &&
              s.CompletedAt != null &&
              s.CompletedAt >= cutoff)
          .OrderByDescending(s => s.CompletedAt)
          .Take(100)
          .Select(s => new
          {
             s.Id,
             s.DiskCardId,
             s.CompletedAt,
             s.SmartBeforeJson,
             DiskModel = s.DiskCard!.ModelName,
             DiskSerial = s.DiskCard.SerialNumber,
             DiskCapacity = s.DiskCard.Capacity
          })
          .ToListAsync(cancellationToken);

      foreach(var candidate in candidates)
      {
         SmartaData? data;
         try
         {
            data = System.Text.Json.JsonSerializer.Deserialize<SmartaData>(candidate.SmartBeforeJson!);
         }
         catch(System.Text.Json.JsonException)
         {
            continue;
         }
         if(data == null) continue;

         // Use physical capacity from SMART if present, otherwise the recorded
         // disk card's capacity. Equal GB/TB display strings are insufficient.
         var sourceCapacity = data.TotalSize is > 0 ? data.TotalSize.Value : candidate.DiskCapacity;
         if(sourceCapacity != target.TotalSize) continue;

         // A bridge lacking SMART can expose its own serial instead of the
         // IDE drive's serial. Such a mismatch is a red flag requiring an
         // EXTRA human warning, not conclusive proof of a different disk.
         var conflictingSerial = DriveIdentityResolver.IsReliableSerialNumber(target.SerialNumber) &&
             DriveIdentityResolver.IsReliableSerialNumber(data.SerialNumber) &&
             !string.Equals(
                 DriveIdentityResolver.NormalizeSerial(target.SerialNumber!),
                 DriveIdentityResolver.NormalizeSerial(data.SerialNumber),
                 StringComparison.OrdinalIgnoreCase);

         // When the destination adapter is actually capable of reliable SMART,
         // two conflicting serials are too risky to suggest.
         if(conflictingSerial && target.SupportsSmart) continue;

         return new ReusableSmartSnapshot(
             candidate.Id,
             candidate.DiskCardId,
             candidate.CompletedAt!.Value,
             candidate.DiskModel,
             data.SerialNumber,
             sourceCapacity,
             data,
             conflictingSerial);
      }

      return null;
   }

   /// <summary>
   /// Save a SMART check result to a disk card.
   /// </summary>
   public async Task<TestSession> SaveSmartCheckAsync(
       DiskCard card,
       SmartaData smartaData,
       QualityRating rating,
       TestType smartTestType = TestType.SmartShort,
       string? notes = null,
       CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(card);
      ArgumentNullException.ThrowIfNull(smartaData);

      var session = new TestSession
      {
         DiskCardId = card.Id,
         SessionId = Guid.NewGuid(),
         TestType = smartTestType,
         StartedAt = DateTime.UtcNow,
         CompletedAt = DateTime.UtcNow,
         Status = TestStatus.Completed,
         IsDestructive = false,
         Result = DetermineSmartResult(smartaData),
         Grade = rating.Grade.ToString(),
         Score = (int)rating.Score,
         HealthAssessment = MapHealthAssessment(rating.Grade.ToString()),
         Notes = notes,
         SmartBefore = smartaData
      };

      // Add temperature samples if available
      if(smartaData.Temperature.HasValue)
      {
         session.StartTemperature = smartaData.Temperature.Value;
         session.MaxTemperature = smartaData.Temperature.Value;
         session.AverageTemperature = smartaData.Temperature.Value;
         session.TemperatureSamples.Add(new TemperatureSample
         {
            Timestamp = DateTime.UtcNow,
            TemperatureCelsius = smartaData.Temperature.Value,
            Phase = "SMART",
            ProgressPercent = 0
         });
      }

      // Add SMART attribute changes
      session.SmartChanges.Add(new SmartAttributeChange
      {
         AttributeId = 5,
         AttributeName = "Reallocated Sector Count",
         ValueBefore = smartaData.ReallocatedSectorCount ?? 0,
         ValueAfter = smartaData.ReallocatedSectorCount ?? 0,
         Change = 0
      });

      session.SmartChanges.Add(new SmartAttributeChange
      {
         AttributeId = 197,
         AttributeName = "Current Pending Sector Count",
         ValueBefore = smartaData.PendingSectorCount ?? 0,
         ValueAfter = smartaData.PendingSectorCount ?? 0,
         Change = 0
      });

      session.SmartChanges.Add(new SmartAttributeChange
      {
         AttributeId = 198,
         AttributeName = "Uncorrectable Sector Count",
         ValueBefore = smartaData.UncorrectableErrorCount ?? 0,
         ValueAfter = smartaData.UncorrectableErrorCount ?? 0,
         Change = 0
      });

      _dbContext.TestSessions.Add(session);

      // Update disk card
      ReactivateCardForTesting(card);
      card.TestCount++;
      card.LastTestedAt = DateTime.UtcNow;
      card.PowerOnHours = smartaData.PowerOnHours ?? card.PowerOnHours;
      card.PowerCycleCount = smartaData.PowerCycleCount > 0 ? smartaData.PowerCycleCount : card.PowerCycleCount;
      await UpdateCardGradeAsync(card, cancellationToken);

      await _dbContext.SaveChangesAsync(cancellationToken);

      // Persist SMART snapshot for trend analysis
      try
      {
          var snapshot = new SmartSnapshotRecord
          {
              DiskCardId = card.Id,
              TestSessionId = session.Id,
              RetrievedAtUtc = smartaData.RetrievedAtUtc ?? DateTime.UtcNow,
              IsHealthy = smartaData.IsHealthy,
              IsFailing = smartaData.IsFailing,
              Temperature = smartaData.Temperature,
              PowerOnHours = smartaData.PowerOnHours,
              PowerCycleCount = smartaData.PowerCycleCount,
              ReallocatedSectorCount = smartaData.ReallocatedSectorCount,
              PendingSectorCount = smartaData.PendingSectorCount,
              UncorrectableErrorCount = smartaData.UncorrectableErrorCount,
              WearLevelingCount = smartaData.WearLevelingCount,
              AvailableSpare = smartaData.AvailableSpare,
              PercentageUsed = smartaData.PercentageUsed,
              MediaErrors = smartaData.MediaErrors,
              UnsafeShutdowns = smartaData.UnsafeShutdowns
          };
          _dbContext.SmartSnapshots.Add(snapshot);
          await _dbContext.SaveChangesAsync(cancellationToken);
      }
      catch
      {
          // Non-critical - trend data can be backfilled later
      }

      if(_logger != null)
      {
         LogSmartSaved(_logger, card.Id, session.Grade, null);
      }

      return session;
   }

   /// <summary>
   /// Save a surface test result to a disk card.
   /// </summary>
   public Task<TestSession> SaveSurfaceTestAsync(
       DiskCard card,
       SurfaceTestResult result,
       SmartaData? smartaData = null,
       CancellationToken cancellationToken = default)
       => SaveSurfaceTestAsync(card, result, smartaData, null, cancellationToken);

   public Task<TestSession> SaveSurfaceTestAsync(
       DiskCard card,
       SurfaceTestResult result,
       SmartaData? smartaData,
       string? borrowedSmartProvenance,
       CancellationToken cancellationToken = default)
       => SaveSurfaceTestAsync(card, result, smartaData, borrowedSmartProvenance,
           persistSamplesInSession: true, cancellationToken);

   internal static bool IsWriteSample(SurfaceTestSample sample, SurfaceTestOperation operation) =>
      !string.IsNullOrWhiteSpace(sample.Phase)
         ? sample.Phase.StartsWith("Write", StringComparison.OrdinalIgnoreCase)
         : operation != SurfaceTestOperation.ReadOnly && sample.ProgressPercent <= 50d;

   /// <summary>
   /// Saves a surface test to the card. Legacy callers that keep samples in
   /// <c>TestRecord.SurfaceSamples</c> pass <paramref name="persistSamplesInSession"/> = false
   /// so the same samples are not stored twice.
   /// </summary>
   public async Task<TestSession> SaveSurfaceTestAsync(
       DiskCard card,
       SurfaceTestResult result,
       SmartaData? smartaData,
       string? borrowedSmartProvenance,
       bool persistSamplesInSession,
       CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(card);
      ArgumentNullException.ThrowIfNull(result);

      var testType = result.Operation == SurfaceTestOperation.ReadOnly
          ? (result.FullDiskRead ? TestType.FullRead : TestType.QuickRead) :
                     result.Operation == SurfaceTestOperation.WritePattern ? TestType.FullReadWrite :
                     result.Operation == SurfaceTestOperation.WriteZeroFill ? TestType.Sanitization :
                     TestType.SurfaceScan;

      var breakdown = BuildCombinedSurfaceScoreBreakdown(result, smartaData);
      if(breakdown.Findings.Count > 0)
      {
         result.Notes = string.IsNullOrWhiteSpace(result.Notes)
              ? string.Join("; ", breakdown.Findings)
              : result.Notes + "; " + string.Join("; ", breakdown.Findings);
      }

      var orderedSamples = TrimLeadingZeroSpeedSamples(result.Samples.OrderBy(s => s.TimestampUtc).ToList(), s => s.ThroughputMbps);

      List<SpeedSample> writeSamples;
      List<SpeedSample> readSamples;
      // Use the authoritative sample phase; legacy samples without Phase fall back to
      // read-only detection or progress position instead of splitting by Count / 2.
      var writeOrdered = new List<SurfaceTestSample>();
      var readOrdered = new List<SurfaceTestSample>();
      foreach (var sample in orderedSamples)
      {
         (IsWriteSample(sample, result.Operation) ? writeOrdered : readOrdered).Add(sample);
      }

      writeSamples = writeOrdered
          .Select(s => new SpeedSample
          {
             Timestamp = s.TimestampUtc,
             ProgressPercent = s.ProgressPercent,
             SpeedMBps = s.ThroughputMbps,
             BytesProcessed = s.OffsetBytes,
             Elapsed = s.Elapsed,
             Phase = s.Phase ?? "Write"
          })
          .ToList();
      readSamples = readOrdered
          .Select(s => new SpeedSample
          {
             Timestamp = s.TimestampUtc,
             ProgressPercent = s.ProgressPercent,
             SpeedMBps = s.ThroughputMbps,
             BytesProcessed = s.OffsetBytes,
             Elapsed = s.Elapsed,
             Phase = s.Phase ?? "Read"
          })
          .ToList();

      var temperatureSamples = orderedSamples
          .Where(s => s.TemperatureCelsius.HasValue)
          .GroupBy(s => (int)Math.Floor(Math.Clamp(s.ProgressPercent, 0, 100)))
          .Select(g => g.OrderByDescending(x => x.TimestampUtc).First())
          .OrderBy(s => s.ProgressPercent)
          .Select(s => new TemperatureSample
          {
             Timestamp = s.TimestampUtc,
             TemperatureCelsius = s.TemperatureCelsius ?? 0,
             ProgressPercent = s.ProgressPercent,
             Phase = "Surface"
          })
          .ToList();

      var session = new TestSession
      {
         DiskCardId = card.Id,
         SessionId = Guid.Parse(result.TestId ?? Guid.NewGuid().ToString()),
         TestType = testType,
         StartedAt = result.StartedAtUtc != default ? result.StartedAtUtc : DateTime.UtcNow,
         CompletedAt = result.CompletedAtUtc != default ? result.CompletedAtUtc : DateTime.UtcNow,
         Status = result.ErrorCount == 0 ? TestStatus.Completed : TestStatus.Failed,
          IsDestructive = result.Operation != SurfaceTestOperation.ReadOnly,
          BytesWritten = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.TotalBytesTested,
          BytesRead = result.TotalBytesTested,
          AverageWriteSpeedMBps = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.AverageSpeedMbps,
          AverageReadSpeedMBps = result.AverageSpeedMbps,
          MaxWriteSpeedMBps = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.PeakSpeedMbps,
          MaxReadSpeedMBps = result.PeakSpeedMbps,
          MinWriteSpeedMBps = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.MinSpeedMbps,
          MinReadSpeedMBps = result.MinSpeedMbps,
          WriteErrors = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.ErrorCount,
          ReadErrors = result.ErrorCount,
          VerificationErrors = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.ErrorCount,
         Result = result.ErrorCount == 0 ? TestResult.Pass : TestResult.Fail,
         Grade = breakdown.Grade,
         Score = breakdown.Score,
         HealthAssessment = breakdown.Health,
         StartTemperature = result.CurrentTemperatureCelsius,
         MaxTemperature = result.CurrentTemperatureCelsius,
         AverageTemperature = result.CurrentTemperatureCelsius,
         Notes = result.Notes,
         SmartBefore = smartaData,
         WriteSamples = persistSamplesInSession ? writeSamples : new List<SpeedSample>(),
         ReadSamples = persistSamplesInSession ? readSamples : new List<SpeedSample>(),
         TemperatureSamples = persistSamplesInSession ? temperatureSamples : new List<TemperatureSample>()
      };

      if(temperatureSamples.Count > 0)
      {
         session.StartTemperature = temperatureSamples.First().TemperatureCelsius;
         session.MaxTemperature = temperatureSamples.Max(s => s.TemperatureCelsius);
         session.AverageTemperature = temperatureSamples.Average(s => s.TemperatureCelsius);
      }

      ApplySmartSnapshot(session, smartaData);

      if(!string.IsNullOrWhiteSpace(borrowedSmartProvenance))
      {
         // Persist the origin with the test, rather than claiming a fresh
         // measurement from the current adapter.
         session.Notes = string.IsNullOrWhiteSpace(session.Notes)
             ? borrowedSmartProvenance
             : session.Notes + "; " + borrowedSmartProvenance;
      }

      _dbContext.TestSessions.Add(session);

      // Update disk card
      ReactivateCardForTesting(card);
      card.TestCount++;
      card.LastTestedAt = DateTime.UtcNow;
      // Historical SMART borrowed across an adapter is evidence attached to
      // this test, not newly measured card telemetry.
      if(string.IsNullOrWhiteSpace(borrowedSmartProvenance))
      {
         if(session.SmartBefore?.PowerOnHours is { } poh)
            card.PowerOnHours = poh;
         card.PowerCycleCount = session.SmartBefore?.PowerCycleCount ?? card.PowerCycleCount;
      }
      await UpdateCardGradeAsync(card, cancellationToken);

      await _dbContext.SaveChangesAsync(cancellationToken);

      if(_logger != null)
      {
         LogSurfaceSaved(_logger, card.Id, session.Grade, result.ErrorCount, null);
      }

      return session;
   }

   /// <summary>
   /// Save a sanitization result to a disk card.
   /// </summary>
   public Task<TestSession> SaveSanitizationAsync(
       DiskCard card,
       SanitizationResult result,
       IEnumerable<SpeedSample>? writeSamples = null,
       IEnumerable<SpeedSample>? readSamples = null,
       SmartaData? smartaData = null,
       SmartaData? smartAfter = null,
       CancellationToken cancellationToken = default)
       => SaveSanitizationAsync(card, result, writeSamples, readSamples, smartaData, smartAfter, null, cancellationToken);

   /// <summary>Compatibility overload for callers not using durable recovery ids.</summary>
   public Task<TestSession> SaveSanitizationAsync(
       DiskCard card,
       SanitizationResult result,
       IEnumerable<SpeedSample>? writeSamples,
       IEnumerable<SpeedSample>? readSamples,
       SmartaData? smartaData,
       SmartaData? smartAfter,
       string? borrowedSmartProvenance,
       CancellationToken cancellationToken = default)
       => SaveSanitizationAsync(card, result, writeSamples, readSamples,
           smartaData, smartAfter, borrowedSmartProvenance, null, cancellationToken);

   /// <summary>Idempotent save with an optional stable recovery-run identifier.</summary>
   public async Task<TestSession> SaveSanitizationAsync(
       DiskCard card,
       SanitizationResult result,
       IEnumerable<SpeedSample>? writeSamples,
       IEnumerable<SpeedSample>? readSamples,
       SmartaData? smartaData,
       SmartaData? smartAfter,
       string? borrowedSmartProvenance,
       Guid? recoveryRunId,
       CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(card);
      ArgumentNullException.ThrowIfNull(result);

      if(recoveryRunId == Guid.Empty)
         throw new ArgumentException("Recovery run identity cannot be empty.", nameof(recoveryRunId));

      // A crash after DB COMMIT but before the UI receives the response
      // must not create a second test session during recovery replay.
      if(recoveryRunId is Guid knownRunId)
      {
         // An idempotent replay may revisit a large saved test; split the
         // automatically loaded owned collections into separate SQL queries.
         // Never produce a cartesian join of write/read/temperature histories.
         var alreadySaved = await _dbContext.TestSessions
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.SessionId == knownRunId, cancellationToken);
         if(alreadySaved != null) return alreadySaved;
      }

      // Re-check actual database storage AFTER the physical test. The
      // preflight made before a multi-hour disk run is no guarantee that the
      // volume still has space at completion. A failed check leaves the
      // finalized recovery journal untouched; never relocate a LIVE SQLite
      // database or silently select the disk being tested as temporary space.
      var writeReady = await DatabaseWritePreflight.CheckAsync(_dbContext, cancellationToken);
      if (!writeReady.IsReady)
         throw new IOException(
            "Final sanitization result cannot be saved to the configured database: " +
            writeReady.Detail +
            " The completed recovery checkpoint is retained for later import.");

      var persistedWriteSamples = PrepareSpeedSamplesForPersistence(writeSamples);
      var persistedReadSamples = PrepareSpeedSamplesForPersistence(readSamples);
      var historicalSessions = await LoadRecentPerformanceHistoryAsync(card.Id, cancellationToken);
      var actualAfter = smartAfter ?? result.SmartAfter;
      var breakdown = BuildSanitizationScoreBreakdown(result, persistedWriteSamples, persistedReadSamples, smartaData, actualAfter, historicalSessions, card);
      if (string.IsNullOrWhiteSpace(borrowedSmartProvenance) && smartaData?.ReallocatedSectorCount is int current)
      {
         var previous = await LoadPreviousReallocationCountAsync(card.Id, smartaData, cancellationToken);
         if (previous.HasValue && current > previous.Value)
         {
            var growth = current - previous.Value;
            breakdown.Findings.Add($"Od předchozího SMART měření vzrostl počet realokovaných sektorů z {previous.Value} na {current} (+{growth}). Doporučujeme sledovat další vývoj.");
            var adjustedScore = Math.Max(0, breakdown.Score - Math.Min(28d, growth * 6d));
            breakdown = new SurfaceScoreBreakdown
            {
               Score = adjustedScore,
               Grade = GetWorseGrade(breakdown.Grade, CalculateGrade(adjustedScore)),
               Health = GetWorseHealth(breakdown.Health, HealthAssessment.Fair),
               Findings = breakdown.Findings
            };
         }
      }
      // The saved graph intentionally over-represents extrema/stalls. Its
      // arithmetic mean is not the true whole-pass throughput. Prefer the
      // sanitization engine's bytes/time result for certificate averages.
      var avgWriteSpeed = result.WriteSpeedMBps > 0
          ? result.WriteSpeedMBps
          : persistedWriteSamples.Count > 0 ? persistedWriteSamples.Average(s => s.SpeedMBps) : 0d;
      var maxWriteSpeed = persistedWriteSamples.Count > 0
          ? persistedWriteSamples.Max(s => s.SpeedMBps)
          : result.WriteSpeedMBps;
      var minWriteSpeed = persistedWriteSamples.Count > 0
          ? persistedWriteSamples.Min(s => s.SpeedMBps)
          : result.WriteSpeedMBps;
      var writeStdDev = persistedWriteSamples.Count > 1
          ? CalculateStandardDeviation(persistedWriteSamples.Select(s => s.SpeedMBps).ToArray())
          : 0d;

      var avgReadSpeed = result.ReadSpeedMBps > 0
          ? result.ReadSpeedMBps
          : persistedReadSamples.Count > 0 ? persistedReadSamples.Average(s => s.SpeedMBps) : 0d;
      var maxReadSpeed = persistedReadSamples.Count > 0
          ? persistedReadSamples.Max(s => s.SpeedMBps)
          : result.ReadSpeedMBps;
      var minReadSpeed = persistedReadSamples.Count > 0
          ? persistedReadSamples.Min(s => s.SpeedMBps)
          : result.ReadSpeedMBps;
      var readStdDev = persistedReadSamples.Count > 1
          ? CalculateStandardDeviation(persistedReadSamples.Select(s => s.SpeedMBps).ToArray())
          : 0d;
      var writeDuration = result.WriteDuration > TimeSpan.Zero ? result.WriteDuration : result.Duration;
      var readDuration = result.ReadDuration > TimeSpan.Zero ? result.ReadDuration : result.Duration;
      var wasUserCancelled = SanitizationOutcomeClassification.IsUserCancelled(result);
      var sessionStatus = wasUserCancelled
          ? TestStatus.Cancelled
          : result.Success ? TestStatus.Completed : TestStatus.Failed;
      var sessionResult = wasUserCancelled
          ? TestResult.Inconclusive
          : result.Success && result.ErrorsDetected == 0 ? TestResult.Pass : TestResult.Fail;
      var sessionGrade = wasUserCancelled ? "?" : breakdown.Grade;
      var sessionScore = wasUserCancelled ? 0 : breakdown.Score;
      var sessionHealth = wasUserCancelled ? HealthAssessment.Unknown : breakdown.Health;
      var sessionNotes = wasUserCancelled
          ? string.Join("; ", new[]
          {
             "Sanitizační test byl ručně zrušen uživatelem a nebyl dokončen.",
             "Uživatelské zrušení samo o sobě není hodnoceno jako porucha disku.",
             result.ErrorMessage
          }.Where(v => !string.IsNullOrWhiteSpace(v)))
          : breakdown.Findings.Count > 0 ? string.Join("; ", breakdown.Findings) : null;

      if(result.WritePauseCount > 0)
      {
         var effectiveWallTime = result.WriteDuration + result.WritePausedDuration;
         var effectiveSpeed = effectiveWallTime.TotalSeconds > 0
             ? result.BytesWritten / (1024d * 1024d) / effectiveWallTime.TotalSeconds : 0;
         var pacingNote = $"Regenerační pauzy SSD: každých 10 GiB, počet {result.WritePauseCount}, " +
             $"celkem {result.WritePausedDuration.TotalSeconds:F1} s; " +
             $"zápis bez pauz {result.WriteSpeedMBps:F1} MiB/s, včetně pauz {effectiveSpeed:F1} MiB/s.";
         sessionNotes = string.IsNullOrWhiteSpace(sessionNotes) ? pacingNote : sessionNotes + "; " + pacingNote;
      }

      if(!string.IsNullOrWhiteSpace(borrowedSmartProvenance))
         sessionNotes = string.IsNullOrWhiteSpace(sessionNotes) ? borrowedSmartProvenance : sessionNotes + "; " + borrowedSmartProvenance;

      var session = new TestSession
      {
         DiskCardId = card.Id,
         SessionId = recoveryRunId ?? Guid.NewGuid(),
         TestType = TestType.Sanitization,
         StartedAt = DateTime.UtcNow - result.Duration,
         CompletedAt = DateTime.UtcNow,
         Duration = result.Duration,
         Status = sessionStatus,
         IsDestructive = true,
         BytesWritten = result.BytesWritten,
         BytesRead = result.BytesRead,
         AverageWriteSpeedMBps = avgWriteSpeed,
         AverageReadSpeedMBps = avgReadSpeed,
         MaxWriteSpeedMBps = maxWriteSpeed,
         MaxReadSpeedMBps = maxReadSpeed,
         MinWriteSpeedMBps = minWriteSpeed,
         MinReadSpeedMBps = minReadSpeed,
         WriteSpeedStdDev = writeStdDev,
         ReadSpeedStdDev = readStdDev,
         WriteDuration = writeDuration,
         ReadDuration = readDuration,
         WriteErrors = result.ErrorsDetected,
         ReadErrors = 0,
         VerificationErrors = 0,
         PartitionCreated = result.PartitionCreated,
         PartitionScheme = result.PartitionCreated ? "GPT" : null,
         WasFormatted = result.Formatted,
         FileSystem = result.Formatted ? result.FileSystem : null,
         VolumeLabel = result.Formatted ? result.VolumeLabel : null,
         Result = sessionResult,
         Grade = sessionGrade,
         Score = sessionScore,
         HealthAssessment = sessionHealth,
         Notes = sessionNotes,
         SmartBefore = smartaData,
         SmartAfter = actualAfter,
         WriteSamples = persistedWriteSamples,
         ReadSamples = persistedReadSamples
      };

      foreach(var errorDetail in result.ErrorDetails)
      {
         session.Errors.Add(new TestError
         {
            Timestamp = DateTime.UtcNow,
            ErrorCode = string.IsNullOrWhiteSpace(errorDetail.ErrorCode) ? "SANITIZE" : errorDetail.ErrorCode,
            Message = errorDetail.Message,
            Phase = errorDetail.Phase,
            IsCritical = true,
            Details = errorDetail.Details
         });
      }

      ApplySmartSnapshot(session, smartaData);

      _dbContext.TestSessions.Add(session);

      // Update disk card, but never treat manually borrowed historical SMART
      // as live identity or operating-hour information from this adapter.
      ReactivateCardForTesting(card);
      card.TestCount++;
      card.LastTestedAt = DateTime.UtcNow;
      if(string.IsNullOrWhiteSpace(borrowedSmartProvenance))
      {
         if(session.SmartBefore?.PowerOnHours is { } poh)
            card.PowerOnHours = poh;
         card.PowerCycleCount = session.SmartBefore?.PowerCycleCount ?? card.PowerCycleCount;
      }
      await UpdateCardGradeAsync(card, cancellationToken);

      await _dbContext.SaveChangesAsync(cancellationToken);

      // The authoritative session is already in the database. The chart is an
      // optional representation and must not make a saved test look missing.
      try
      {
         session.ChartImagePath = await _certificateGenerator.GenerateAndStoreChartImageAsync(session, cancellationToken);
         if(!string.IsNullOrWhiteSpace(session.ChartImagePath))
         {
            // Reattach only the path, not the large SMART/sample graph.
            _dbContext.ChangeTracker.Clear();
            var entry = _dbContext.TestSessions.Attach(session);
            entry.Property(s => s.ChartImagePath).IsModified = true;
            await _dbContext.SaveChangesAsync(cancellationToken);
         }
      }
      catch(Exception ex)
      {
         // Cancellation of an optional chart after COMMIT does not undo
         // the authoritative session. Return its persisted identity.
         if(_logger != null)
            LogChartSaveFailed(_logger, session.Id, ex);
         // The test record is durable, and the chart can be regenerated.
      }

      if(_logger != null)
      {
         LogSanitizationSaved(_logger, card.Id, result.Success, result.ErrorsDetected, null);
      }

      return session;
   }

   /// <summary>
   /// Commits the completed absolute measurement using the same identity and
   /// storage preflight as sanitization, before optional certificate/PDF work.
   /// Retrying the same run must never create a second measurement.
   /// </summary>
   public async Task<TestSession> SaveAbsoluteDestructiveAsync(
       CoreDriveInfo drive, TestSession session, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(drive);
      ArgumentNullException.ThrowIfNull(session);
      if (session.TestType != TestType.AbsoluteDestructive || session.SessionId == Guid.Empty ||
          session.StartedAt == default || session.CompletedAt == null || session.Id != 0 ||
          session.DiskCard != null)
         throw new ArgumentException("Expected a new terminal absolute measurement with its original run identity.", nameof(session));

      // Keep owned sample collections out of the identity query.
      var existing = await _dbContext.TestSessions.AsNoTracking()
          .Where(s => s.SessionId == session.SessionId)
          .Select(s => new { s.Id, s.TestType, s.DiskCardId })
          .FirstOrDefaultAsync(cancellationToken);
      if (existing != null)
      {
         if (existing.TestType != TestType.AbsoluteDestructive)
            throw new InvalidOperationException("Recovery GUID belongs to another test type.");
         var expectedIdentity = BuildIdentityKey(drive, session.SmartBefore);
         var legacyIdentity = DriveIdentityResolver.BuildLegacyIdentityKey(
             drive.Path, GetPreferredSerialNumber(drive, session.SmartBefore),
             GetPreferredModelName(drive, session.SmartBefore), GetPreferredFirmwareVersion(drive, session.SmartBefore));
         if (!await _dbContext.DiskCards.AsNoTracking().AnyAsync(c => c.Id == existing.DiskCardId &&
             (c.SerialNumber == expectedIdentity || c.SerialNumber == legacyIdentity), cancellationToken))
            throw new InvalidOperationException("Recovery GUID belongs to another disk identity.");
         return await _dbContext.TestSessions.AsNoTracking().AsSplitQuery()
             .SingleAsync(s => s.Id == existing.Id, cancellationToken);
      }

      var readiness = await CheckDatabaseWriteReadyAsync(cancellationToken);
      if (!readiness.IsReady)
         throw new IOException("Final absolute result cannot be saved to the configured database: " +
             readiness.Detail + " The completed recovery checkpoint is retained for later import.");

      // Resolve identity before attaching the measurement. Never use a reused
      // physical path alone as the database card identity.
      try
      {
         var card = await GetOrCreateCardAsync(drive, session.SmartBefore, cancellationToken);
         session.DiskCardId = card.Id;
         ReactivateCardForTesting(card);
         card.TestCount++;
         card.LastTestedAt = session.CompletedAt.Value;
         card.PowerOnHours = session.SmartAfter?.PowerOnHours ?? session.SmartBefore?.PowerOnHours ?? card.PowerOnHours;
         card.PowerCycleCount = session.SmartAfter?.PowerCycleCount ?? session.SmartBefore?.PowerCycleCount ?? card.PowerCycleCount;
         await UpdateCardGradeAsync(card, cancellationToken, session);
         _dbContext.TestSessions.Add(session);
         await _dbContext.SaveChangesAsync(cancellationToken);
      }
      catch
      {
         // Do not accidentally commit a failed measurement on a later save.
         _dbContext.ChangeTracker.Clear();
         throw;
      }
      return session;
   }

   /// <summary>
   /// Confirm that the exact recovery run exists in the authoritative database
   /// and, when required, that a specific certificate row was persisted.
   /// Does not create a card, issue raw I/O, or perform automatic cleanup.
   /// </summary>
   public Task<bool> IsRecoveryRunDurableAsync(
       Guid runId, int? certificateId = null, CancellationToken cancellationToken = default)
       => IsRecoveryRunDurableAsync(runId, TestType.Sanitization, certificateId, cancellationToken);

   /// <summary>Verify the exact run and test type, and optionally its certificate.</summary>
   public async Task<bool> IsRecoveryRunDurableAsync(
       Guid runId, TestType testType, int? certificateId = null, CancellationToken cancellationToken = default)
   {
      if(runId == Guid.Empty) return false;
      var session = await _dbContext.TestSessions
          .AsNoTracking()
          .Where(s => s.SessionId == runId && s.TestType == testType)
          .Select(s => new { s.Id })
          .FirstOrDefaultAsync(cancellationToken);
      if(session == null) return false;
      if(certificateId is null) return true;
      return await _dbContext.DiskCertificates.AsNoTracking()
          .AnyAsync(c => c.Id == certificateId && c.TestSessionId == session.Id,
                    cancellationToken);
   }

   /// <summary>
   /// Get all test sessions for a disk card.
   /// </summary>
   public async Task<List<TestSession>> GetTestSessionsAsync(int diskCardId, CancellationToken cancellationToken = default)
   {
      return await _dbContext.TestSessions
          .AsNoTracking()
          .AsSplitQuery()
          .Where(t => t.DiskCardId == diskCardId)
          .OrderByDescending(t => t.StartedAt)
          .Include(t => t.TemperatureSamples)
          .Include(t => t.WriteSamples)
          .Include(t => t.ReadSamples)
          .Include(t => t.SmartChanges)
          .Include(t => t.Errors)
          .ToListAsync(cancellationToken);
   }

   /// <summary>
   /// Get all disk cards.
   /// </summary>
   public async Task<List<DiskCard>> GetAllCardsAsync(CancellationToken cancellationToken = default)
   {
      return await _dbContext.DiskCards
          .Where(c => !c.IsArchived)
          .OrderByDescending(c => c.LastTestedAt)
          .ToListAsync(cancellationToken);
   }

   /// <summary>
   /// Get a disk card by serial number.
   /// </summary>
   public async Task<DiskCard?> GetCardBySerialAsync(string serialNumber, CancellationToken cancellationToken = default)
   {
      return await _dbContext.DiskCards
          .FirstOrDefaultAsync(c => c.SerialNumber == serialNumber, cancellationToken);
   }

   /// <summary>
   /// Update the overall grade of a disk card based on all tests.
   /// </summary>
   private async Task UpdateCardGradeAsync(DiskCard card, CancellationToken cancellationToken, TestSession? pending = null)
   {
      // TestSession owns potentially millions of historical read/write
      // samples, errors and temperature records. Materializing the entities
      // here makes EF auto-include those owned collections, triggering huge
      // joins/temp SQLite files merely to calculate a few grade values.
      // Project ONLY the three scalar fields used in the calculation.
      var sessions = await RecentCardGrades(_dbContext, card.Id)
          .ToListAsync(cancellationToken);

      if (pending != null)
      {
         sessions.Insert(0, new CardGradeSnapshot(pending.TestType, pending.Score, pending.Grade));
         if (sessions.Count > 10) sessions.RemoveAt(sessions.Count - 1);
      }
      if(sessions.Count == 0) return;

      var totalWeight = 0.0;
      var weightedScore = 0.0;

      foreach(var session in sessions)
      {
         var weight = session.TestType == TestType.Sanitization ? 2.0 : 1.0;
         totalWeight += weight;
         weightedScore += session.Score * weight;
      }

      card.OverallScore = totalWeight > 0 ? weightedScore / totalWeight : 0;

      var calculatedGrade = ScoreToGrade(card.OverallScore);
      if(sessions.Any(s => string.Equals(NormalizeGrade(s.Grade), "F", StringComparison.Ordinal)))
      {
         card.OverallScore = Math.Min(card.OverallScore, 49);
         card.OverallGrade = "F";
         return;
      }

      if(sessions.Any(s => string.Equals(NormalizeGrade(s.Grade), "E", StringComparison.Ordinal)))
      {
         card.OverallScore = Math.Min(card.OverallScore, 59);
         card.OverallGrade = GetWorseGrade(calculatedGrade, "E");
         return;
      }

      card.OverallGrade = calculatedGrade;
   }


   private static TestResult DetermineSmartResult(SmartaData smartaData)
   {
      ArgumentNullException.ThrowIfNull(smartaData);

      // A historical temperature-only threshold crossing is a warning, not an
      // active failure. It must not force TestResult.Fail on its own.
      if (QualityCalculator.IsHistoricalTemperatureOnlyFailure(smartaData))
      {
         return TestResult.Warning;
      }

      if (smartaData.IsFailing || !smartaData.IsHealthy ||
          smartaData.UncorrectableErrorCount is > 0 ||
          smartaData.MediaErrors is > 0 ||
          smartaData.PendingSectorCount is > 0)
      {
         return TestResult.Fail;
      }

      if (smartaData.ReallocatedSectorCount is > 0 ||
          smartaData.PercentageUsed is >= 90 ||
          smartaData.AvailableSpare is <= 10 ||
          smartaData.FailingAttributes.Count > 0 ||
          smartaData.Attributes.Any(a => IsCriticalSmartAttributeForResult(a.Id) && !a.IsOk))
      {
         return TestResult.Warning;
      }

      return TestResult.Pass;
   }

   private static bool IsCriticalSmartAttributeForResult(int attributeId) => attributeId is 5 or 187 or 197 or 198 or 199;

   private static HealthAssessment MapHealthAssessment(string grade)
   {
      return grade?.ToUpperInvariant() switch
      {
         "A+" or "A" => HealthAssessment.Excellent,
         "B" or "B+" or "B-" => HealthAssessment.Good,
         "C" or "C+" or "C-" => HealthAssessment.Fair,
         "D" or "D+" or "D-" or "E" => HealthAssessment.Poor,
         _ => HealthAssessment.Critical
      };
   }

   private static string ScoreToGrade(double score)
   {
      return score switch
      {
         >= 92 => "A",
         >= 84 => "B",
         >= 74 => "C",
         >= 62 => "D",
         >= 50 => "E",
         _ => "F"
      };
   }

   private static string CalculateGrade(double score)
   {
      return score switch
      {
         >= 92 => "A",
         >= 84 => "B",
         >= 74 => "C",
         >= 62 => "D",
         >= 50 => "E",
         _ => "F"
      };
   }

   private static double CalculateScore(SurfaceTestResult result)
   {
      return BuildSurfaceScoreBreakdown(result).Score;
   }

   /// <summary>
   /// Shared surface score/grade evaluation used by both card persistence and the legacy
   /// SurfaceTestRecord path so identical results never receive different grades.
   /// </summary>
   internal SurfaceScoreBreakdown EvaluateSurfaceScore(SurfaceTestResult result, SmartaData? smartaData = null) =>
      BuildCombinedSurfaceScoreBreakdown(result, smartaData);

   private SurfaceScoreBreakdown BuildCombinedSurfaceScoreBreakdown(SurfaceTestResult result, SmartaData? smartaData)
   {
      var breakdown = BuildSurfaceScoreBreakdown(result);
      return ApplySmartQuality(breakdown, smartaData);
   }

   private static SurfaceScoreBreakdown BuildSurfaceScoreBreakdown(SurfaceTestResult result)
   {
      var findings = new List<string>();
      var score = 100d;

      var errorWeight = result.Operation == SurfaceTestOperation.ReadOnly ? 10d : 14d;
      if(result.ErrorCount > 0)
      {
         findings.Add($"Nalezené chyby bloků: {result.ErrorCount}");
      }
      score -= result.ErrorCount * errorWeight;

      // Only contiguous elapsed measurement windows can establish duration.
       var detector = new SustainedSpeedDropDetector();
       TimeSpan? previousElapsed = null;
       string? previousPhase = null;
       foreach(var sample in result.Samples)
       {
          if(sample.Elapsed is not TimeSpan elapsed || previousElapsed is not TimeSpan previous ||
             sample.Phase != previousPhase || elapsed <= previous)
             detector.ResetBaseline();
          else
             detector.Observe(sample.ThroughputMbps, elapsed - previous);
          previousElapsed = sample.Elapsed;
          previousPhase = sample.Phase;
       }
       score -= ApplySustainedDropPenalty(detector.Count, "povrchového testu", findings);

       var speedFloor = GetExpectedMinimumAverageSpeed(result);
      if(speedFloor > 0 && result.AverageSpeedMbps < speedFloor)
      {
         var deficitRatio = 1d - (result.AverageSpeedMbps / speedFloor);
         findings.Add($"Průměrná rychlost pod očekáváním: {result.AverageSpeedMbps:F1} MB/s (cílově > {speedFloor:F0} MB/s)");
         score -= Math.Clamp(deficitRatio * 24d, 0d, 24d);
      }

      var thermalPenalty = GetThermalThrottlingPenalty(result);
      if(thermalPenalty.Penalty > 0)
      {
         findings.Add(thermalPenalty.Finding);
         score -= thermalPenalty.Penalty;
      }

      if(result.CurrentTemperatureCelsius is > 55)
      {
         findings.Add($"Vyšší teplota při testu: {result.CurrentTemperatureCelsius.Value}°C");
         score -= Math.Clamp((result.CurrentTemperatureCelsius.Value - 55) * 1.5d, 0d, 15d);
      }

      if(result.ReallocatedSectors is > 0)
      {
         findings.Add($"SMART varování: přemapované sektory {result.ReallocatedSectors.Value}");
         score -= Math.Clamp(result.ReallocatedSectors.Value * 0.20d, 0d, 12d);
      }

      score = Math.Clamp(score, 0d, 100d);
      var grade = CalculateGrade(score);
      var health = AssessHealth(result, score);

      if(findings.Count == 0)
      {
         findings.Add("Bez významných varování, průběh testu stabilní.");
      }

      return new SurfaceScoreBreakdown
      {
         Score = score,
         Grade = grade,
         Health = health,
         Findings = findings
      };
   }

   private static HealthAssessment AssessHealth(SurfaceTestResult result, double score)
   {
      if(result.ErrorCount > 50 || score < 35)
      {
         return HealthAssessment.Critical;
      }

      if(result.ErrorCount > 0 || score < 55)
      {
         return HealthAssessment.Poor;
      }

      if(score < 72)
      {
         return HealthAssessment.Fair;
      }

      if(score < 88)
      {
         return HealthAssessment.Good;
      }

      return HealthAssessment.Excellent;
   }

   private static bool IsSolidStateDrive(SurfaceTestResult result)
   {
      if(result.Technology == DriveTechnology.Nvme || result.Technology == DriveTechnology.Ssd)
      {
         return true;
      }

      if(result.Technology == DriveTechnology.Hdd)
      {
         return false;
      }

      var descriptor = string.Concat(result.DriveModel, " ", result.DriveInterface);
      return descriptor.Contains("nvme", StringComparison.OrdinalIgnoreCase) ||
             descriptor.Contains("ssd", StringComparison.OrdinalIgnoreCase) ||
             descriptor.Contains("solid", StringComparison.OrdinalIgnoreCase) ||
             descriptor.Contains("flash", StringComparison.OrdinalIgnoreCase);
   }

   /// <summary>
   /// Calculates additional penalty when speed drop correlates with temperature rise.
   /// </summary>
   private static (double Penalty, string Finding) GetThermalThrottlingPenalty(SurfaceTestResult result)
   {
      if(!IsSolidStateDrive(result) || result.Samples.Count < 12)
      {
         return (0d, string.Empty);
      }

      var ordered = result.Samples
          .Where(s => s.ThroughputMbps > 0)
          .OrderBy(s => s.ProgressPercent)
          .ToList();

      if(ordered.Count < 12)
      {
         return (0d, string.Empty);
      }

      var head = ordered.Take(Math.Max(4, ordered.Count / 5)).ToList();
      var tail = ordered.Skip(Math.Max(0, ordered.Count - Math.Max(4, ordered.Count / 5))).ToList();
      var headSpeed = head.Average(s => s.ThroughputMbps);
      var tailSpeed = tail.Average(s => s.ThroughputMbps);
      if(headSpeed <= 0)
      {
         return (0d, string.Empty);
      }

      var dropRatio = 1d - (tailSpeed / headSpeed);
      var headTemp = head.Where(s => s.TemperatureCelsius.HasValue).Select(s => (double)s.TemperatureCelsius!.Value).DefaultIfEmpty().Average();
      var tailTemp = tail.Where(s => s.TemperatureCelsius.HasValue).Select(s => (double)s.TemperatureCelsius!.Value).DefaultIfEmpty().Average();
      var tempRise = tailTemp - headTemp;

      if(dropRatio < 0.15d || tempRise < 5d)
      {
         return (0d, string.Empty);
      }

      var penalty = Math.Clamp((dropRatio - 0.15d) * 70d + (tempRise - 5d) * 1.2d, 0d, 18d);
      return (penalty, $"Pravděpodobný SSD thermal throttling: pokles rychlosti {dropRatio:P0} při nárůstu teploty o {tempRise:F0}°C.");
   }

   private static DrivePerformanceProfile GetPerformanceProfile(SurfaceTestResult result)
   {
      var media = DrivePerformanceProfile.ResolveMedia(result.Technology.ToString(),
          result.DriveModel, result.DriveInterface);
      return DrivePerformanceProfile.For(media, result.DriveInterface, result.DriveTotalBytes);
   }

   private static double GetExpectedMinimumAverageSpeed(SurfaceTestResult result)
   {
      var profile = GetPerformanceProfile(result);
      return result.Operation == SurfaceTestOperation.ReadOnly ? profile.ReadFloor : profile.WriteFloor;
   }

   private static double GetSpeedVariationCoefficient(IReadOnlyCollection<SurfaceTestSample> samples)
   {
      if(samples.Count < 5)
      {
         return 0d;
      }

      var values = samples
          .Select(s => s.ThroughputMbps)
          .Where(v => v > 0)
          .ToArray();

      if(values.Length < 5)
      {
         return 0d;
      }

      var average = values.Average();
      if(average <= 0)
      {
         return 0d;
      }

      var stdDev = CalculateStandardDeviation(values);
      return stdDev / average;
   }

   internal static List<SpeedSample> PrepareSpeedSamplesForPersistence(IEnumerable<SpeedSample>? samples)
   {
      // Single pass: order, trim leading zeros, and clone in one pipeline.
      // Avoids multiple intermediate .ToList() calls that triple memory usage.
      const int safetyLimit = 15_000;
      var result = (samples ?? Enumerable.Empty<SpeedSample>())
          .OrderBy(s => s.Timestamp == default ? DateTime.MaxValue : s.Timestamp)
          .ThenBy(s => s.ProgressPercent)
          .Select(s => new SpeedSample
          {
             Timestamp = s.Timestamp == default ? DateTime.UtcNow : s.Timestamp,
             ProgressPercent = s.ProgressPercent,
             SpeedMBps = s.SpeedMBps,
             BytesProcessed = s.BytesProcessed,
             Elapsed = s.Elapsed,
             Phase = s.Phase,
             IsStalled = s.IsStalled
          })
          .ToList();

      // Trim leading zero-speed samples in-place (avoids another list copy)
      TrimLeadingZeroSpeedSamplesInPlace(result, s => s.SpeedMBps);

      // Safety net: intelligent retention that preserves stalls, extrema, and speed changes
      if (result.Count > safetyLimit)
      {
         return SpeedSampleRetentionService.ReduceForPersistence(
             result, TelemetryRetentionProfile.Research).ToList();
      }

      return result;
   }

   /// <summary>
   /// Trims leading zero-speed samples from a list IN PLACE without creating a copy.
   /// </summary>
   private static void TrimLeadingZeroSpeedSamplesInPlace<T>(List<T> samples, Func<T, double> speedSelector)
   {
      int skipCount = 0;
      foreach (var sample in samples)
      {
         if (speedSelector(sample) > 0)
            break;
         skipCount++;
      }

      if (skipCount > 0)
         samples.RemoveRange(0, skipCount);
   }

   private static List<T> TrimLeadingZeroSpeedSamples<T>(IEnumerable<T> samples, Func<T, double> speedSelector)
   {
      var result = new List<T>();
      var hasSeenRealSpeed = false;

      foreach(var sample in samples)
      {
         var speed = speedSelector(sample);
         if(!hasSeenRealSpeed)
         {
            if(speed > 0)
            {
               hasSeenRealSpeed = true;
            }
            else
            {
               continue;
            }
         }

         result.Add(sample);
      }

      return result;
   }

   private static double CalculateStandardDeviation(IReadOnlyCollection<double> values)
   {
      if(values.Count < 2)
      {
         return 0d;
      }

      var avg = values.Average();
      var variance = values.Sum(v => Math.Pow(v - avg, 2)) / values.Count;
      return Math.Sqrt(variance);
   }

   private SurfaceScoreBreakdown BuildSanitizationScoreBreakdown(
       SanitizationResult result,
       IReadOnlyList<SpeedSample> writeSamples,
       IReadOnlyList<SpeedSample> readSamples,
       SmartaData? smartaData,
       SmartaData? smartAfter,
       IReadOnlyList<PerformanceHistorySnapshot> history,
        DiskCard card)
   {
      ArgumentNullException.ThrowIfNull(result);
      ArgumentNullException.ThrowIfNull(writeSamples);
      ArgumentNullException.ThrowIfNull(readSamples);
      ArgumentNullException.ThrowIfNull(history);

      var findings = new List<string>();
      var score = 100d;
      var hasSmartContext = smartaData != null;
      var media = DrivePerformanceProfile.ResolveMedia(card.DiskType, card.ModelName, card.InterfaceType, smartaData);
       var profile = DrivePerformanceProfile.For(media, card.InterfaceType, card.Capacity);
       var driveLooksSolidState = media == "SSD";

      if(!result.Success)
      {
         findings.Add(string.IsNullOrWhiteSpace(result.ErrorMessage)
             ? "Sanitizační test nebyl dokončen úspěšně."
             : $"Sanitizační test selhal: {result.ErrorMessage}");
         score = 0d;
      }

      if(result.ErrorsDetected > 0)
      {
         findings.Add($"Při sanitizaci bylo zjištěno {result.ErrorsDetected} chyb.");
         score -= result.ErrorsDetected * 12d;
      }

      score -= ApplySanitizationDiagnostics(result, findings, driveLooksSolidState);
       score -= ApplySustainedDropPenalty(result.SustainedWriteDropCount, "zápisu", findings);
       score -= ApplySustainedDropPenalty(result.SustainedReadDropCount, "čtení", findings);

      if(writeSamples.Count > 0)
      {
         var expectedWriteFloor = profile.WriteFloor;
         if(expectedWriteFloor > 0 && result.WriteSpeedMBps < expectedWriteFloor)
         {
            var deficitRatio = 1d - (result.WriteSpeedMBps / expectedWriteFloor);
            findings.Add($"Průměrná rychlost zápisu je pod očekáváním: {result.WriteSpeedMBps:F1} MiB/s (cílově alespoň {expectedWriteFloor:F0} MiB/s).");
            score -= Math.Clamp(deficitRatio * 28d, 0d, 28d);
         }
      }

      if(driveLooksSolidState)
      {
         // Cache collapse remains descriptive; no duplicate speed-drop penalty.
          _ = ApplySsdCacheCollapseAnalysis(writeSamples, findings);
      }

      if(readSamples.Count > 0)
      {
         var expectedReadFloor = profile.ReadFloor;
         if(expectedReadFloor > 0 && result.ReadSpeedMBps < expectedReadFloor)
         {
            var deficitRatio = 1d - (result.ReadSpeedMBps / expectedReadFloor);
            findings.Add($"Průměrná rychlost čtení je pod očekáváním: {result.ReadSpeedMBps:F1} MiB/s (cílově alespoň {expectedReadFloor:F0} MiB/s).");
            score -= Math.Clamp(deficitRatio * 24d, 0d, 24d);
         }
      }

      if (smartaData != null && smartAfter != null)
      {
          var smartDeltaPenalty = ApplySmartDeltaAfterSanitization(smartaData, smartAfter, findings);
          score -= smartDeltaPenalty;
      }

      if(hasSmartContext && history.Count > 0)
      {
         var historyPenalty = ApplyHistoricalContext(history, result, findings);
         score -= historyPenalty;
      }
      else if(!hasSmartContext)
      {
         findings.Add("SMART data nejsou dostupná, hodnocení vychází pouze z průběhu samotného testu.");
      }

      score = Math.Clamp(score, 0d, 100d);

      var health = !result.Success
          ? HealthAssessment.Critical
          : result.ErrorsDetected == 0 && score >= 88
                  ? HealthAssessment.Excellent
                  : score >= 72
                      ? HealthAssessment.Good
                      : score >= 55
                          ? HealthAssessment.Fair
                          : HealthAssessment.Poor;

      var breakdown = new SurfaceScoreBreakdown
      {
         Score = score,
         Grade = !result.Success ? "F" : CalculateGrade(score),
         Health = health,
         Findings = findings
      };

      if(breakdown.Findings.Count == 0)
      {
         breakdown.Findings.Add("Sanitizace proběhla bez chyb a průběh výkonu byl stabilní.");
      }

      var assessed = smartaData == null ? breakdown : ApplySmartQuality(breakdown, smartaData);
      if (smartAfter != null)
         assessed = ApplySmartQuality(assessed, smartAfter);
      if (smartaData != null && smartAfter != null &&
          (PositiveKnownDelta(smartaData.ReallocatedSectorCount, smartAfter.ReallocatedSectorCount) > 0 ||
           PositiveKnownDelta(smartaData.PendingSectorCount, smartAfter.PendingSectorCount) > 0 ||
           PositiveKnownDelta(smartaData.UncorrectableErrorCount, smartAfter.UncorrectableErrorCount) > 0))
      {
         return new SurfaceScoreBreakdown
         {
            Score = Math.Min(assessed.Score, 59d),
            Grade = GetWorseGrade(assessed.Grade, "E"),
            Health = GetWorseHealth(assessed.Health, HealthAssessment.Poor),
            Findings = assessed.Findings.Distinct(StringComparer.Ordinal).ToList()
         };
      }
      return assessed;
   }

   private static double ApplySustainedDropPenalty(int? count, string phase, List<string> findings)
   {
      if(count is not > 0) return 0d;
      findings.Add($"Trvající lokální poklesy rychlosti během {phase}: {count}x (více než 30 % po dobu delší než 0,5 s aktivního I/O).");
      return Math.Min(24d, count.Value * 4d);
   }

   private static SpeedStabilityAnalysis AnalyzeSpeedStability(
       IReadOnlyList<SpeedSample> samples,
       string phaseLabel,
       bool isSolidState)
   {
      if(samples.Count < 8)
      {
         return new SpeedStabilityAnalysis(0, 0, 0d, 0d, 0d, []);
      }

      var ordered = samples
          .Where(s => s.SpeedMBps > 0)
          .OrderBy(s => s.ProgressPercent)
          .ToList();
      if(ordered.Count < 8)
      {
         return new SpeedStabilityAnalysis(0, 0, 0d, 0d, 0d, []);
      }

      var values = ordered.Select(s => s.SpeedMBps).ToArray();
      var findings = new List<string>();
      var significantDrops = 0;
      var criticalDrops = 0;
      var worstDropRatio = 0d;

      for(var i = 4; i < values.Length; i++)
      {
         var baseline = values.Skip(Math.Max(0, i - 4)).Take(4).Average();
         if(baseline <= 0)
         {
            continue;
         }

         var dropRatio = 1d - (values[i] / baseline);
         if(dropRatio >= SignificantSpeedDropRatio)
         {
            significantDrops++;
            worstDropRatio = Math.Max(worstDropRatio, dropRatio);
         }

         if(dropRatio >= CriticalSpeedDropRatio)
         {
            criticalDrops++;
         }
      }

      var variation = GetSpeedVariationCoefficient(ordered.Select(s => new SurfaceTestSample { ThroughputMbps = s.SpeedMBps }).ToArray());
      var penalty = 0d;

      if(significantDrops > 0)
      {
         findings.Add($"Byly detekovány výrazné propady rychlosti během {phaseLabel}: {significantDrops}x, nejhorší pokles {worstDropRatio:P0}.");
         penalty += Math.Min(isSolidState ? 26d : 18d, significantDrops * (isSolidState ? 4.5d : 3d));
      }

      if(criticalDrops > 0)
      {
         findings.Add($"Kritické propady rychlosti během {phaseLabel}: {criticalDrops}x. To může ukazovat na vážnou nestabilitu média nebo řadiče.");
         penalty += Math.Min(isSolidState ? 24d : 16d, criticalDrops * (isSolidState ? 8d : 5d));
      }

      var variationLimit = isSolidState ? 0.22d : 0.35d;
      if(variation > variationLimit)
      {
         findings.Add($"Průběh {phaseLabel} je nestabilní (CV {variation:P0}).");
         penalty += Math.Clamp((variation - variationLimit) * (isSolidState ? 110d : 70d), 0d, isSolidState ? 18d : 10d);
      }

      return new SpeedStabilityAnalysis(significantDrops, criticalDrops, worstDropRatio, variation, penalty, findings);
   }

   private static bool LooksLikeSolidState(SmartaData? smartaData)
   {
      if(smartaData == null)
      {
         return false;
      }

      var descriptor = string.Concat(smartaData.DeviceType, " ", smartaData.DeviceModel, " ", smartaData.FirmwareVersion);
      return descriptor.Contains("nvme", StringComparison.OrdinalIgnoreCase) ||
             descriptor.Contains("ssd", StringComparison.OrdinalIgnoreCase) ||
             smartaData.AvailableSpare.HasValue ||
             smartaData.PercentageUsed.HasValue ||
             smartaData.MediaErrors.HasValue;
   }

   private static double ApplyHistoricalContext(
       IReadOnlyList<PerformanceHistorySnapshot> history,
       SanitizationResult result,
       List<string> findings)
   {
      if(history.Count == 0)
      {
         return 0d;
      }

      var comparableHistory = history
          .Where(h => h.AverageWriteSpeedMBps > 0 && h.AverageReadSpeedMBps > 0)
          .ToList();
      if(comparableHistory.Count == 0)
      {
         return 0d;
      }

      var historicalWrite = comparableHistory.Average(h => h.AverageWriteSpeedMBps);
      var historicalRead = comparableHistory.Average(h => h.AverageReadSpeedMBps);
      var penalty = 0d;

      if(historicalWrite > 0 && result.WriteSpeedMBps > 0)
      {
         var dropRatio = 1d - (result.WriteSpeedMBps / historicalWrite);
         if(dropRatio > 0.30d)
         {
            findings.Add($"Aktuální zápis je výrazně pomalejší než historie disku: {result.WriteSpeedMBps:F1} MiB/s vs. historicky {historicalWrite:F1} MiB/s.");
            penalty += Math.Clamp((dropRatio - 0.30d) * 40d, 0d, 14d);
         }
      }

      if(historicalRead > 0 && result.ReadSpeedMBps > 0)
      {
         var dropRatio = 1d - (result.ReadSpeedMBps / historicalRead);
         if(dropRatio > 0.30d)
         {
            findings.Add($"Aktuální čtení je výrazně pomalejší než historie disku: {result.ReadSpeedMBps:F1} MiB/s vs. historicky {historicalRead:F1} MiB/s.");
            penalty += Math.Clamp((dropRatio - 0.30d) * 34d, 0d, 12d);
         }
      }

      var degradedHistory = comparableHistory.Count(h => GradeSeverity(h.Grade) >= GradeSeverity("D"));
      if(degradedHistory >= 2)
      {
         findings.Add($"Historie disku obsahuje {degradedHistory} slabší výsledky (D nebo horší), což zvyšuje riziko dlouhodobé degradace.");
         penalty += Math.Min(10d, degradedHistory * 2.5d);
      }

      return penalty;
   }

   private async Task<List<PerformanceHistorySnapshot>> LoadRecentPerformanceHistoryAsync(int diskCardId, CancellationToken cancellationToken)
   {
      return await _dbContext.TestSessions
          .AsNoTracking()
          .Where(t => t.DiskCardId == diskCardId && t.Status == TestStatus.Completed)
          .OrderByDescending(t => t.StartedAt)
          .Take(6)
          .Select(t => new PerformanceHistorySnapshot(
              t.AverageWriteSpeedMBps,
              t.AverageReadSpeedMBps,
              t.MaxWriteSpeedMBps,
              t.MaxReadSpeedMBps,
              t.Score,
              t.Grade,
              t.StartedAt))
          .ToListAsync(cancellationToken);
   }

   private async Task<int?> LoadPreviousReallocationCountAsync(int cardId, SmartaData current, CancellationToken ct)
   {
      if (!current.IsSmartAvailable || current.IsDiagnosticInvalid ||
          !DriveIdentityResolver.IsReliableSerialNumber(current.SerialNumber))
         return null;
      var candidates = await _dbContext.TestSessions.AsNoTracking()
         .Where(s => s.DiskCardId == cardId && s.Status == TestStatus.Completed &&
            (s.SmartAfterJson != null ||
             ((s.TestType == TestType.SmartShort || s.TestType == TestType.SmartExtended ||
               s.TestType == TestType.SmartConveyance) && s.SmartBeforeJson != null)))
         .OrderByDescending(s => s.StartedAt).Take(10)
         .Select(s => s.SmartAfterJson ?? s.SmartBeforeJson)
         .ToListAsync(ct);
      foreach (var json in candidates)
      {
         if (string.IsNullOrWhiteSpace(json)) continue;
         try
         {
            var previous = System.Text.Json.JsonSerializer.Deserialize<SmartaData>(json);
            if (previous is { IsSmartAvailable: true, IsDiagnosticInvalid: false, ReallocatedSectorCount: not null } &&
                DriveIdentityResolver.NormalizeSerial(previous.SerialNumber) ==
                    DriveIdentityResolver.NormalizeSerial(current.SerialNumber) &&
                (!previous.PowerOnHours.HasValue || !current.PowerOnHours.HasValue ||
                 previous.PowerOnHours.Value <= current.PowerOnHours.Value))
               return previous.ReallocatedSectorCount;
         }
         catch (System.Text.Json.JsonException) { }
      }
      return null;
   }

   private SurfaceScoreBreakdown ApplySmartQuality(SurfaceScoreBreakdown breakdown, SmartaData? smartaData)
   {
      if(smartaData == null)
      {
         return breakdown;
      }

      var findings = new List<string>(breakdown.Findings);
      var smartRating = _qualityCalculator.CalculateQuality(smartaData);
      if(smartRating == null)
      {
         // No gradable SMART data — keep the surface-test result untouched.
         return breakdown;
      }

      var score = Math.Min(breakdown.Score, smartRating.Score);
      var grade = breakdown.Grade;
      var health = breakdown.Health;

      foreach(var warning in smartRating.Warnings.Distinct(StringComparer.Ordinal))
      {
         findings.Add($"SMART: {warning}");
      }
      foreach(var reason in smartRating.GradeCeilingReasons.Distinct(StringComparer.Ordinal))
      {
         findings.Add($"SMART: {reason}");
      }

      if(HasSmartFailure(smartaData))
      {
         findings.Add("SMART hlásí selhání disku. Výsledná známka je degradována na F.");
         return new SurfaceScoreBreakdown
         {
            Score = Math.Min(score, 49d),
            Grade = "F",
            Health = HealthAssessment.Critical,
            Findings = findings
         };
      }

      grade = GetWorseGrade(grade, smartRating.Grade.ToString());
      health = GetWorseHealth(health, MapHealthAssessment(grade));

      if(HasSmartPrefail(smartaData))
      {
         findings.Add("Byl detekován závažný SMART pre-fail stav. Výsledná známka je degradována maximálně na E.");
         grade = GetWorseGrade(grade, "E");
         score = Math.Min(score, 59d);
         health = GetWorseHealth(health, HealthAssessment.Poor);
      }

      return new SurfaceScoreBreakdown
      {
         Score = score,
         Grade = grade,
         Health = health,
         Findings = findings
      };
   }

   private static void ReactivateCardForTesting(DiskCard card)
   {
      if(!card.IsArchived)
      {
         return;
      }

      card.IsArchived = false;
      card.ArchiveReason = null;
   }

   private static void ApplySmartSnapshot(TestSession session, SmartaData? smartaData)
   {
      if(smartaData == null)
      {
         return;
      }

      session.SmartBefore = smartaData;

      if(smartaData.Temperature is > 0)
      {
         session.StartTemperature ??= smartaData.Temperature.Value;
         session.MaxTemperature = Math.Max(session.MaxTemperature ?? smartaData.Temperature.Value, smartaData.Temperature.Value);
         session.AverageTemperature ??= smartaData.Temperature.Value;
      }

      AddSmartAttributeChange(session, 5, "Reallocated Sector Count", smartaData.ReallocatedSectorCount);
      AddSmartAttributeChange(session, 197, "Current Pending Sector Count", smartaData.PendingSectorCount);
      AddSmartAttributeChange(session, 198, "Uncorrectable Sector Count", smartaData.UncorrectableErrorCount);
      AddSmartAttributeChange(session, 9, "Power-On Hours", smartaData.PowerOnHours);

      if(smartaData.PowerCycleCount > 0)
      {
         AddSmartAttributeChange(session, 12, "Power Cycle Count", smartaData.PowerCycleCount);
      }

      AddSmartAttributeChange(session, 177, "Wear Leveling Count", smartaData.WearLevelingCount);
      AddSmartAttributeChange(session, 232, "Available Spare", smartaData.AvailableSpare);
      AddSmartAttributeChange(session, 233, "Percentage Used", smartaData.PercentageUsed);
      AddSmartAttributeChange(session, 187, "Media Errors", smartaData.MediaErrors);
   }

   private static void AddSmartAttributeChange(TestSession session, int attributeId, string attributeName, int? value)
   {
      if(!value.HasValue || session.SmartChanges.Any(c => c.AttributeId == attributeId))
      {
         return;
      }

      session.SmartChanges.Add(new SmartAttributeChange
      {
         AttributeId = attributeId,
         AttributeName = attributeName,
         ValueBefore = value.Value,
         ValueAfter = value.Value,
         Change = 0
      });
   }

   private static bool HasReliableSerialNumber(string? serialNumber)
   {
      return DriveIdentityResolver.IsReliableSerialNumber(serialNumber);
   }

   private static string GetPreferredSerialNumber(CoreDriveInfo drive, SmartaData? smartaData)
   {
      if(HasReliableSerialNumber(smartaData?.SerialNumber))
      {
         return DriveIdentityResolver.NormalizeSerial(smartaData!.SerialNumber);
      }

      if(HasReliableSerialNumber(drive.SerialNumber))
      {
         return DriveIdentityResolver.NormalizeSerial(drive.SerialNumber);
      }

      return string.Empty;
   }

   private static string GetPreferredModelName(CoreDriveInfo drive, SmartaData? smartaData)
   {
      if(!string.IsNullOrWhiteSpace(smartaData?.DeviceModel))
      {
         return smartaData.DeviceModel.Trim();
      }

      return drive.Name ?? "Unknown";
   }

   private static string GetPreferredFirmwareVersion(CoreDriveInfo drive, SmartaData? smartaData)
   {
      if(!string.IsNullOrWhiteSpace(smartaData?.FirmwareVersion))
      {
         return smartaData.FirmwareVersion.Trim();
      }

      return drive.FirmwareVersion ?? string.Empty;
   }

   private static string BuildIdentityKey(CoreDriveInfo drive, SmartaData? smartaData)
   {
      return DriveIdentityResolver.BuildIdentityKey(
          drive.Path,
          GetPreferredSerialNumber(drive, smartaData),
          GetPreferredModelName(drive, smartaData),
          GetPreferredFirmwareVersion(drive, smartaData));
   }

   private static bool HasSmartFailure(SmartaData smartaData)
   {
      if(QualityCalculator.IsHistoricalTemperatureOnlyFailure(smartaData))
      {
         return false;
      }

      return smartaData.Attributes.Any(a => !a.IsOk && !string.IsNullOrWhiteSpace(a.WhenFailed));
   }

   private static bool HasSmartPrefail(SmartaData smartaData)
   {
      return !smartaData.IsHealthy ||
             smartaData.ReallocatedSectorCount is >= QualityCalculator.ReallocationWarningLimit ||
             smartaData.PendingSectorCount is > 0 ||
             smartaData.UncorrectableErrorCount is > 0 ||
             smartaData.MediaErrors is > 0 ||
             smartaData.AvailableSpare is < 10 ||
             smartaData.PercentageUsed is > 90;
   }

   private static HealthAssessment GetWorseHealth(HealthAssessment current, HealthAssessment candidate)
   {
      return Severity(candidate) > Severity(current) ? candidate : current;
   }

   internal static string GetWorseGrade(string first, string second)
   {
      return GradeSeverity(NormalizeGrade(first)) >= GradeSeverity(NormalizeGrade(second)) ? first : second;
   }

   private static int GradeSeverity(string grade)
   {
      return NormalizeGrade(grade) switch
      {
         "F" => 6,
         "E" => 5,
         "D" => 4,
         "C" => 3,
         "B" => 2,
         _ => 1
      };
   }

   private static string NormalizeGrade(string? grade)
   {
      return string.IsNullOrWhiteSpace(grade) ? "F" : grade.Trim().ToUpperInvariant();
   }

   private static int Severity(HealthAssessment assessment)
   {
      return assessment switch
      {
         HealthAssessment.Critical => 5,
         HealthAssessment.Poor => 4,
         HealthAssessment.Fair => 3,
         HealthAssessment.Good => 2,
         HealthAssessment.Excellent => 1,
         _ => 0
      };
   }

   private static string DetermineDiskType(CoreDriveInfo drive, SmartaData? smartaData = null)
   {
      var declared = drive.IsRotational == true || drive.IsSolidState == false ? "HDD" :
          drive.IsSolidState == true ? "SSD" : "Unknown";
      return DrivePerformanceProfile.ResolveMedia(declared,
          string.Concat(drive.Model, " ", drive.Name), DetermineInterfaceType(drive), smartaData);
   }

   private static string DetermineInterfaceType(CoreDriveInfo drive)
   {
      if(!string.IsNullOrWhiteSpace(drive.Interface) &&
         !string.Equals(drive.Interface, "Unknown", StringComparison.OrdinalIgnoreCase))
         return drive.Interface;
      if(drive.Path.Contains("nvme", StringComparison.OrdinalIgnoreCase))
         return "NVMe";
      if(!string.Equals(drive.BusType.ToString(), "Unknown", StringComparison.OrdinalIgnoreCase))
         return drive.BusType.ToString();
      return drive.IsRemovable ? "USB" : "Unknown";
   }

   private static int PositiveKnownDelta(int? before, int? after) =>
       before.HasValue && after.HasValue && after.Value > before.Value ? after.Value - before.Value : 0;

   private static double ApplySmartDeltaAfterSanitization(SmartaData smartBefore, SmartaData smartAfter, List<string> findings)
   {
        var penalty = 0d;

        var reallocatedDelta = PositiveKnownDelta(smartBefore.ReallocatedSectorCount, smartAfter.ReallocatedSectorCount);
        if (reallocatedDelta > 0)
        {
            findings.Add($"Po kompletním přepisu narostl počet realokovaných sektorů o {reallocatedDelta}. To je silný signál degradace povrchu.");
            penalty += Math.Min(28d, reallocatedDelta * 6d);
        }

        var pendingDelta = PositiveKnownDelta(smartBefore.PendingSectorCount, smartAfter.PendingSectorCount);
        if (pendingDelta > 0)
        {
            findings.Add($"Po testu narostl počet pending sektorů o {pendingDelta}. Disk může mít nestabilní nebo obtížně čitelné oblasti.");
            penalty += Math.Min(24d, pendingDelta * 5d);
        }

        var uncorrectableDelta = PositiveKnownDelta(smartBefore.UncorrectableErrorCount, smartAfter.UncorrectableErrorCount);
        if (uncorrectableDelta > 0)
        {
            findings.Add($"Po testu narostl počet neopravených chyb o {uncorrectableDelta}. To ukazuje na vážný problém média.");
            penalty += Math.Min(26d, uncorrectableDelta * 6d);
        }

        return penalty;
    }

    private static double ApplySanitizationDiagnostics(SanitizationResult result, List<string> findings, bool driveLooksSolidState)
    {
        var penalty = 0d;

        var startupRetries = result.ErrorDetails.Count(e => string.Equals(e.Phase, "StartupHandshake", StringComparison.Ordinal));
        if (startupRetries > 0)
        {
            findings.Add($"Start testu vyžadoval {startupRetries} retry handshake po odpojení svazků. To může ukazovat na pomalou re-enumeraci zařízení ve Windows.");
            penalty += Math.Min(12d, startupRetries * 2d);
        }

        var usbRetries = result.ErrorDetails.Count(e => string.Equals(e.ErrorCode, "USB_COMM_RETRY", StringComparison.Ordinal));
        if (usbRetries > 0)
        {
            findings.Add($"Během testu byly zachyceny výpadky USB komunikace ({usbRetries}x). To může ukazovat na nestabilní USB bridge, kabel nebo napájení.");
            penalty += Math.Min(14d, usbRetries * 2.5d);
        }

        if (driveLooksSolidState && usbRetries > 0)
        {
            findings.Add("U SSD přes USB je část nestability pravděpodobně ovlivněna bridge vrstvou, nejen médiem.");
        }

        return penalty;
    }

    private static double ApplySsdCacheCollapseAnalysis(IReadOnlyList<SpeedSample> writeSamples, List<string> findings)
    {
        if (writeSamples.Count < 10)
        {
            return 0d;
        }

        var ordered = writeSamples
            .Where(s => s.SpeedMBps > 0)
            .OrderBy(s => s.ProgressPercent)
            .ToList();
        if (ordered.Count < 10)
        {
            return 0d;
        }

        var head = ordered.Take(Math.Max(4, ordered.Count / 5)).ToList();
        var tail = ordered.Skip(Math.Max(0, ordered.Count - Math.Max(4, ordered.Count / 4))).ToList();
        var headAvg = head.Average(s => s.SpeedMBps);
        var tailAvg = tail.Average(s => s.SpeedMBps);
        if (headAvg <= 0 || tailAvg <= 0)
        {
            return 0d;
        }

        var dropRatio = 1d - (tailAvg / headAvg);
        if (dropRatio < 0.45d)
        {
            return 0d;
        }

        findings.Add($"Pravděpodobné vyčerpání cache SSD: dlouhodobý pokles zápisu z {headAvg:F1} na {tailAvg:F1} MiB/s ({dropRatio:P0}).");
        return Math.Clamp((dropRatio - 0.45d) * 28d, 0d, 14d);
    }
}