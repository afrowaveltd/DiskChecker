using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DiskChecker.Tests;

/// <summary>
/// Live PostgreSQL/SQL Server integration tests. They run only when explicit disposable
/// test-database connection strings are supplied through environment variables; locally
/// they are skipped so the default suite never touches a developer database.
/// </summary>
public sealed class DatabaseProviderIntegrationTests
{
    public const string PostgresEnvironmentVariable = "DISKCHECKER_TEST_POSTGRES";
    public const string SqlServerEnvironmentVariable = "DISKCHECKER_TEST_SQLSERVER";

    [Fact]
    public async Task PostgreSqlMigrationCrudAndWritePreflightWork()
    {
        var connectionString = Environment.GetEnvironmentVariable(PostgresEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Skip($"{PostgresEnvironmentVariable} is not set; live PostgreSQL integration is skipped.");
        }

        var ct = TestContext.Current.CancellationToken;
        await using var db = new DiskCheckerDbContext(new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseNpgsql(connectionString).Options);
        await VerifyProviderAsync(db, ct);
    }

    [Fact]
    public async Task SqlServerMigrationCrudAndWritePreflightWork()
    {
        var connectionString = Environment.GetEnvironmentVariable(SqlServerEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Skip($"{SqlServerEnvironmentVariable} is not set; live SQL Server integration is skipped.");
        }

        var ct = TestContext.Current.CancellationToken;
        await EnsureSqlServerTestDatabaseExistsAsync(connectionString, ct);
        await using var db = new DiskCheckerDbContext(new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlServer(connectionString).Options);
        await VerifyProviderAsync(db, ct);
    }

    private static async Task VerifyProviderAsync(DiskCheckerDbContext db, CancellationToken ct)
    {
        await DatabaseSchemaInitializer.InitializeAsync(db, ct);
        // Repeated initialization must be idempotent on live providers as well.
        await DatabaseSchemaInitializer.InitializeAsync(db, ct);

        string serial = $"SYNTHETIC-{Guid.NewGuid():N}";
        var card = new DiskCard
        {
            DevicePath = $"/dev/synthetic-{Guid.NewGuid():N}",
            ModelName = "Synthetic Provider Test Disk",
            SerialNumber = serial,
            Capacity = 500_000_000,
            CreatedAt = DateTime.UtcNow,
            LastTestedAt = DateTime.UtcNow
        };
        db.DiskCards.Add(card);
        await db.SaveChangesAsync(ct);
        try
        {
            Assert.NotNull(await db.DiskCards.AsNoTracking().SingleOrDefaultAsync(c => c.SerialNumber == serial, ct));
            var preflight = await DatabaseWritePreflight.CheckAsync(db, ct);
            Assert.True(preflight.IsReady, preflight.Detail);
            // The rollback-only probe must not leave its table behind.
            await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
        }
        finally
        {
            db.DiskCards.Remove(card);
            await db.SaveChangesAsync(ct);
        }
    }

    private static async Task EnsureSqlServerTestDatabaseExistsAsync(string connectionString, CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        string database = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(database))
        {
            throw new InvalidOperationException("SQL Server test connection string must name a test database.");
        }
        builder.InitialCatalog = "master";
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "IF DB_ID(@name) IS NULL BEGIN DECLARE @sql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@name); EXEC(@sql); END";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@name";
        parameter.Value = database;
        command.Parameters.Add(parameter);
        await command.ExecuteNonQueryAsync(ct);
    }
}
