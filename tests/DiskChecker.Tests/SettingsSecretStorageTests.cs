using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SettingsSecretStorageTests
{
    private static string ReadStoredConnection(string folder) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "settings.json")))
            .RootElement.GetProperty("DatabaseConnectionString").GetString()!;

    [Fact]
    public async Task PostgresConnectionWithPasswordIsProtectedOnDiskAndResolvedForRuntime()
    {
        var folder = Directory.CreateTempSubdirectory("dc-settings-secret-").FullName;
        try
        {
            var secrets = new TestSecretProtector();
            var settings = new SettingsService(folder, secrets);
            const string connection = "Host=db.example.test;Username=dc;Password=pg-super-secret;Database=diskchecker";

            await settings.SetDatabaseStorageSettingsAsync(new DatabaseStorageSettings
            {
                Provider = DatabaseProviderKind.PostgreSql,
                ConnectionString = connection
            });

            var rawFile = File.ReadAllText(Path.Combine(folder, "settings.json"));
            Assert.DoesNotContain("pg-super-secret", rawFile, StringComparison.Ordinal);
            Assert.StartsWith("keyring:v1:", ReadStoredConnection(folder));
            Assert.Equal(connection, (await settings.GetDatabaseStorageSettingsAsync()).ConnectionString);

            var reloaded = new SettingsService(folder, secrets);
            var loaded = await reloaded.GetDatabaseStorageSettingsAsync();
            Assert.Equal(DatabaseProviderKind.PostgreSql, loaded.Provider);
            Assert.Equal(connection, loaded.ConnectionString);
            Assert.Null(reloaded.SecretStorageWarning);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task LegacyPlaintextConnectionIsMigratedToProtectedStorageOnLoad()
    {
        var folder = Directory.CreateTempSubdirectory("dc-settings-migrate-").FullName;
        try
        {
            const string connection = "Server=sql.example.test;User Id=sa;Password=sql-secret;Database=dc";
            File.WriteAllText(Path.Combine(folder, "settings.json"),
                JsonSerializer.Serialize(new
                {
                    DatabaseProvider = "SqlServer",
                    DatabaseConnectionString = connection
                }));
            var secrets = new TestSecretProtector();

            var settings = new SettingsService(folder, secrets);

            Assert.Equal(connection, (await settings.GetDatabaseStorageSettingsAsync()).ConnectionString);
            Assert.DoesNotContain("sql-secret", File.ReadAllText(Path.Combine(folder, "settings.json")), StringComparison.Ordinal);
            Assert.StartsWith("keyring:v1:", ReadStoredConnection(folder));
            Assert.Null(settings.SecretStorageWarning);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task UnavailableSecretStoreRefusesSavingSecretAndWarnsOnLegacyLoad()
    {
        var folder = Directory.CreateTempSubdirectory("dc-settings-unavailable-").FullName;
        try
        {
            const string legacy = "Server=sql.example.test;User Id=sa;Password=legacy-secret;Database=dc";
            File.WriteAllText(Path.Combine(folder, "settings.json"),
                JsonSerializer.Serialize(new { DatabaseProvider = "SqlServer", DatabaseConnectionString = legacy }));
            var secrets = new TestSecretProtector { Available = false };

            var settings = new SettingsService(folder, secrets);
            Assert.Equal(legacy, (await settings.GetDatabaseStorageSettingsAsync()).ConnectionString);
            Assert.NotNull(settings.SecretStorageWarning);
            Assert.Contains("úložiště", settings.SecretStorageWarning!, StringComparison.OrdinalIgnoreCase);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                settings.SetDatabaseStorageSettingsAsync(new DatabaseStorageSettings
                {
                    Provider = DatabaseProviderKind.SqlServer,
                    ConnectionString = "Server=x;Password=new-secret;"
                }));
            Assert.Contains("úložiště", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("new-secret", File.ReadAllText(Path.Combine(folder, "settings.json")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void UnresolvableProtectedConnectionFailsClosedInsteadOfOpeningDefaultDatabase()
    {
        var folder = Directory.CreateTempSubdirectory("dc-settings-corrupt-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "settings.json"),
                JsonSerializer.Serialize(new
                {
                    DatabaseProvider = "PostgreSql",
                    DatabaseConnectionString = "keyring:v1:broken"
                }));
            var secrets = new TestSecretProtector { CorruptResolve = true };

            var ex = Assert.Throws<InvalidOperationException>(() => new SettingsService(folder, secrets));

            Assert.Contains("databáz", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteConnectionWithoutSecretStaysReadablePlaintext()
    {
        var folder = Directory.CreateTempSubdirectory("dc-settings-sqlite-").FullName;
        try
        {
            var secrets = new TestSecretProtector();
            var settings = new SettingsService(folder, secrets);

            await settings.SetDatabaseStorageSettingsAsync(DatabaseStorageSettings.Default);

            Assert.StartsWith("Data Source=", ReadStoredConnection(folder));
            Assert.Null(settings.SecretStorageWarning);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
