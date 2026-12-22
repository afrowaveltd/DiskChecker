using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DiskChecker.Infrastructure.Persistence;

/// <summary>Separate migration history and model snapshot for PostgreSQL.</summary>
public sealed class PostgreSqlMigrationContext(DbContextOptions<PostgreSqlMigrationContext> options)
    : DiskCheckerDbContext(options)
{
}

public sealed class PostgreSqlMigrationContextFactory : IDesignTimeDbContextFactory<PostgreSqlMigrationContext>
{
    public PostgreSqlMigrationContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgreSqlMigrationContext>()
            .UseNpgsql("Host=localhost;Database=diskchecker_design").Options);
}

/// <summary>Separate migration history and model snapshot for SQL Server.</summary>
public sealed class SqlServerMigrationContext(DbContextOptions<SqlServerMigrationContext> options)
    : DiskCheckerDbContext(options)
{
}

public sealed class SqlServerMigrationContextFactory : IDesignTimeDbContextFactory<SqlServerMigrationContext>
{
    public SqlServerMigrationContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqlServerMigrationContext>()
            .UseSqlServer("Server=localhost;Database=DiskCheckerDesign;Trusted_Connection=True").Options);
}
