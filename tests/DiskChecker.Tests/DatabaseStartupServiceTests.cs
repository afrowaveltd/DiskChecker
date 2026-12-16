using System;
using System.IO;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Persistence;
using DiskChecker.UI.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DiskChecker.Tests;

public sealed class DatabaseStartupServiceTests
{
    [Fact]
    public async Task InitializeAsync_CreatesNewDatabaseWithNullableSurfaceTemperature()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dc-startup-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<DiskCheckerDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False"));
            await using var provider = services.BuildServiceProvider();
            var service = new DatabaseStartupService(provider.GetRequiredService<IServiceScopeFactory>());

            var result = await service.InitializeAsync(TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Null(result.ErrorDetail);
            await using var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT \"notnull\" FROM pragma_table_info('SurfaceTestSamples') WHERE name = 'Temperature';";
            Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)));
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task InitializeAsync_ReturnsDetailedErrorInsteadOfCrashingWhenDatabaseCannotOpen()
    {
        var missingDirectory = Path.Combine(Path.GetTempPath(), $"dc-missing-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(missingDirectory, "DiskChecker.db");
        var services = new ServiceCollection();
        services.AddDbContext<DiskCheckerDbContext>(options =>
            options.UseSqlite($"Data Source={dbPath};Pooling=False"));
        await using var provider = services.BuildServiceProvider();
        var service = new DatabaseStartupService(provider.GetRequiredService<IServiceScopeFactory>());

        var result = await service.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorDetail));
        Assert.Contains("SqliteException", result.ErrorDetail);
    }
}
