using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace DiskChecker.Tests;

public sealed class EmailSettingsSecretStorageTests
{
    private sealed class RecordingSecretProtector : ISecretProtector
    {
        public bool Available { get; set; } = true;
        public List<string> ProtectedInputs { get; } = new();
        public List<string> Deleted { get; } = new();

        public string BackendName => "test-secret-store";
        public bool IsAvailable(out string? unavailableReason)
        {
            unavailableReason = Available ? null : "Systémové úložiště test není dostupné.";
            return Available;
        }

        public SecretProtectionResult Protect(string? plaintext, string scope)
        {
            if (string.IsNullOrEmpty(plaintext))
                return new SecretProtectionResult(true, string.Empty, null);
            if (!Available)
                return new SecretProtectionResult(false, null, "Systémové úložiště test není dostupné.");
            ProtectedInputs.Add(plaintext);
            return new SecretProtectionResult(true,
                "keyring:v1:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext)), null);
        }

        public SecretResolutionResult Resolve(string? storedValue, string scope)
        {
            if (string.IsNullOrEmpty(storedValue))
                return new SecretResolutionResult(true, string.Empty, false, null);
            if (storedValue.StartsWith("keyring:v1:", StringComparison.Ordinal))
            {
                if (!Available)
                    return new SecretResolutionResult(false, null, false, "Systémové úložiště test není dostupné.");
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(storedValue["keyring:v1:".Length..]));
                return new SecretResolutionResult(true, decoded, false, null);
            }

            return new SecretResolutionResult(true, storedValue, true, null);
        }

        public bool Delete(string? protectedValue)
        {
            if (!string.IsNullOrEmpty(protectedValue)) Deleted.Add(protectedValue);
            return true;
        }
    }

    private static async Task<(DiskCheckerDbContext Context, string Folder)> CreateContextAsync()
    {
        var folder = Directory.CreateTempSubdirectory("dc-email-secrets-").FullName;
        var dbPath = Path.Combine(folder, "test.db");
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString())
            .Options;
        var context = new DiskCheckerDbContext(options);
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        return (context, folder);
    }

    [Fact]
    public async Task SaveProtectsPasswordAtRestAndGetReturnsPlaintext()
    {
        var (context, folder) = await CreateContextAsync();
        try
        {
            var secrets = new RecordingSecretProtector();
            var service = new EmailSettingsService(context, Options.Create(new EmailSettings()), secrets);

            await service.SaveAsync(new EmailSettings { Host = "smtp.example.test", Password = "smtp-secret" },
                TestContext.Current.CancellationToken);

            var raw = await context.EmailSettings.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal("keyring:v1:" + Convert.ToBase64String("smtp-secret"u8.ToArray()), raw.Password);
            Assert.DoesNotContain("smtp-secret", File.ReadAllText(Path.Combine(folder, "test.db")),
                StringComparison.Ordinal);

            var loaded = await service.GetAsync(TestContext.Current.CancellationToken);
            Assert.Equal("smtp-secret", loaded.Password);
            Assert.Null(loaded.SecretStorageWarning);
        }
        finally
        {
            await context.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task GetMigratesLegacyPlaintextPasswordToProtectedStorage()
    {
        var (context, folder) = await CreateContextAsync();
        try
        {
            context.EmailSettings.Add(new EmailSettingsRecord
            {
                Id = Guid.NewGuid(),
                Host = "smtp.example.test",
                UserName = "mailer",
                Password = "legacy-plain-password"
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            var secrets = new RecordingSecretProtector();
            var service = new EmailSettingsService(context, Options.Create(new EmailSettings()), secrets);

            var first = await service.GetAsync(TestContext.Current.CancellationToken);

            Assert.Equal("legacy-plain-password", first.Password);
            Assert.Null(first.SecretStorageWarning);
            Assert.Single(secrets.ProtectedInputs);
            var migrated = await context.EmailSettings.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal("keyring:v1:" + Convert.ToBase64String("legacy-plain-password"u8.ToArray()), migrated.Password);

            var second = await service.GetAsync(TestContext.Current.CancellationToken);
            Assert.Equal("legacy-plain-password", second.Password);
            Assert.Single(secrets.ProtectedInputs);
        }
        finally
        {
            await context.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task SaveFailsClosedWhenSecretStoreUnavailableAndDoesNotWritePlaintext()
    {
        var (context, folder) = await CreateContextAsync();
        try
        {
            var secrets = new RecordingSecretProtector { Available = false };
            var service = new EmailSettingsService(context, Options.Create(new EmailSettings()), secrets);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SaveAsync(new EmailSettings { Host = "smtp.example.test", Password = "must-not-leak" },
                    TestContext.Current.CancellationToken));

            Assert.Contains("úložiště", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await context.EmailSettings.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            await context.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task GetLegacyPlaintextWithUnavailableStoreSurfacesWarningInsteadOfSilentFallback()
    {
        var (context, folder) = await CreateContextAsync();
        try
        {
            context.EmailSettings.Add(new EmailSettingsRecord
            {
                Id = Guid.NewGuid(), Host = "smtp.example.test", Password = "legacy-plain-password"
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            var secrets = new RecordingSecretProtector { Available = false };
            var service = new EmailSettingsService(context, Options.Create(new EmailSettings()), secrets);

            var loaded = await service.GetAsync(TestContext.Current.CancellationToken);

            Assert.Equal("legacy-plain-password", loaded.Password);
            Assert.NotNull(loaded.SecretStorageWarning);
            Assert.Contains("úložiště", loaded.SecretStorageWarning!, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(secrets.ProtectedInputs);
        }
        finally
        {
            await context.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task ClearingPasswordDeletesPreviousProtectedEntryAfterSave()
    {
        var (context, folder) = await CreateContextAsync();
        try
        {
            var secrets = new RecordingSecretProtector();
            var service = new EmailSettingsService(context, Options.Create(new EmailSettings()), secrets);
            await service.SaveAsync(new EmailSettings { Host = "smtp.example.test", Password = "secret" },
                TestContext.Current.CancellationToken);

            await service.SaveAsync(new EmailSettings { Host = "smtp.example.test", Password = "" },
                TestContext.Current.CancellationToken);

            Assert.Contains("keyring:v1:" + Convert.ToBase64String("secret"u8.ToArray()), secrets.Deleted);
            var raw = await context.EmailSettings.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(string.Empty, raw.Password);
        }
        finally
        {
            await context.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task CorruptProtectedValueIsNotReturnedAsPassword()
    {
        var (context, folder) = await CreateContextAsync();
        try
        {
            context.EmailSettings.Add(new EmailSettingsRecord
            {
                Id = Guid.NewGuid(), Host = "smtp.example.test", Password = "keyring:v1:email.smtp.password:missing"
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            var secrets = new RecordingSecretProtector { Available = false };
            var service = new EmailSettingsService(context, Options.Create(new EmailSettings()), secrets);

            var loaded = await service.GetAsync(TestContext.Current.CancellationToken);

            Assert.Equal(string.Empty, loaded.Password);
            Assert.NotNull(loaded.SecretStorageWarning);
        }
        finally
        {
            await context.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }
}
