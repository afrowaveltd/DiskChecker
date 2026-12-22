using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.Application.Services;

/// <summary>
/// Persists surface test results into the database.
/// </summary>
public class SurfaceTestPersistenceService
{
   private const string SurfaceTestType = "SurfaceTest";
   private readonly DiskCheckerDbContext _dbContext;
   private readonly DiskCardTestService _cardTestService;

   /// <summary>
   /// Initializes a new instance of the <see cref="SurfaceTestPersistenceService"/> class.
   /// </summary>
   /// <param name="dbContext">Database context for persistence.</param>
   /// <param name="cardTestService">Service for saving to disk cards.</param>
   public SurfaceTestPersistenceService(DiskCheckerDbContext dbContext, DiskCardTestService cardTestService)
   {
      _dbContext = dbContext;
      _cardTestService = cardTestService;
   }

   /// <summary>
   /// Saves the provided surface test result.
   /// </summary>
   /// <param name="result">Surface test result to persist.</param>
   /// <param name="drive">Drive information from the request.</param>
   /// <param name="cancellationToken">Token to cancel the operation.</param>
   /// <returns>The persisted test identifier.</returns>
   public async Task<Guid> SaveAsync(SurfaceTestResult result, CoreDriveInfo drive, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(result);
      ArgumentNullException.ThrowIfNull(drive);

      var testDate = result.CompletedAtUtc == default ? DateTime.UtcNow : result.CompletedAtUtc;
      var serialKey = DriveIdentityResolver.BuildIdentityKey(
          drive.Path,
          result.DriveSerialNumber,
          result.DriveModel ?? drive.Name,
          null);

      var driveRecord = await _dbContext.Drives
          .SingleOrDefaultAsync(d => d.SerialNumber == serialKey, cancellationToken);

      if(driveRecord == null)
      {
         driveRecord = new DriveRecord
         {
            Id = Guid.NewGuid(),
            Path = drive.Path,
            Name = result.DriveModel ?? drive.Name,
            SerialNumber = serialKey,
            FirmwareVersion = string.Empty,
            FileSystem = drive.FileSystem,
            TotalSize = result.DriveTotalBytes > 0 ? result.DriveTotalBytes : drive.TotalSize,
            FreeSpace = drive.FreeSpace,
            FirstSeen = testDate,
            LastSeen = testDate,
            TotalTests = 0
         };

         _dbContext.Drives.Add(driveRecord);
      }
      else
      {
         driveRecord.Path = drive.Path;
         driveRecord.Name = result.DriveModel ?? drive.Name;
         driveRecord.FileSystem = drive.FileSystem;
         driveRecord.TotalSize = result.DriveTotalBytes > 0 ? result.DriveTotalBytes : drive.TotalSize;
         driveRecord.FreeSpace = drive.FreeSpace;
         driveRecord.LastSeen = testDate;
      }

      driveRecord.TotalTests += 1;

      // Calculate test rating based on results using the same authoritative scoring
      // as the disk-card path (BuildCombinedSurfaceScoreBreakdown).
      var breakdown = _cardTestService.EvaluateSurfaceScore(result);
      var grade = Enum.TryParse<QualityGrade>(breakdown.Grade, ignoreCase: true, out var parsedGrade)
         ? parsedGrade
         : QualityGrade.F;
      var score = breakdown.Score;

      // Match the exact session GUID. A disk and timestamp do not identify a run.
      result.TestId ??= Guid.NewGuid().ToString();
      var testRecord = new TestRecord
      {
         Id = Guid.Parse(result.TestId),
         DriveId = driveRecord.Id,
         TestDate = testDate,
         TestType = SurfaceTestType,
         AverageSpeed = result.AverageSpeedMbps,
         PeakSpeed = result.PeakSpeedMbps,
         MinSpeed = result.MinSpeedMbps,
         TotalBytesWritten = result.Operation == SurfaceTestOperation.ReadOnly ? 0 : result.TotalBytesTested,
         TotalBytesTested = result.TotalBytesTested,
         Errors = result.ErrorCount,
          Grade = grade.ToString(),
          Score = (int)score,
          CertificatePath = string.Empty,
          SurfaceProfile = result.Profile.ToString(),
          SurfaceOperation = result.Operation.ToString(),
          SurfaceTechnology = DriveTechnology.Unknown.ToString(),
         SecureErasePerformed = result.SecureErasePerformed,
         IsCompleted = result.CompletedAtUtc != default && result.ErrorCount == 0
      };

   var sequence = 0;
   foreach(var sample in result.Samples)
   {
      testRecord.SurfaceSamples.Add(new SurfaceTestSampleRecord
      {
         Id = Guid.NewGuid(),
         TestId = testRecord.Id,
         SequenceIndex = sequence++,
         Phase = DiskCardTestService.IsWriteSample(sample, result.Operation) ? "Write" : "Read",
         ProgressPercent = sample.ProgressPercent,
         ElapsedTicks = sample.Elapsed?.Ticks,
         OffsetBytes = sample.OffsetBytes,
         BlockSizeBytes = sample.BlockSizeBytes,
         ThroughputMbps = sample.ThroughputMbps,
         TimestampUtc = sample.TimestampUtc == default ? null : sample.TimestampUtc,
         ErrorCount = sample.ErrorCount,
         BytesProcessed = sample.OffsetBytes, // Use OffsetBytes as fallback
         Temperature = sample.TemperatureCelsius ?? result.CurrentTemperatureCelsius,
         Test = testRecord
      });
   }

   _dbContext.Tests.Add(testRecord);
   await using var transaction = _dbContext.Database.IsRelational()
      ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
      : null;
   try
   {
      await _dbContext.SaveChangesAsync(cancellationToken);

      var smartSnapshot = new SmartaData
      {
          SerialNumber = DriveIdentityResolver.NormalizeSerial(result.DriveSerialNumber),
          DeviceModel = result.DriveModel ?? drive.Name ?? string.Empty,
          FirmwareVersion = drive.FirmwareVersion ?? string.Empty
      };

      var card = await _cardTestService.GetOrCreateCardAsync(drive, smartSnapshot, cancellationToken);
      // The legacy TestRecord.SurfaceSamples collection is authoritative for this path;
      // do not store a second copy in TestSession.WriteSamples/ReadSamples/TemperatureSamples.
      await _cardTestService.SaveSurfaceTestAsync(card, result, smartSnapshot, null,
          persistSamplesInSession: false, cancellationToken);
      if (transaction != null)
         await transaction.CommitAsync(cancellationToken);
   }
   catch
   {
      if (transaction != null)
         await transaction.RollbackAsync(cancellationToken);
      throw;
   }

   return testRecord.Id;
}

}
