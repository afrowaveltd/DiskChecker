using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace DiskChecker.Tests;

public sealed class DatabaseSchemaInitializerTests
{
    [Fact]
    public async Task FreshSqliteDatabaseIsCreatedByInitialMigration()
    {
        var ct = TestContext.Current.CancellationToken;
        string path = Path.Combine(Path.GetTempPath(), $"dc-migrate-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False").Options;
            await using var db = new DiskCheckerDbContext(options);

            await DatabaseSchemaInitializer.InitializeAsync(db, ct);

            var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
            Assert.Contains(DatabaseSchemaInitializer.InitialMigrationId, applied);
            Assert.Equal(0, await db.DiskCards.CountAsync(ct));
            Assert.Equal(0, await db.TestSessions.CountAsync(ct));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyEnsureCreatedSqliteDatabaseIsBaselinedWithoutDataLoss(bool alreadyHasChartColumns)
    {
        var ct = TestContext.Current.CancellationToken;
        string path = Path.Combine(Path.GetTempPath(), $"dc-migrate-legacy-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False").Options;
            Guid driveId = Guid.NewGuid();
            await using (var legacy = new DiskCheckerDbContext(options))
            {
                await legacy.Database.EnsureCreatedAsync(ct);
                if (!alreadyHasChartColumns)
                {
                    await legacy.Database.ExecuteSqlRawAsync("""
                        ALTER TABLE SurfaceTestSamples DROP COLUMN ElapsedTicks;
                        ALTER TABLE SurfaceTestSamples DROP COLUMN Phase;
                        ALTER TABLE SurfaceTestSamples DROP COLUMN ProgressPercent;
                        ALTER TABLE SurfaceTestSamples DROP COLUMN SequenceIndex;
                        """, ct);
                }
                legacy.Drives.Add(new DriveRecord
                {
                    Id = driveId, Path = "/dev/legacy", Name = "Legacy Disk",
                    SerialNumber = "LEGACY-MIGRATION-FIXTURE", FirstSeen = DateTime.UtcNow
                });
                await legacy.SaveChangesAsync(ct);
            }

            await using (var upgraded = new DiskCheckerDbContext(options))
            {
                await DatabaseSchemaInitializer.InitializeAsync(upgraded, ct);
                await DatabaseSchemaInitializer.InitializeAsync(upgraded, ct);
                var applied = (await upgraded.Database.GetAppliedMigrationsAsync(ct)).ToList();
                Assert.Contains(DatabaseSchemaInitializer.InitialMigrationId, applied);
                Assert.Contains(DatabaseSchemaInitializer.ChartMigrationId, applied);
                Assert.Empty(await upgraded.SurfaceTestSamples.AsNoTracking().ToListAsync(ct));
                Assert.True(await upgraded.Drives.AnyAsync(d => d.Id == driveId, ct));
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task PostgreSqlAndSqlServerMigrationScriptsUseProviderSpecificTypes()
    {
        await using var pg = new PostgreSqlMigrationContextFactory().CreateDbContext([]);
        await using var sql = new SqlServerMigrationContextFactory().CreateDbContext([]);

        Assert.False(pg.Database.HasPendingModelChanges());
        Assert.False(sql.Database.HasPendingModelChanges());
        string pgScript = pg.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Default);
        string sqlScript = sql.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Default);

        Assert.Contains("CREATE TABLE", pgScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE", sqlScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DiskCards", pgScript, StringComparison.Ordinal);
        Assert.Contains("DiskCards", sqlScript, StringComparison.Ordinal);
        Assert.DoesNotContain("AUTOINCREMENT", pgScript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AUTOINCREMENT", sqlScript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sqlite:", pgScript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sqlite:", sqlScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GENERATED BY DEFAULT AS IDENTITY", pgScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IDENTITY", sqlScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("character varying", pgScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nvarchar", sqlScript, StringComparison.OrdinalIgnoreCase);
    }
}
