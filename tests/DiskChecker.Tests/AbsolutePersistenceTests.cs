using System;
using System.IO;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class AbsolutePersistenceTests
{
    [Fact]
    public async Task AbsoluteSavePreservesRunIdentityAndStartAndIsIdempotent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>().UseSqlite(connection).Options;
        await using var db = new DiskCheckerDbContext(options);
        await db.Database.EnsureCreatedAsync(ct);
        var service = new DiskCardTestService(db, Substitute.For<IQualityCalculator>(), null, Substitute.For<ICertificateGenerator>());
        var drive = FakeDrive();
        var run = Guid.NewGuid();
        var start = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        var session = MakeSession(run, start);
        var saved = await service.SaveAbsoluteDestructiveAsync(drive, session, ct);
        Assert.Equal(run, saved.SessionId);
        Assert.Equal(start, saved.StartedAt);
        Assert.True(await service.IsRecoveryRunDurableAsync(run, TestType.AbsoluteDestructive, null, ct));
        db.ChangeTracker.Clear();
        var retry = await service.SaveAbsoluteDestructiveAsync(drive, MakeSession(run, start), ct);
        Assert.Equal(saved.Id, retry.Id);
        Assert.Equal(1, await db.TestSessions.CountAsync(ct));
        Assert.Equal(1, (await db.DiskCards.SingleAsync(ct)).TestCount);
        Assert.Equal(2000L, retry.BytesWritten);
        Assert.Equal("{\"Pass\":2}", retry.Sanitize2ResultJson);
    }

    [Fact]
    public async Task FailedInsertRetainsJournalAndRetryDoesNotDoubleCount()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Path.Combine(Path.GetTempPath(), "DiskChecker-Absolute-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(ct);
            var options = new DbContextOptionsBuilder<DiskCheckerDbContext>().UseSqlite(connection).Options;
            await using var db = new DiskCheckerDbContext(options);
            await db.Database.EnsureCreatedAsync(ct);
            var service = new DiskCardTestService(db, Substitute.For<IQualityCalculator>(), null, Substitute.For<ICertificateGenerator>());
            var drive = FakeDrive();
            var journal = new LongTestRecoveryJournal(drive, "AbsoluteDestructive", directoryOverride: folder);
            var start = DateTime.UtcNow.AddHours(-2);
            journal.FinishAbsoluteDestructive(MakeSession(journal.RunId, start));

            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_absolute BEFORE INSERT ON TestSessions BEGIN SELECT RAISE(ABORT, 'synthetic write failure'); END;", ct);
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                service.SaveAbsoluteDestructiveAsync(drive, MakeSession(journal.RunId, start), ct));
            Assert.False(await service.IsRecoveryRunDurableAsync(journal.RunId, TestType.AbsoluteDestructive, cancellationToken: ct));
            Assert.Equal(0, await db.TestSessions.CountAsync(ct));
            Assert.Equal(0, (await db.DiskCards.SingleAsync(ct)).TestCount);
            Assert.Equal(journal.RunId, Assert.Single(LongTestRecoveryJournal.Inspect(folder)).Snapshot!.FinalAbsoluteSession!.SessionId);

            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_absolute;", ct);
            var saved = await service.SaveAbsoluteDestructiveAsync(drive, MakeSession(journal.RunId, start), ct);
            Assert.Equal(journal.RunId, saved.SessionId);
            Assert.Equal(1, (await db.DiskCards.SingleAsync(ct)).TestCount);
            journal.MarkDatabaseSaved(saved.SessionId);
            Assert.True(File.Exists(journal.FilePath));
            Assert.False(journal.DeleteAfterVerification(_ => true));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task RecoveryGuidCannotBeReusedForDifferentDiskOnSamePath()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>().UseSqlite(connection).Options;
        await using var db = new DiskCheckerDbContext(options);
        await db.Database.EnsureCreatedAsync(ct);
        var service = new DiskCardTestService(db, Substitute.For<IQualityCalculator>(), null, Substitute.For<ICertificateGenerator>());
        var run = Guid.NewGuid();
        var start = DateTime.UtcNow.AddHours(-2);
        await service.SaveAbsoluteDestructiveAsync(FakeDrive(), MakeSession(run, start), ct);
        var other = FakeDrive();
        other.SerialNumber = "ABSOLUTE-DIFFERENT-FIXTURE";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAbsoluteDestructiveAsync(other, MakeSession(run, start), ct));
        Assert.Equal(1, await db.TestSessions.CountAsync(ct));
        Assert.Equal(1, await db.DiskCards.CountAsync(ct));
    }

    [Fact]
    public void AbsoluteTerminalEvidenceSurvivesWithoutDatabase()
    {
        var folder = Path.Combine(Path.GetTempPath(), "DiskChecker-Absolute-" + Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new LongTestRecoveryJournal(FakeDrive(), "AbsoluteDestructive", directoryOverride: folder);
            var session = MakeSession(journal.RunId, DateTime.UtcNow.AddHours(-2));
            journal.FinishAbsoluteDestructive(session);
            var saved = Assert.Single(LongTestRecoveryJournal.Inspect(folder)).Snapshot!;
            Assert.Equal(LongTestRecoveryState.Completed, saved.State);
            Assert.Equal(journal.RunId, saved.FinalAbsoluteSession!.SessionId);
            Assert.Equal(session.SeekResultsJson, saved.FinalAbsoluteSession.SeekResultsJson);
            Assert.Equal(session.Sanitize2ResultJson, saved.FinalAbsoluteSession.Sanitize2ResultJson);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    private static CoreDriveInfo FakeDrive() => new()
    {
        Path = "/dev/nonexistent-absolute-test", Name = "Synthetic HDD",
        Model = "Synthetic HDD", SerialNumber = "ABSOLUTE-FIXTURE-ONLY",
        TotalSize = 1000, IsPhysical = true
    };

    private static TestSession MakeSession(Guid run, DateTime start) => new()
    {
        SessionId = run, StartedAt = start, CompletedAt = start.AddHours(2),
        Duration = TimeSpan.FromHours(2), TestType = TestType.AbsoluteDestructive,
        Status = TestStatus.Completed, Result = DiskChecker.Core.Models.TestResult.Pass, IsDestructive = true,
        Grade = "A", Score = 93, BytesWritten = 2000, BytesRead = 2000,
        SeekResultsJson = "{\"FullStroke\":{}}", Sanitize1ResultJson = "{\"Pass\":1}",
        Sanitize2ResultJson = "{\"Pass\":2}"
    };
}
