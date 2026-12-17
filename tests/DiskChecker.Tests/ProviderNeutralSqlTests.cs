using System;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

namespace DiskChecker.Tests;

public sealed class ProviderNeutralSqlTests
{
    [Fact]
    public void RowLimitClauseIsProviderSpecific()
    {
        using var sqlite = new SqliteConnection();
        using var postgres = new NpgsqlConnection();
        using var sqlServer = new SqlConnection();

        Assert.Contains("LIMIT @maxPoints", DatabaseProviderConfiguration.RowLimitClause(sqlite));
        Assert.Contains("LIMIT @maxPoints", DatabaseProviderConfiguration.RowLimitClause(postgres));
        var sqlServerClause = DatabaseProviderConfiguration.RowLimitClause(sqlServer);
        Assert.Contains("OFFSET 0 ROWS", sqlServerClause);
        Assert.Contains("FETCH NEXT @maxPoints ROWS ONLY", sqlServerClause);
        Assert.DoesNotContain("LIMIT", sqlServerClause, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteProbeStatementsAreProviderSpecificAndConstant()
    {
        var pgSql = DatabaseWritePreflight.BuildWriteProbeSql(isSqlServer: false);
        var sqlServerSql = DatabaseWritePreflight.BuildWriteProbeSql(isSqlServer: true);

        Assert.Contains("\"__diskchecker_write_probe\"", pgSql.CreateTable);
        Assert.Contains("\"__diskchecker_write_probe\"", pgSql.InsertRow);
        Assert.Contains("[__diskchecker_write_probe]", sqlServerSql.CreateTable);
        Assert.Contains("[__diskchecker_write_probe]", sqlServerSql.InsertRow);
        Assert.DoesNotContain("DROP", pgSql.CreateTable, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP", sqlServerSql.CreateTable, StringComparison.OrdinalIgnoreCase);
    }
}
