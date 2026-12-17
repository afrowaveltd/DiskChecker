using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using DiskChecker.UI.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DiskChecker.Tests;

public sealed class BackupCredentialScrubTests
{
    [Fact]
    public void SanitizeSettingsForBackup_RemovesConnectionPasswordsAndSecrets()
    {
        const string json = """
            {
              "Language": "cs",
              "DatabaseProvider": "PostgreSql",
              "DatabaseConnectionString": "Host=db;Username=u;Password=super-secret;Database=x",
              "SmtpPassword": "smtp-plain",
              "ReportRecipientEmail": "person@example.com"
            }
            """;

        var sanitized = BackupService.SanitizeSettingsForBackup(json);

        Assert.DoesNotContain("super-secret", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("smtp-plain", sanitized, StringComparison.Ordinal);
        Assert.Contains("\"Language\"", sanitized, StringComparison.Ordinal);
        Assert.Contains("\"DatabaseProvider\"", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeSettingsForBackup_InvalidJsonDoesNotLeakOriginalSecrets()
    {
        const string malformed = "{ \"DatabaseConnectionString\": \"Password=super-secret\"";

        var sanitized = BackupService.SanitizeSettingsForBackup(malformed);

        Assert.DoesNotContain("super-secret", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateBackup_ScrubsSmtpPasswordFromSnapshotAndConnectionStringFromSettings()
    {
        var folder = Directory.CreateTempSubdirectory("dc-backup-secrets-").FullName;
        try
        {
            var active = Path.Combine(folder, "active.db");
            var settings = new SettingsService(folder, new TestSecretProtector());
            await settings.SetDatabaseStorageSettingsAsync(new DatabaseStorageSettings
            {
                Provider = DatabaseProviderKind.PostgreSql,
                ConnectionString = "Host=db;Username=u;Password=backup-secret;Database=x"
            });
            var sqliteCs = new SqliteConnectionStringBuilder { DataSource = active, Pooling = false }.ToString();
            var services = new ServiceCollection();
            services.AddSingleton(settings);
            services.AddDbContext<DiskCheckerDbContext>(o => o.UseSqlite(sqliteCs));
            services.AddScoped<BackupService>();
            var zipPath = Path.Combine(folder, "backup.zip");
            using (var provider = services.BuildServiceProvider())
            using (var scope = provider.CreateScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<DiskCheckerDbContext>();
                await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
                context.EmailSettings.Add(new EmailSettingsRecord
                {
                    Id = Guid.NewGuid(),
                    Host = "smtp.example.test",
                    Port = 587,
                    UseSsl = true,
                    AllowInsecureSmtp = false,
                    UserName = "mailer",
                    Password = "smtp-super-secret",
                    FromName = "DiskChecker",
                    FromAddress = "noreply@example.test",
                    IncludeCertificateAttachment = true,
                    UpdatedAtUtc = DateTime.UtcNow
                });
                await context.SaveChangesAsync(TestContext.Current.CancellationToken);

                var backup = scope.ServiceProvider.GetRequiredService<BackupService>();
                await backup.CreateBackupAsync(zipPath);
            }

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                var settingsEntry = archive.GetEntry("settings.json");
                Assert.NotNull(settingsEntry);
                using (var reader = new StreamReader(settingsEntry!.Open()))
                {
                    var settingsText = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
                    Assert.DoesNotContain("backup-secret", settingsText, StringComparison.Ordinal);
                    Assert.DoesNotContain("Password=backup-secret", settingsText, StringComparison.Ordinal);
                }

                var dbEntry = archive.GetEntry("DiskChecker.db");
                Assert.NotNull(dbEntry);
                var extracted = Path.Combine(folder, "extracted.db");
                dbEntry!.ExtractToFile(extracted);
                using var connection = new SqliteConnection(
                    new SqliteConnectionStringBuilder { DataSource = extracted, Pooling = false }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Password FROM EmailSettings";
                var storedPassword = Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(string.IsNullOrEmpty(storedPassword));
            }

            // The live database must still contain the user's real SMTP password.
            using (var live = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = active, Pooling = false }.ToString()))
            {
                live.Open();
                using var command = live.CreateCommand();
                command.CommandText = "SELECT Password FROM EmailSettings";
                Assert.Equal("smtp-super-secret", Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
