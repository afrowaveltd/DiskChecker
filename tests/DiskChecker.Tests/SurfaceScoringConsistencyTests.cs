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

            var legacy = await db.Tests.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            var session = await db.TestSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(session.Grade, legacy.Grade);
            Assert.Equal(session.Score, legacy.Score, 3);
            Assert.Equal(2, legacy.Errors);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}
