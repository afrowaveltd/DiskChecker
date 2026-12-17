using System;
using System.IO;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SurfaceScoringConsistencyTests
{
    private static DiskCardTestService CreateCardService(DiskCheckerDbContext db) =>
        new(db, Substitute.For<IQualityCalculator>(), NullLogger<DiskCardTestService>.Instance,
            Substitute.For<ICertificateGenerator>());

    [Fact]
    public async Task WriteVerifySplitUsesSamplePhaseInsteadOfHalfCount()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dc-surface-phase-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False").Options;
        try
        {
            await using var db = new DiskCheckerDbContext(options);
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var service = CreateCardService(db);
            var drive = new CoreDriveInfo
            {
                Path = "/dev/sdz", Name = "Phase Drive", SerialNumber = "SYNTH-PHASE-001",
                TotalSize = 10_000_000, FileSystem = "ext4"
            };
            var result = new SurfaceTestResult
            {
                TestId = Guid.NewGuid().ToString(),
                Operation = SurfaceTestOperation.WritePattern,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                CompletedAtUtc = DateTime.UtcNow,
                DriveModel = drive.Name,
                DriveSerialNumber = drive.SerialNumber,
                DriveTotalBytes = drive.TotalSize,
                AverageSpeedMbps = 100,
                TotalBytesTested = 10_000_000,
                Samples = new()
                {
                    new SurfaceTestSample { ThroughputMbps = 100, Phase = "Write", ProgressPercent = 10, TimestampUtc = DateTime.UtcNow, Elapsed = TimeSpan.FromSeconds(1) },
                    new SurfaceTestSample { ThroughputMbps = 100, Phase = "Write", ProgressPercent = 20, TimestampUtc = DateTime.UtcNow, Elapsed = TimeSpan.FromSeconds(2) },
                    new SurfaceTestSample { ThroughputMbps = 100, Phase = "Read", ProgressPercent = 80, TimestampUtc = DateTime.UtcNow, Elapsed = TimeSpan.FromSeconds(3) }
                }
            };
            var card = await service.GetOrCreateCardAsync(drive, null, TestContext.Current.CancellationToken);

            var session = await service.SaveSurfaceTestAsync(card, result, null, TestContext.Current.CancellationToken);

            Assert.Equal(2, session.WriteSamples.Count);
            Assert.Single(session.ReadSamples);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task CardSaveFailureThrowsAndRollsBackLegacyRecord()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dc-surface-rollback-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False").Options;
        try
        {
            await using var db = new DiskCheckerDbContext(options);
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_test_sessions BEFORE INSERT ON TestSessions BEGIN SELECT RAISE(ABORT, 'injected session failure'); END;",
                TestContext.Current.CancellationToken);
            var cardService = CreateCardService(db);
            var persistence = new SurfaceTestPersistenceService(db, cardService);
            var drive = new CoreDriveInfo
            {
                Path = "/dev/sdz", Name = "Rollback Drive", SerialNumber = "SYNTH-ROLLBACK-001",
                TotalSize = 10_000_000, FileSystem = "ext4"
            };
            var result = new SurfaceTestResult
            {
                TestId = Guid.NewGuid().ToString(),
                Operation = SurfaceTestOperation.ReadOnly,
                FullDiskRead = true,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                CompletedAtUtc = DateTime.UtcNow,
                DriveModel = drive.Name,
                DriveSerialNumber = drive.SerialNumber,
                DriveTotalBytes = drive.TotalSize,
                AverageSpeedMbps = 100,
                TotalBytesTested = 10_000_000,
                Samples = new()
                {
                    new SurfaceTestSample { ThroughputMbps = 100, Phase = "Read", ProgressPercent = 50, TimestampUtc = DateTime.UtcNow, Elapsed = TimeSpan.FromSeconds(1) }
                }
            };

            await Assert.ThrowsAnyAsync<Exception>(() =>
                persistence.SaveAsync(result, drive, TestContext.Current.CancellationToken));

            Assert.Equal(0, await db.Tests.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await db.TestSessions.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task LegacySurfaceRecord_AndCardSession_ReceiveSameScoreAndGrade()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dc-surface-score-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False").Options;
        try
        {
            await using var db = new DiskCheckerDbContext(options);
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var cardService = CreateCardService(db);
            var persistence = new SurfaceTestPersistenceService(db, cardService);
            var drive = new CoreDriveInfo
            {
                Path = "/dev/sdz",
                Name = "Test Drive",
                SerialNumber = "SYNTH-SURFACE-001",
                TotalSize = 100_000_000,
                FileSystem = "ext4"
            };
            var result = new SurfaceTestResult
            {
                TestId = Guid.NewGuid().ToString(),
                Operation = SurfaceTestOperation.ReadOnly,
                FullDiskRead = true,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                CompletedAtUtc = DateTime.UtcNow,
                DriveModel = "Test Drive",
                DriveSerialNumber = "SYNTH-SURFACE-001",
                DriveTotalBytes = drive.TotalSize,
                ErrorCount = 2,
                AverageSpeedMbps = 85,
                PeakSpeedMbps = 110,
                MinSpeedMbps = 60,
                TotalBytesTested = 100_000_000,
                CurrentTemperatureCelsius = 41,
                Samples = new()
                {
                    new SurfaceTestSample { OffsetBytes = 0, BlockSizeBytes = 4096, ThroughputMbps = 90, Elapsed = TimeSpan.FromSeconds(1), ProgressPercent = 10, TimestampUtc = DateTime.UtcNow, Phase = "Read" },
                    new SurfaceTestSample { OffsetBytes = 50_000_000, BlockSizeBytes = 4096, ThroughputMbps = 80, Elapsed = TimeSpan.FromSeconds(2), ProgressPercent = 60, TimestampUtc = DateTime.UtcNow, Phase = "Read" }
                }
            };

            await persistence.SaveAsync(result, drive, TestContext.Current.CancellationToken);

            var legacy = await db.Tests.AsNoTracking().Include(t => t.SurfaceSamples).SingleAsync(TestContext.Current.CancellationToken);
            var session = await db.TestSessions.AsNoTracking().Include(s => s.WriteSamples).Include(s => s.ReadSamples).SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(session.Grade, legacy.Grade);
            Assert.Equal(session.Score, legacy.Score, 3);
            Assert.Equal(2, legacy.Errors);
            Assert.Equal(2, legacy.SurfaceSamples.Count);
            Assert.Empty(session.WriteSamples);
            Assert.Empty(session.ReadSamples);
            Assert.Empty(session.TemperatureSamples);

            db.ChangeTracker.Clear();
            var repository = new DiskCardRepository(db);
            var (writes, reads) = await repository.GetSpeedSampleSeriesAsync(session.Id);
            Assert.Empty(writes);
            Assert.Collection(reads,
                first => { Assert.Equal(90, first.SpeedMBps); Assert.Equal(10, first.ProgressPercent); },
                last => { Assert.Equal(80, last.SpeedMBps); Assert.Equal(60, last.ProgressPercent); });
            var temperatures = await repository.GetTemperatureSampleSeriesAsync(session.Id);
            Assert.Equal(2, temperatures.Count);
            Assert.All(temperatures, sample => Assert.Equal(41, sample.TemperatureCelsius));
            var preview = await repository.GetSpeedSampleSeriesDownsampledAsync(
                session.Id, 1, TestContext.Current.CancellationToken);
            Assert.Single(preview.ReadSamples);
            Assert.Single(await repository.GetTemperatureSampleSeriesDownsampledAsync(
                session.Id, 1, TestContext.Current.CancellationToken));
            Assert.Equal(legacy.Id, session.SessionId);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}
