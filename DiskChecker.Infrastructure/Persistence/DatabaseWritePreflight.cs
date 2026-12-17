using System;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.Infrastructure.Persistence;

/// <summary>
/// The result of a non-destructive persistence preflight. A successful probe is
/// only a point-in-time check, not a guarantee against later I/O failures.
/// </summary>
public sealed record DatabaseWritePreflightResult(bool IsReady, string Detail);

/// <summary>
/// Proves the configured database provider can perform a real transactional write.
/// The schema and inserted row are rolled back. No physical disk is modified.
/// SQLite also checks free space/page quota; server providers use a rollback-only
/// create+insert probe.
/// </summary>
public static class DatabaseWritePreflight
{
    private const long MinimumFreeBytes = 128L * 1024 * 1024;
    private const long MinimumSqliteHeadroomBytes = 32L * 1024 * 1024;

    /// <summary>Provider-safe transactional write-probe statements (rolled back).</summary>
    public static (string CreateTable, string InsertRow) BuildWriteProbeSql(bool isSqlServer) =>
        isSqlServer
            ? ("CREATE TABLE [__diskchecker_write_probe] ([value] INT NOT NULL)",
               "INSERT INTO [__diskchecker_write_probe] ([value]) VALUES (1)")
            : ("CREATE TABLE \"__diskchecker_write_probe\" (value INTEGER NOT NULL)",
               "INSERT INTO \"__diskchecker_write_probe\" (value) VALUES (1)");

    /// <summary>
    /// Checks accessible disk space, SQLite page quota and rollback-only
    /// CREATE TABLE/INSERT on the actual DbContext connection.
    /// </summary>
    public static async Task<DatabaseWritePreflightResult> CheckAsync(
        DiskCheckerDbContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            if (!context.Database.IsSqlite())
            {
                if (!await context.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
                    return new(false, "The configured database provider could not be reached.");

                try
                {
                    var (createTable, insertRow) = BuildWriteProbeSql(context.Database.IsSqlServer());
                    await using var probeTransaction =
                        await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    await context.Database.ExecuteSqlRawAsync(createTable, cancellationToken).ConfigureAwait(false);
                    await context.Database.ExecuteSqlRawAsync(insertRow, cancellationToken).ConfigureAwait(false);
                    await probeTransaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new(true, "Non-SQLite provider transactional write/rollback successful.");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new(false, $"{ex.GetType().Name}: database transactional write probe failed.");
                }
            }

            // SQLite may create temporary sort/journal files on the OS TEMP
            // volume, even when the configured database lives elsewhere.
            // Check BOTH locations. This is a safety guard, not a reason to
            // redirect SQLite TEMP to an unverified (possibly tested) disk.
            var tempDirectory = Path.GetFullPath(Path.GetTempPath());
            var tempRoot = OperatingSystem.IsWindows() ? Path.GetPathRoot(tempDirectory) : tempDirectory;
            if (!string.IsNullOrWhiteSpace(tempRoot))
            {
                var tempVolume = new DriveInfo(tempRoot);
                if (tempVolume.IsReady && tempVolume.AvailableFreeSpace < MinimumFreeBytes)
                    return new(false,
                        $"SQLite temporary storage volume {tempRoot} has only " +
                        $"{tempVolume.AvailableFreeSpace / (1024d * 1024):F0} MiB free; " +
                        "at least 128 MiB is required before result persistence.");
            }

            var connection = context.Database.GetDbConnection();
            var source = (connection as SqliteConnection)?.DataSource;
            if (!string.IsNullOrWhiteSpace(source) &&
                !string.Equals(source, ":memory:", StringComparison.OrdinalIgnoreCase) &&
                !source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                var dbPath = Path.GetFullPath(source);
                var root = OperatingSystem.IsWindows() ? Path.GetPathRoot(dbPath) : Path.GetDirectoryName(dbPath);
                if (!string.IsNullOrWhiteSpace(root))
                {
                    var volume = new DriveInfo(root);
                    if (volume.IsReady && volume.AvailableFreeSpace < MinimumFreeBytes)
                    {
                        return new(false,
                            $"SQLite database volume for {dbPath} has only " +
                            $"{volume.AvailableFreeSpace / (1024d * 1024):F0} MiB free; " +
                            "at least 128 MiB is required for a new destructive test.");
                    }
                }
            }

            var openedByUs = connection.State != ConnectionState.Open;
            try
            {
                if (openedByUs)
                    await context.Database.OpenConnectionAsync(cancellationToken);

                var usedPages = await ReadPragmaLongAsync(connection, "page_count", cancellationToken);
                var maxPages = await ReadPragmaLongAsync(connection, "max_page_count", cancellationToken);
                var pageSize = await ReadPragmaLongAsync(connection, "page_size", cancellationToken);
                if (usedPages >= 0 && maxPages > 0 && pageSize > 0 &&
                    maxPages > usedPages &&
                    (maxPages - usedPages) * pageSize < MinimumSqliteHeadroomBytes)
                {
                    return new(false,
                        "SQLite max_page_count leaves less than 32 MiB of database " +
                        "growth capacity. Increase the configured quota before sanitization.");
                }
                if (usedPages >= maxPages && maxPages > 0)
                    return new(false, "SQLite has reached max_page_count.");

                // A transient ordinary table exercises the MAIN database rather
                // than only the TEMP database. The transaction is NEVER committed.
                await using var transaction =
                    await context.Database.BeginTransactionAsync(cancellationToken);
                // A fixed, application-owned identifier avoids dynamic SQL and
                // EF1002 entirely. The table is created and rolled back.
                await context.Database.ExecuteSqlRawAsync(
                    "CREATE TABLE IF NOT EXISTS \"__diskchecker_write_probe\" (value INTEGER NOT NULL)",
                    cancellationToken);
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO \"__diskchecker_write_probe\" (value) VALUES (1)",
                    cancellationToken);
                await transaction.RollbackAsync(cancellationToken);
                return new(true, "SQLite transactional write/rollback successful.");
            }
            finally
            {
                if (openedByUs)
                    await context.Database.CloseConnectionAsync();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Never leak the full connection string (possible SQL credentials).
            var detail = ex is SqliteException sqlite
                ? $"SQLite {sqlite.SqliteErrorCode}/{sqlite.SqliteExtendedErrorCode}: {sqlite.Message}"
                : $"{ex.GetType().Name}: database write probe failed.";
            return new(false, detail);
        }
    }

    private static async Task<long> ReadPragmaLongAsync(
        DbConnection connection, string pragma, CancellationToken cancellationToken)
    {
        // Only constant pragma names from this class are ever used.
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA " + pragma;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null ? -1 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
