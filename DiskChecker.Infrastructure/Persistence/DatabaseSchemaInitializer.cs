using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.Infrastructure.Persistence;

/// <summary>
/// Creates/upgrades the database through EF Core migrations. Existing SQLite databases
/// created by the legacy EnsureCreated path are upgraded by the compatibility patcher and
/// then marked as having the initial migration applied so future migrations continue normally.
/// </summary>
public static class DatabaseSchemaInitializer
{
    public const string InitialMigrationId = "20261217100421_InitialCreate";
    internal const string ChartMigrationId = "20261217145353_SurfaceChartMetadata";
    public const string ProductVersion = "10.0.9";

    public static void Initialize(DiskCheckerDbContext context) =>
        InitializeAsync(context).GetAwaiter().GetResult();

    public static async Task InitializeAsync(DiskCheckerDbContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // EF Core compares provider-specific models before applying migrations.
        // Borrow the application's connection without taking ownership of it.
        if (context.Database.IsNpgsql())
        {
            await using var postgres = new PostgreSqlMigrationContext(
                new DbContextOptionsBuilder<PostgreSqlMigrationContext>()
                    .UseNpgsql(context.Database.GetDbConnection()).Options);
            await postgres.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (context.Database.IsSqlServer())
        {
            await using var sqlServer = new SqlServerMigrationContext(
                new DbContextOptionsBuilder<SqlServerMigrationContext>()
                    .UseSqlServer(context.Database.GetDbConnection()).Options);
            await sqlServer.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!context.Database.IsSqlite())
        {
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var (hasAppTables, hasHistoryTable) = await InspectSqliteAsync(context, cancellationToken).ConfigureAwait(false);
        if (hasAppTables && !hasHistoryTable)
        {
            SchemaCompatibilityPatcher.Apply(context);
            await MarkInitialMigrationAppliedAsync(context, cancellationToken).ConfigureAwait(false);
        }

        await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        SchemaCompatibilityPatcher.Apply(context);
    }

    private static async Task<(bool HasAppTables, bool HasHistoryTable)> InspectSqliteAsync(
        DiskCheckerDbContext context, CancellationToken cancellationToken)
    {
        var connection = context.Database.GetDbConnection();
        bool openedByUs = connection.State != ConnectionState.Open;
        if (openedByUs)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool hasAppTables = await SqliteTableExistsAsync(connection, "DiskCards", cancellationToken).ConfigureAwait(false);
            bool hasHistory = await SqliteTableExistsAsync(connection, "__EFMigrationsHistory", cancellationToken).ConfigureAwait(false);
            return (hasAppTables, hasHistory);
        }
        finally
        {
            if (openedByUs)
                await connection.CloseAsync().ConfigureAwait(false);
        }
    }

    private static async Task<bool> SqliteTableExistsAsync(DbConnection connection, string tableName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@name";
        parameter.Value = tableName;
        command.Parameters.Add(parameter);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(result) > 0;
    }

    private static async Task MarkInitialMigrationAppliedAsync(DiskCheckerDbContext context, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);",
            cancellationToken).ConfigureAwait(false);
        // Newer EnsureCreated databases already have all four chart columns.
        // Older databases run the additive migration on the same startup.
        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT OR IGNORE INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            SELECT {0}, {1}
            UNION ALL
            SELECT {2}, {1}
            WHERE (SELECT COUNT(*) FROM pragma_table_info('SurfaceTestSamples')
                   WHERE name IN ('ElapsedTicks', 'Phase', 'ProgressPercent', 'SequenceIndex')) = 4;
            """,
            new object[] { InitialMigrationId, ProductVersion, ChartMigrationId },
            cancellationToken).ConfigureAwait(false);
    }
}
