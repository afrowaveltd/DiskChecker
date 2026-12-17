using System;
using System.Linq;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DiskChecker.Tests;

public class SchemaCompatibilityPatcherTests
{
    [Fact]
    public void Apply_MigratesLegacyNotNullSurfaceSampleTemperatureToNullableAndPreservesData()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE Tests (Id TEXT NOT NULL PRIMARY KEY);
                CREATE TABLE SurfaceTestSamples (
                    Id TEXT NOT NULL PRIMARY KEY,
                    TestId TEXT NOT NULL,
                    ThroughputMbps REAL NOT NULL,
                    Temperature INTEGER NOT NULL,
                    ErrorCount INTEGER NOT NULL,
                    BytesProcessed INTEGER NOT NULL,
                    OffsetBytes INTEGER NOT NULL,
                    BlockSizeBytes INTEGER NOT NULL,
                    TimestampUtc TEXT NULL,
                    CONSTRAINT FK_SurfaceTestSamples_Tests_TestId FOREIGN KEY (TestId) REFERENCES Tests (Id) ON DELETE CASCADE
                );
                CREATE INDEX IX_SurfaceTestSamples_TestId ON SurfaceTestSamples (TestId);
                INSERT INTO Tests (Id) VALUES ('test-1');
                INSERT INTO SurfaceTestSamples
                    (Id, TestId, ThroughputMbps, Temperature, ErrorCount, BytesProcessed, OffsetBytes, BlockSizeBytes, TimestampUtc)
                VALUES ('sample-1', 'test-1', 120.5, 35, 0, 100, 0, 4096, NULL);
                """;
            command.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite(connection)
            .Options;
        using (var context = new DiskCheckerDbContext(options))
        {
            SchemaCompatibilityPatcher.Apply(context);
        }

        using (var nullability = connection.CreateCommand())
        {
            nullability.CommandText = "SELECT \"notnull\" FROM pragma_table_info('SurfaceTestSamples') WHERE name = 'Temperature';";
            Assert.Equal(0L, Convert.ToInt64(nullability.ExecuteScalar()));
        }

        using (var row = connection.CreateCommand())
        {
            row.CommandText = "SELECT Temperature, ThroughputMbps FROM SurfaceTestSamples WHERE Id = 'sample-1';";
            using var reader = row.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(35L, reader.GetInt64(0));
            Assert.Equal(120.5, reader.GetDouble(1));
        }

        using (var index = connection.CreateCommand())
        {
            index.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_SurfaceTestSamples_TestId';";
            Assert.Equal(1L, Convert.ToInt64(index.ExecuteScalar()));
        }

        using (var nullableInsert = connection.CreateCommand())
        {
            nullableInsert.CommandText = """
                INSERT INTO SurfaceTestSamples
                    (Id, TestId, ThroughputMbps, Temperature, ErrorCount, BytesProcessed, OffsetBytes, BlockSizeBytes, TimestampUtc)
                VALUES ('sample-2', 'test-1', 95.0, NULL, 0, 100, 0, 4096, NULL);
                """;
            Assert.Equal(1, nullableInsert.ExecuteNonQuery());
        }
    }

    [Fact]
    public void Apply_AddsIsStalledToExistingSpeedSampleTables()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE TestSessions (Id INTEGER NOT NULL PRIMARY KEY);
                CREATE TABLE TestSessions_WriteSamples (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    TestSessionId INTEGER NOT NULL,
                    Timestamp TEXT NOT NULL,
                    SpeedMBps REAL NOT NULL,
                    ProgressPercent REAL NOT NULL,
                    BytesProcessed INTEGER NOT NULL
                );
                CREATE TABLE TestSessions_ReadSamples (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    TestSessionId INTEGER NOT NULL,
                    Timestamp TEXT NOT NULL,
                    SpeedMBps REAL NOT NULL,
                    ProgressPercent REAL NOT NULL,
                    BytesProcessed INTEGER NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite(connection)
            .Options;

        using (var context = new DiskCheckerDbContext(options))
        {
            SchemaCompatibilityPatcher.Apply(context);
        }

        using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = """
            SELECT COUNT(*)
            FROM pragma_table_info('TestSessions_WriteSamples')
            WHERE name = 'IsStalled'
            UNION ALL
            SELECT COUNT(*)
            FROM pragma_table_info('TestSessions_ReadSamples')
            WHERE name = 'IsStalled';
            """;

        using var reader = verifyCommand.ExecuteReader();
        var counts = new System.Collections.Generic.List<long>();
        while (reader.Read())
        {
            counts.Add(reader.GetInt64(0));
        }

        Assert.Equal(new long[] { 1, 1 }, counts);
    }

    [Fact]
    public async Task RepositorySpeedSampleLoad_WorksWithoutIsStalledColumn()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE TestSessions_WriteSamples (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    TestSessionId INTEGER NOT NULL,
                    ProgressPercent REAL NOT NULL,
                    SpeedMBps REAL NOT NULL
                );
                CREATE TABLE TestSessions_ReadSamples (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    TestSessionId INTEGER NOT NULL,
                    ProgressPercent REAL NOT NULL,
                    SpeedMBps REAL NOT NULL
                );
                INSERT INTO TestSessions_WriteSamples (TestSessionId, ProgressPercent, SpeedMBps) VALUES (42, 10, 123.4);
                INSERT INTO TestSessions_ReadSamples (TestSessionId, ProgressPercent, SpeedMBps) VALUES (42, 20, 234.5);
                """;
            command.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var context = new DiskCheckerDbContext(options);
        var repository = new DiskCardRepository(context);

        var (writeSamples, readSamples) = await repository.GetSpeedSampleSeriesAsync(42);

        Assert.Single(writeSamples);
        Assert.Single(readSamples);
        Assert.False(writeSamples.Single().IsStalled);
        Assert.False(readSamples.Single().IsStalled);
    }

    [Fact]
    public async Task RepositorySpeedSampleLoad_ReadsIsStalledWhenColumnExists()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE TestSessions_WriteSamples (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    TestSessionId INTEGER NOT NULL,
                    ProgressPercent REAL NOT NULL,
                    SpeedMBps REAL NOT NULL,
                    IsStalled INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE TestSessions_ReadSamples (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    TestSessionId INTEGER NOT NULL,
                    ProgressPercent REAL NOT NULL,
                    SpeedMBps REAL NOT NULL,
                    IsStalled INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO TestSessions_WriteSamples (TestSessionId, ProgressPercent, SpeedMBps, IsStalled) VALUES (42, 10, 123.4, 1);
                INSERT INTO TestSessions_ReadSamples (TestSessionId, ProgressPercent, SpeedMBps, IsStalled) VALUES (42, 20, 234.5, 0);
                """;
            command.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var context = new DiskCheckerDbContext(options);
        var repository = new DiskCardRepository(context);

        var (writeSamples, readSamples) = await repository.GetSpeedSampleSeriesAsync(42);

        Assert.True(writeSamples.Single().IsStalled);
        Assert.False(readSamples.Single().IsStalled);
    }
}
