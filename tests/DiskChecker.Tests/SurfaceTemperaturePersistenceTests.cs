using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SurfaceTemperaturePersistenceTests
{
    private static DiskCardTestService CreateCardService(DiskCheckerDbContext db) =>
        new(db, Substitute.For<IQualityCalculator>(), NullLogger<DiskCardTestService>.Instance,
            Substitute.For<ICertificateGenerator>());

    private static SurfaceTestResult Result(int? sampleTemperature, int? currentTemperature) => new()
    {
        TestId = Guid.NewGuid().ToString(),
        Operation = SurfaceTestOperation.ReadOnly,
        FullDiskRead = true,
        StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
        CompletedAtUtc = DateTime.UtcNow,
        DriveModel = "Temp Drive",
        DriveSerialNumber = "SYNTH-TEMP-001",
        DriveTotalBytes = 10_000_000,
        AverageSpeedMbps = 100,
        TotalBytesTested = 10_000_000,
        CurrentTemperatureCelsius = currentTemperature,
        Samples = new()
        {
            new SurfaceTestSample
            {
                ThroughputMbps = 100,
                Phase = "Read",
                ProgressPercent = 50,
                TimestampUtc = DateTime.UtcNow,
                TemperatureCelsius = sampleTemperature
            }
        }
    };

    private static async Task<string> RunAndReadTemperatureAsync(SurfaceTestResult result)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dc-surface-temp-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
                .UseSqlite($"Data Source={dbPath};Pooling=False").Options;
            await using var db = new DiskCheckerDbContext(options);
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var persistence = new SurfaceTestPersistenceService(db, CreateCardService(db));
            var drive = new CoreDriveInfo
            {
                Path = "/dev/sdz", Name = "Temp Drive", SerialNumber = "SYNTH-TEMP-001",
                TotalSize = 10_000_000, FileSystem = "ext4"
            };

            await persistence.SaveAsync(result, drive, TestContext.Current.CancellationToken);

            var samples = await db.SurfaceTestSamples.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
            return samples.Single().Temperature?.ToString() ?? "NULL";
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task MissingTemperatureIsStoredAsNullNotZero()
    {
        var stored = await RunAndReadTemperatureAsync(Result(sampleTemperature: null, currentTemperature: null));

        Assert.Equal("NULL", stored);
    }

    [Fact]
    public async Task SampleTemperatureTakesPrecedenceOverDriveLevelTemperature()
    {
        var stored = await RunAndReadTemperatureAsync(Result(sampleTemperature: 47, currentTemperature: 42));

        Assert.Equal("47", stored);
    }

    [Fact]
    public async Task MissingSampleTemperatureFallsBackToDriveLevelValueWhenMeasured()
    {
        var stored = await RunAndReadTemperatureAsync(Result(sampleTemperature: null, currentTemperature: 42));

        Assert.Equal("42", stored);
    }
}
