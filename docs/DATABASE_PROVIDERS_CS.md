# Database providers — PostgreSQL and SQL Server

DiskChecker keeps SQLite as the default local database. PostgreSQL and SQL Server stay selectable in Settings and are being completed incrementally under `AUD-P1-03`; nothing in the UI hides or removes them.

## Implemented (2026-12-17)

- **EF Core migrations:** `DiskChecker.Infrastructure/Persistence/Migrations/20261217100421_InitialCreate.cs` is generated from the current model with provider-neutral CLR type mappings (no explicit SQLite column types or `Sqlite:Autoincrement` annotations). The migration script generation is tested for PostgreSQL (`character varying`, no `AUTOINCREMENT`) and SQL Server (`nvarchar`).
- **Startup:** `DatabaseSchemaInitializer.InitializeAsync` runs `MigrateAsync` (Avalonia `DatabaseStartupService`, hosted `DatabaseInitializationService`, TUI `TuiHost.InitializeDatabase`). Existing SQLite databases created by the legacy `EnsureCreated` path are upgraded by `SchemaCompatibilityPatcher` and then marked with the initial migration in `__EFMigrationsHistory`, preserving all user data; no legacy SQLite file is recreated.
- **Provider-neutral sampling SQL:** downsampled telemetry queries in `DiskCardRepository` use `DatabaseProviderConfiguration.RowLimitClause` (`LIMIT` for SQLite/PostgreSQL, `OFFSET … FETCH NEXT` for SQL Server). Legacy `PRAGMA table_info` column probes are skipped on non-SQLite providers.
- **Write preflight:** non-SQLite providers now execute a rollback-only `CREATE TABLE` + `INSERT` transactional probe (`DatabaseWritePreflight`) instead of a connectivity-only check. Connection strings/secrets are never included in error details.

## Current limitations (to finish during home testing)

- SQLite-only backup/restore (`BackupService`, `TuiDataBackupService`, Settings backup buttons) remains disabled when a non-SQLite provider is active; server-native backup is not implemented yet.
- `SchemaCompatibilityPatcher` remains a SQLite legacy-upgrade path; PostgreSQL/SQL Server rely on EF migrations going forward.
- Free-space/page-quota checks in `DatabaseWritePreflight` are SQLite-specific; server storage capacity is the server/admin responsibility.
- PostgreSQL and SQL Server have not been exercised here against live servers. Local validation plan (outside the work environment): start a disposable PostgreSQL database and SQL Server LocalDB under the current user, create schema via the app startup (migrations), run a synthetic surface/seek/safe-destructive workflow with synthetic target files only, verify stored sessions/certificates and transactional write preflight, then add CI service-container integration tests for both providers.
  - Automated harness is ready: `tests/DiskChecker.Tests/DatabaseProviderIntegrationTests.cs` runs only when `DISKCHECKER_TEST_POSTGRES` / `DISKCHECKER_TEST_SQLSERVER` are set. Example LocalDB run: set `DISKCHECKER_TEST_SQLSERVER="Server=(localdb)\MSSQLLocalDB;Database=DiskCheckerIntegration;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False"` and run `dotnet test tests/DiskChecker.Tests/DiskChecker.Tests.csproj --filter "FullyQualifiedName~DatabaseProviderIntegrationTests"`. The test creates the disposable test database if missing, applies migrations twice, writes and removes a synthetic card, and runs the rollback-only write probe; it never drops a database.
  - CI workflow `.github/workflows/database-provider-tests.yml` provisions disposable PostgreSQL 16 and SQL Server 2022 service containers with synthetic test-only credentials and runs the same filtered tests on PR/push paths or `workflow_dispatch`.
- No physical disk testing is part of database-provider validation.
