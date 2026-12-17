using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.Infrastructure.Persistence;

/// <summary>
/// Applies backward-compatible schema upgrades for existing SQLite databases.
/// </summary>
public static class SchemaCompatibilityPatcher
{
    /// <summary>
    /// Ensures required columns exist for runtime compatibility.
    /// </summary>
    /// <param name="dbContext">Database context.</param>
    public static void Apply(DiskCheckerDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        if (!dbContext.Database.IsSqlite())
        {
            return;
        }

        // Support both legacy and current schema names.
        var testsTable = TableExists(dbContext, "Tests")
            ? "Tests"
            : TableExists(dbContext, "TestRecords")
                ? "TestRecords"
                : null;

        if (!string.IsNullOrWhiteSpace(testsTable))
        {
            EnsureColumn(dbContext, testsTable, "IsCompleted");
            EnsureColumn(dbContext, testsTable, "IsArchived");
            EnsureColumn(dbContext, testsTable, "ArchiveBatchId");
            // Older database versions may be missing error-related columns — ensure they exist
            EnsureColumn(dbContext, testsTable, "ErrorCount");
            EnsureColumn(dbContext, testsTable, "Errors");
        }

        if (TableExists(dbContext, "TestSessions"))
        {
            EnsureColumn(dbContext, "TestSessions", "SmartBeforeJson");
            EnsureColumn(dbContext, "TestSessions", "SmartAfterJson");
            EnsureColumn(dbContext, "TestSessions", "ChartImagePath");
            EnsureColumn(dbContext, "TestSessions", "CertificateId");
            EnsureColumn(dbContext, "TestSessions", "SeekResultsJson");
            EnsureColumn(dbContext, "TestSessions", "Sanitize1ResultJson");
            EnsureColumn(dbContext, "TestSessions", "Sanitize2ResultJson");
            EnsureColumn(dbContext, "TestSessions", "AnomaliesJson");
            EnsureColumn(dbContext, "TestSessions", "StalledSampleCount");
        }

        // SpeedSample.IsStalled was added after the owned sample tables already existed
        // in user databases. Certificate rendering can touch WriteSamples/ReadSamples on
        // multiple paths (direct EF session load, certificate export raw sample loading,
        // and recently completed in-memory sessions). Existing SQLite databases therefore
        // need the column on both owned tables before any TestSession with samples is read
        // or saved by EF.
        if (TableExists(dbContext, "TestSessions_WriteSamples"))
        {
            EnsureColumn(dbContext, "TestSessions_WriteSamples", "IsStalled");
        }

        if (TableExists(dbContext, "TestSessions_ReadSamples"))
        {
            EnsureColumn(dbContext, "TestSessions_ReadSamples", "IsStalled");
        }
        if (TableExists(dbContext, "DiskCards"))
        {
            EnsureColumn(dbContext, "DiskCards", "PowerOnHours");
            EnsureColumn(dbContext, "DiskCards", "PowerCycleCount");
            EnsureColumn(dbContext, "DiskCards", "Manufacturer");
            EnsureColumn(dbContext, "DiskCards", "ModelFamily");
            EnsureIndex(dbContext, "IX_DiskCards_DevicePath", "DiskCards", "DevicePath");
        }

        if (TableExists(dbContext, "EmailSettings"))
        {
            EnsureColumn(dbContext, "EmailSettings", "IncludeCertificateAttachment");
            EnsureColumn(dbContext, "EmailSettings", "AllowInsecureSmtp");
        }

        EnsureStallEventsTable(dbContext);
        EnsureAnomalyEventsTable(dbContext);
        EnsureTelemetrySamplesTable(dbContext);
        EnsureSeekSamplesTable(dbContext);
        EnsureTemperatureSamplesTable(dbContext);
        EnsureNullableSurfaceSampleTemperature(dbContext);

        if (TableExists(dbContext, "DiskCertificates"))
        {
            // Columns added when absolute destructive test support was introduced
            EnsureColumn(dbContext, "DiskCertificates", "TestSessionId");
            EnsureColumn(dbContext, "DiskCertificates", "TestDuration");
            EnsureColumn(dbContext, "DiskCertificates", "AvgWriteSpeed");
            EnsureColumn(dbContext, "DiskCertificates", "MaxWriteSpeed");
            EnsureColumn(dbContext, "DiskCertificates", "AvgReadSpeed");
            EnsureColumn(dbContext, "DiskCertificates", "MaxReadSpeed");
            EnsureColumn(dbContext, "DiskCertificates", "ErrorCount");
            EnsureColumn(dbContext, "DiskCertificates", "SmartPassed");
            EnsureColumn(dbContext, "DiskCertificates", "PowerOnHours");
            EnsureColumn(dbContext, "DiskCertificates", "PowerCycles");
            EnsureColumn(dbContext, "DiskCertificates", "ReallocatedSectors");
            EnsureColumn(dbContext, "DiskCertificates", "PendingSectors");
            EnsureColumn(dbContext, "DiskCertificates", "SanitizationPerformed");
            EnsureColumn(dbContext, "DiskCertificates", "DataVerified");
            EnsureColumn(dbContext, "DiskCertificates", "Firmware");
            EnsureColumn(dbContext, "DiskCertificates", "Interface");
            EnsureColumn(dbContext, "DiskCertificates", "ValidUntil");
            EnsureColumn(dbContext, "DiskCertificates", "PdfGenerated");
            EnsureColumn(dbContext, "DiskCertificates", "ChartImagePath");
            EnsureColumn(dbContext, "DiskCertificates", "WriteProfilePoints");
            EnsureColumn(dbContext, "DiskCertificates", "ReadProfilePoints");
            EnsureColumn(dbContext, "DiskCertificates", "SeekAvgLatencyMs");
            EnsureColumn(dbContext, "DiskCertificates", "SeekMinLatencyMs");
            EnsureColumn(dbContext, "DiskCertificates", "SeekMaxLatencyMs");
            EnsureColumn(dbContext, "DiskCertificates", "SeekStdDevLatencyMs");
            EnsureColumn(dbContext, "DiskCertificates", "SeekP95LatencyMs");
            EnsureColumn(dbContext, "DiskCertificates", "SeekTestSummary");
            EnsureColumn(dbContext, "DiskCertificates", "Sanitize1AvgWriteMBps");
            EnsureColumn(dbContext, "DiskCertificates", "Sanitize2AvgWriteMBps");
            EnsureColumn(dbContext, "DiskCertificates", "WriteSpeedChangePercent");
            EnsureColumn(dbContext, "DiskCertificates", "Sanitize1AvgReadMBps");
            EnsureColumn(dbContext, "DiskCertificates", "Sanitize2AvgReadMBps");
            EnsureColumn(dbContext, "DiskCertificates", "ReadSpeedChangePercent");
            EnsureColumn(dbContext, "DiskCertificates", "Sanitize1Errors");
            EnsureColumn(dbContext, "DiskCertificates", "Sanitize2Errors");
            EnsureColumn(dbContext, "DiskCertificates", "SmartDeltaSummary");
            EnsureColumn(dbContext, "DiskCertificates", "Recommended");
            EnsureColumn(dbContext, "DiskCertificates", "RecommendationNotes");
            EnsureColumn(dbContext, "DiskCertificates", "TechnicianAssessment");
            EnsureColumn(dbContext, "DiskCertificates", "TechnicianAssessmentUpdatedAtUtc");
            EnsureColumn(dbContext, "DiskCertificates", "Status");
        }
    }

    /// <summary>
    /// Older databases store SurfaceTestSamples.Temperature as INTEGER NOT NULL, forcing
    /// missing temperatures to be persisted as a fake 0. SQLite cannot drop NOT NULL with
    /// ALTER TABLE, so rebuild the table in place once, preserving rows, foreign keys and
    /// indexes, to make the column nullable.
    /// </summary>
    private static void EnsureNullableSurfaceSampleTemperature(DiskCheckerDbContext dbContext)
    {
        const string table = "SurfaceTestSamples";
        if (!TableExists(dbContext, table))
        {
            return;
        }

        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        bool? temperatureNotNull = null;
        var columns = new List<string>();
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(\"SurfaceTestSamples\");";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                columns.Add(name);
                if (string.Equals(name, "Temperature", StringComparison.OrdinalIgnoreCase))
                {
                    temperatureNotNull = reader.GetInt64(3) != 0;
                }
            }
        }

        if (temperatureNotNull is null)
        {
            dbContext.Database.ExecuteSqlRaw(
                "ALTER TABLE \"SurfaceTestSamples\" ADD COLUMN \"Temperature\" INTEGER NULL;");
            return;
        }

        if (!temperatureNotNull.Value)
        {
            return;
        }

        string? createSql = null;
        using (var tableCommand = connection.CreateCommand())
        {
            tableCommand.CommandText =
                "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'SurfaceTestSamples';";
            createSql = tableCommand.ExecuteScalar() as string;
        }

        if (string.IsNullOrWhiteSpace(createSql))
        {
            throw new InvalidOperationException(
                "Cannot migrate SurfaceTestSamples.Temperature: table definition is unavailable.");
        }

        var indexSqls = new List<string>();
        using (var indexCommand = connection.CreateCommand())
        {
            indexCommand.CommandText =
                "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'SurfaceTestSamples' " +
                "AND sql IS NOT NULL ORDER BY name;";
            using var reader = indexCommand.ExecuteReader();
            while (reader.Read())
            {
                var sql = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(sql)) indexSqls.Add(sql);
            }
        }

        var newCreateSql = Regex.Replace(
            createSql,
            "(?is)^(\\s*CREATE\\s+TABLE\\s+(?:IF\\s+NOT\\s+EXISTS\\s+)?)(?:\"SurfaceTestSamples\"|SurfaceTestSamples)",
            "$1\"SurfaceTestSamples_new\"",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));
        newCreateSql = Regex.Replace(
            newCreateSql,
            "(?is)(\"?Temperature\"?\\s+INTEGER)\\s+NOT\\s+NULL",
            "$1 NULL",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));
        if (!Regex.IsMatch(newCreateSql, "(?is)\"?Temperature\"?\\s+INTEGER\\s+NULL",
                RegexOptions.None, TimeSpan.FromSeconds(5)))
        {
            throw new InvalidOperationException(
                "Cannot migrate SurfaceTestSamples.Temperature to nullable: unexpected table definition.");
        }

        var quotedColumns = string.Join(", ",
            columns.Select(c => "\"" + c.Replace("\"", "\"\"") + "\""));

        using var transaction = dbContext.Database.BeginTransaction();
        try
        {
            dbContext.Database.ExecuteSqlRaw(
                "ALTER TABLE \"SurfaceTestSamples\" RENAME TO \"SurfaceTestSamples_old\";");
            dbContext.Database.ExecuteSqlRaw(newCreateSql);
            var insertSql = "INSERT INTO \"SurfaceTestSamples_new\" (" + quotedColumns +
                            ") SELECT " + quotedColumns + " FROM \"SurfaceTestSamples_old\";";
            dbContext.Database.ExecuteSqlRaw(insertSql);
            dbContext.Database.ExecuteSqlRaw("DROP TABLE \"SurfaceTestSamples_old\";");
            dbContext.Database.ExecuteSqlRaw(
                "ALTER TABLE \"SurfaceTestSamples_new\" RENAME TO \"SurfaceTestSamples\";");
            foreach (var indexSql in indexSqls)
            {
                dbContext.Database.ExecuteSqlRaw(indexSql);
            }
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static void EnsureColumn(DiskCheckerDbContext dbContext, string tableName, string columnName)
    {
        if (!TableExists(dbContext, tableName) || ColumnExists(dbContext, tableName, columnName))
        {
            return;
        }

        if (tableName == "Tests" && columnName == "IsCompleted")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE Tests ADD COLUMN IsCompleted INTEGER NOT NULL DEFAULT 1;");
            return;
        }

        if (tableName == "TestRecords" && columnName == "IsCompleted")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestRecords ADD COLUMN IsCompleted INTEGER NOT NULL DEFAULT 1;");
            return;
        }

        if (tableName == "Tests" && columnName == "IsArchived")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE Tests ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestRecords" && columnName == "IsArchived")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestRecords ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "Tests" && columnName == "ArchiveBatchId")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE Tests ADD COLUMN ArchiveBatchId TEXT NULL;");
            return;
        }

        if (tableName == "TestRecords" && columnName == "ArchiveBatchId")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestRecords ADD COLUMN ArchiveBatchId TEXT NULL;");
            return;
        }

        if (tableName == "Tests" && columnName == "ErrorCount")
        {
            // ErrorCount introduced later as integer counter of distinct error groups
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE Tests ADD COLUMN ErrorCount INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestRecords" && columnName == "ErrorCount")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestRecords ADD COLUMN ErrorCount INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "Tests" && columnName == "Errors")
        {
            // Older schemas may also lack the Errors column (legacy), add it as integer default 0
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE Tests ADD COLUMN Errors INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestRecords" && columnName == "Errors")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestRecords ADD COLUMN Errors INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "SmartBeforeJson")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN SmartBeforeJson TEXT NULL;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "SmartAfterJson")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN SmartAfterJson TEXT NULL;");
            return;
        }
        if (tableName == "TestSessions" && columnName == "ChartImagePath")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN ChartImagePath TEXT NULL;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "CertificateId")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN CertificateId INTEGER NULL;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "SeekResultsJson")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN SeekResultsJson TEXT NULL;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "Sanitize1ResultJson")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN Sanitize1ResultJson TEXT NULL;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "Sanitize2ResultJson")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN Sanitize2ResultJson TEXT NULL;");
            return;
        }

        if (tableName == "TestSessions" && columnName == "StalledSampleCount")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions ADD COLUMN StalledSampleCount INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestSessions_WriteSamples" && columnName == "IsStalled")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions_WriteSamples ADD COLUMN IsStalled INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestSessions_ReadSamples" && columnName == "IsStalled")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestSessions_ReadSamples ADD COLUMN IsStalled INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestAnomalyEvents" && columnName == "StartBytesProcessed")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestAnomalyEvents ADD COLUMN StartBytesProcessed INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestAnomalyEvents" && columnName == "EndBytesProcessed")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestAnomalyEvents ADD COLUMN EndBytesProcessed INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestAnomalyEvents" && columnName == "StartLba512")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestAnomalyEvents ADD COLUMN StartLba512 INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "TestAnomalyEvents" && columnName == "EndLba512")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE TestAnomalyEvents ADD COLUMN EndLba512 INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        if (tableName == "DiskCards" && columnName == "PowerOnHours")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCards ADD COLUMN PowerOnHours INTEGER NULL;");
            return;
        }

        if (tableName == "DiskCards" && columnName == "PowerCycleCount")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCards ADD COLUMN PowerCycleCount INTEGER NULL;");
            return;
        }

        if (tableName == "DiskCards" && columnName == "Manufacturer")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCards ADD COLUMN Manufacturer TEXT NOT NULL DEFAULT '';");
            return;
        }

        if (tableName == "DiskCards" && columnName == "ModelFamily")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCards ADD COLUMN ModelFamily TEXT NULL;");
            return;
        }

        if (tableName == "EmailSettings" && columnName == "IncludeCertificateAttachment")
        {
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE EmailSettings ADD COLUMN IncludeCertificateAttachment INTEGER NOT NULL DEFAULT 1;");
            return;
        }

        if (tableName == "EmailSettings" && columnName == "AllowInsecureSmtp")
        {
            // Strictly off for existing users until they explicitly opt in.
            dbContext.Database.ExecuteSqlRaw("ALTER TABLE EmailSettings ADD COLUMN AllowInsecureSmtp INTEGER NOT NULL DEFAULT 0;");
            return;
        }

        // ── DiskCertificates columns ──
        // These columns were added when absolute destructive test support was
        // introduced.  Older databases created before this feature need them added
        // via ALTER TABLE so that SaveChangesAsync does not throw.

        if (tableName != "DiskCertificates")
        {
            return;
        }

        switch (columnName)
        {
            case "TestSessionId":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN TestSessionId INTEGER NOT NULL DEFAULT 0;");
                return;
            case "TestDuration":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN TestDuration TEXT NULL;");
                return;
            case "AvgWriteSpeed":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN AvgWriteSpeed REAL NOT NULL DEFAULT 0;");
                return;
            case "MaxWriteSpeed":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN MaxWriteSpeed REAL NOT NULL DEFAULT 0;");
                return;
            case "AvgReadSpeed":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN AvgReadSpeed REAL NOT NULL DEFAULT 0;");
                return;
            case "MaxReadSpeed":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN MaxReadSpeed REAL NOT NULL DEFAULT 0;");
                return;
            case "ErrorCount":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN ErrorCount INTEGER NOT NULL DEFAULT 0;");
                return;
            case "SmartPassed":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SmartPassed INTEGER NOT NULL DEFAULT 0;");
                return;
            case "PowerOnHours":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN PowerOnHours INTEGER NOT NULL DEFAULT 0;");
                return;
            case "PowerCycles":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN PowerCycles INTEGER NOT NULL DEFAULT 0;");
                return;
            case "ReallocatedSectors":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN ReallocatedSectors INTEGER NOT NULL DEFAULT 0;");
                return;
            case "PendingSectors":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN PendingSectors INTEGER NOT NULL DEFAULT 0;");
                return;
            case "SanitizationPerformed":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SanitizationPerformed INTEGER NOT NULL DEFAULT 0;");
                return;
            case "DataVerified":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN DataVerified INTEGER NOT NULL DEFAULT 0;");
                return;
            case "Firmware":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Firmware TEXT NULL;");
                return;
            case "Interface":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Interface TEXT NULL;");
                return;
            case "ValidUntil":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN ValidUntil TEXT NULL;");
                return;
            case "PdfGenerated":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN PdfGenerated INTEGER NOT NULL DEFAULT 0;");
                return;
            case "ChartImagePath":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN ChartImagePath TEXT NULL;");
                return;
            case "WriteProfilePoints":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN WriteProfilePoints TEXT NULL;");
                return;
            case "ReadProfilePoints":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN ReadProfilePoints TEXT NULL;");
                return;
            case "SeekAvgLatencyMs":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SeekAvgLatencyMs REAL NULL;");
                return;
            case "SeekMinLatencyMs":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SeekMinLatencyMs REAL NULL;");
                return;
            case "SeekMaxLatencyMs":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SeekMaxLatencyMs REAL NULL;");
                return;
            case "SeekStdDevLatencyMs":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SeekStdDevLatencyMs REAL NULL;");
                return;
            case "SeekP95LatencyMs":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SeekP95LatencyMs REAL NULL;");
                return;
            case "SeekTestSummary":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SeekTestSummary TEXT NULL;");
                return;
            case "Sanitize1AvgWriteMBps":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Sanitize1AvgWriteMBps REAL NULL;");
                return;
            case "Sanitize2AvgWriteMBps":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Sanitize2AvgWriteMBps REAL NULL;");
                return;
            case "WriteSpeedChangePercent":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN WriteSpeedChangePercent REAL NULL;");
                return;
            case "Sanitize1AvgReadMBps":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Sanitize1AvgReadMBps REAL NULL;");
                return;
            case "Sanitize2AvgReadMBps":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Sanitize2AvgReadMBps REAL NULL;");
                return;
            case "ReadSpeedChangePercent":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN ReadSpeedChangePercent REAL NULL;");
                return;
            case "Sanitize1Errors":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Sanitize1Errors INTEGER NULL;");
                return;
            case "Sanitize2Errors":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Sanitize2Errors INTEGER NULL;");
                return;
            case "SmartDeltaSummary":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SmartDeltaSummary TEXT NULL;");
                return;
            case "Recommended":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Recommended INTEGER NOT NULL DEFAULT 0;");
                return;
            case "RecommendationNotes":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN RecommendationNotes TEXT NULL;");
                return;
            case "TechnicianAssessment":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN TechnicianAssessment TEXT NULL;");
                return;
            case "TechnicianAssessmentUpdatedAtUtc":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN TechnicianAssessmentUpdatedAtUtc TEXT NULL;");
                return;
            case "Status":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Status INTEGER NOT NULL DEFAULT 0;");
                return;
            case "SanitizationMethod":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN SanitizationMethod TEXT NULL;");
                return;
            case "PartitionScheme":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN PartitionScheme TEXT NULL;");
                return;
            case "FileSystem":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN FileSystem TEXT NULL;");
                return;
            case "VolumeLabel":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN VolumeLabel TEXT NULL;");
                return;
            case "PdfPath":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN PdfPath TEXT NULL;");
                return;
            case "Notes":
                dbContext.Database.ExecuteSqlRaw("ALTER TABLE DiskCertificates ADD COLUMN Notes TEXT NULL;");
                return;
            default:
                return;
        }
    }

    private static void EnsureStallEventsTable(DiskCheckerDbContext dbContext)
    {
        if (TableExists(dbContext, "TestStallEvents"))
        {
            return;
        }

        dbContext.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS TestStallEvents (
                Id INTEGER NOT NULL CONSTRAINT PK_TestStallEvents PRIMARY KEY AUTOINCREMENT,
                TestSessionId INTEGER NOT NULL,
                Phase INTEGER NOT NULL,
                StartedAtUtc TEXT NOT NULL,
                EndedAtUtc TEXT NOT NULL,
                DurationMs REAL NOT NULL,
                StartProgressPercent REAL NOT NULL,
                EndProgressPercent REAL NOT NULL,
                BytesProcessed INTEGER NOT NULL,
                LastSpeedBeforeStallMBps REAL NULL,
                FirstSpeedAfterStallMBps REAL NULL,
                CONSTRAINT FK_TestStallEvents_TestSessions_TestSessionId FOREIGN KEY (TestSessionId) REFERENCES TestSessions (Id) ON DELETE CASCADE
            );
            """);
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestStallEvents_TestSessionId ON TestStallEvents (TestSessionId);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestStallEvents_TestSessionId_Phase_StartedAtUtc ON TestStallEvents (TestSessionId, Phase, StartedAtUtc);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestStallEvents_TestSessionId_Phase_StartProgressPercent ON TestStallEvents (TestSessionId, Phase, StartProgressPercent);");
    }

    private static void EnsureAnomalyEventsTable(DiskCheckerDbContext dbContext)
    {
        if (TableExists(dbContext, "TestAnomalyEvents"))
        {
            EnsureAnomalyEventColumns(dbContext);
            return;
        }

        dbContext.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS TestAnomalyEvents (
                Id INTEGER NOT NULL CONSTRAINT PK_TestAnomalyEvents PRIMARY KEY AUTOINCREMENT,
                TestSessionId INTEGER NOT NULL,
                Phase INTEGER NOT NULL,
                StartStandardIndex INTEGER NOT NULL,
                EndStandardIndex INTEGER NOT NULL,
                StartProgressPercent REAL NOT NULL,
                EndProgressPercent REAL NOT NULL,
                DurationMs REAL NOT NULL,
                MinSpeedMBps REAL NOT NULL,
                MaxSpeedMBps REAL NOT NULL,
                AvgSpeedMBps REAL NOT NULL,
                EntrySpeedMBps REAL NOT NULL,
                ExitSpeedMBps REAL NOT NULL,
                MaxDeviationPercent REAL NOT NULL,
                SeverityScore REAL NOT NULL,
                OverlayGroup TEXT NULL,
                DefectType TEXT NULL,
                CONSTRAINT FK_TestAnomalyEvents_TestSessions_TestSessionId FOREIGN KEY (TestSessionId) REFERENCES TestSessions (Id) ON DELETE CASCADE
            );
            """);
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestAnomalyEvents_TestSessionId ON TestAnomalyEvents (TestSessionId);");
        EnsureAnomalyEventColumns(dbContext);
    }

    private static void EnsureAnomalyEventColumns(DiskCheckerDbContext dbContext)
    {
        EnsureColumn(dbContext, "TestAnomalyEvents", "StartBytesProcessed");
        EnsureColumn(dbContext, "TestAnomalyEvents", "EndBytesProcessed");
        EnsureColumn(dbContext, "TestAnomalyEvents", "StartLba512");
        EnsureColumn(dbContext, "TestAnomalyEvents", "EndLba512");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestAnomalyEvents_TestSessionId_Phase_StartProgressPercent ON TestAnomalyEvents (TestSessionId, Phase, StartProgressPercent);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestAnomalyEvents_TestSessionId_Phase_StartLba512 ON TestAnomalyEvents (TestSessionId, Phase, StartLba512);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestAnomalyEvents_TestSessionId_SeverityScore ON TestAnomalyEvents (TestSessionId, SeverityScore);");
    }

    private static void EnsureTelemetrySamplesTable(DiskCheckerDbContext dbContext)
    {
        if (TableExists(dbContext, "TestTelemetrySamples"))
        {
            return;
        }

        dbContext.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS TestTelemetrySamples (
                Id INTEGER NOT NULL CONSTRAINT PK_TestTelemetrySamples PRIMARY KEY AUTOINCREMENT,
                TestSessionId INTEGER NOT NULL,
                Phase INTEGER NOT NULL,
                SequenceIndex INTEGER NOT NULL,
                TimestampUtc TEXT NOT NULL,
                ElapsedMs REAL NULL,
                ProgressPercent REAL NOT NULL,
                BytesProcessed INTEGER NOT NULL,
                SpeedMBps REAL NOT NULL,
                IsStalled INTEGER NOT NULL,
                IsAnomaly INTEGER NOT NULL,
                RetentionReason TEXT NULL,
                CONSTRAINT FK_TestTelemetrySamples_TestSessions_TestSessionId FOREIGN KEY (TestSessionId) REFERENCES TestSessions (Id) ON DELETE CASCADE
            );
            """);
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestTelemetrySamples_TestSessionId ON TestTelemetrySamples (TestSessionId);");
        dbContext.Database.ExecuteSqlRaw("CREATE UNIQUE INDEX IF NOT EXISTS IX_TestTelemetrySamples_TestSessionId_Phase_SequenceIndex ON TestTelemetrySamples (TestSessionId, Phase, SequenceIndex);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestTelemetrySamples_TestSessionId_Phase_TimestampUtc ON TestTelemetrySamples (TestSessionId, Phase, TimestampUtc);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestTelemetrySamples_TestSessionId_Phase_ProgressPercent ON TestTelemetrySamples (TestSessionId, Phase, ProgressPercent);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestTelemetrySamples_TestSessionId_IsStalled ON TestTelemetrySamples (TestSessionId, IsStalled);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestTelemetrySamples_TestSessionId_IsAnomaly ON TestTelemetrySamples (TestSessionId, IsAnomaly);");
    }

    private static void EnsureTemperatureSamplesTable(DiskCheckerDbContext dbContext)
    {
        if (TableExists(dbContext, "TestSessions_TemperatureSamples"))
        {
            return;
        }

        dbContext.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS TestSessions_TemperatureSamples (
                Id INTEGER NOT NULL CONSTRAINT PK_TestSessions_TemperatureSamples PRIMARY KEY AUTOINCREMENT,
                TestSessionId INTEGER NOT NULL,
                Timestamp TEXT NOT NULL,
                TemperatureCelsius INTEGER NOT NULL,
                Phase TEXT NULL,
                ProgressPercent REAL NOT NULL,
                CONSTRAINT FK_TestSessions_TemperatureSamples_TestSessions_TestSessionId FOREIGN KEY (TestSessionId) REFERENCES TestSessions (Id) ON DELETE CASCADE
            );
            """);
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestSessions_TemperatureSamples_TestSessionId ON TestSessions_TemperatureSamples (TestSessionId);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_TestSessions_TemperatureSamples_TestSessionId_Timestamp ON TestSessions_TemperatureSamples (TestSessionId, Timestamp);");
    }

    private static void EnsureSeekSamplesTable(DiskCheckerDbContext dbContext)
    {
        if (TableExists(dbContext, "SeekSamples"))
        {
            return;
        }

        dbContext.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS SeekSamples (
                Id INTEGER NOT NULL CONSTRAINT PK_SeekSamples PRIMARY KEY AUTOINCREMENT,
                TestSessionId INTEGER NOT NULL,
                TestType INTEGER NOT NULL,
                "Index" INTEGER NOT NULL,
                SourceLba INTEGER NOT NULL,
                DestinationLba INTEGER NOT NULL,
                SeekDistance INTEGER NOT NULL,
                LatencyMs REAL NOT NULL,
                TimestampUtc TEXT NOT NULL,
                HasError INTEGER NOT NULL,
                ErrorMessage TEXT NULL,
                CONSTRAINT FK_SeekSamples_TestSessions_TestSessionId FOREIGN KEY (TestSessionId) REFERENCES TestSessions (Id) ON DELETE CASCADE
            );
            """);
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_SeekSamples_TestSessionId ON SeekSamples (TestSessionId);");
        dbContext.Database.ExecuteSqlRaw("CREATE UNIQUE INDEX IF NOT EXISTS IX_SeekSamples_TestSessionId_TestType_Index ON SeekSamples (TestSessionId, TestType, \"Index\");");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_SeekSamples_TestSessionId_TimestampUtc ON SeekSamples (TestSessionId, TimestampUtc);");
        dbContext.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_SeekSamples_TestSessionId_SeekDistance ON SeekSamples (TestSessionId, SeekDistance);");
    }

    private static bool TableExists(DiskCheckerDbContext dbContext, string tableName)
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";

        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = tableName;
        command.Parameters.Add(parameter);

        var result = command.ExecuteScalar();
        return result != null && result != DBNull.Value;
    }

    private static bool ColumnExists(DiskCheckerDbContext dbContext, string tableName, string columnName)
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var existing = reader.GetString(1);
            if (string.Equals(existing, columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnsureIndex(DiskCheckerDbContext dbContext, string indexName, string tableName, string columnName)
    {
        if (!TableExists(dbContext, tableName))
        {
            return;
        }

        if (!IsSafeSqlIdentifier(indexName) || !IsSafeSqlIdentifier(tableName) || !IsSafeSqlIdentifier(columnName))
        {
            return;
        }

        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'index' AND name = $name LIMIT 1;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = indexName;
        command.Parameters.Add(parameter);

        var exists = command.ExecuteScalar() != null;
        if (!exists)
        {
            using var createCommand = connection.CreateCommand();
            createCommand.CommandText = "CREATE INDEX IF NOT EXISTS " + indexName + " ON " + tableName + "(" + columnName + ");";
            createCommand.ExecuteNonQuery();
        }
    }

    private static bool IsSafeSqlIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return false;
        }

        foreach (var ch in identifier)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
