using System;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SafeDestructiveResultPersistenceServiceTests
{
    private static CoreDriveInfo FakeDrive() => new()
    {
        Path = "/dev/synthetic-safe-persist", Name = "Synthetic SSD", Model = "Synthetic SSD",
        SerialNumber = "SAFE-PERSIST-FIXTURE", TotalSize = 2048, IsPhysical = true
    };

    [Fact]
    public async Task PersistsCardSessionAndConfiguredCertificateInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>().UseSqlite(connection).Options;
        await using var db = new DiskCheckerDbContext(options);
        await db.Database.EnsureCreatedAsync(ct);
        var generator = Substitute.For<ICertificateGenerator>();
        generator.GenerateCertificateAsync(Arg.Any<TestSession>(), Arg.Any<DiskCard>())
            .Returns(_ => Task.FromResult(new DiskCertificate { CertificateNumber = "BASE-UNSET" }));
        var cardService = new DiskCardTestService(db, Substitute.For<IQualityCalculator>(), null, generator);
        var repository = new DiskCardRepository(db);
        var service = new SafeDestructiveResultPersistenceService(cardService, repository, generator);
        var session = new TestSession
        {
            SessionId = Guid.NewGuid(), StartedAt = DateTime.UtcNow.AddMinutes(-5), CompletedAt = DateTime.UtcNow,
            Duration = TimeSpan.FromMinutes(5), TestType = TestType.AbsoluteDestructive, Status = TestStatus.Completed,
            Result = DiskChecker.Core.Models.TestResult.Pass, Grade = "B", Score = 80
        };
        TestSession? observedSession = null;

        var outcome = await service.PersistAsync(FakeDrive(), null, session, (saved, card, certificate) =>
        {
            observedSession = saved;
            certificate.CertificateNumber = "SAFE-TEST-0001";
            certificate.Grade = "B";
            certificate.Score = 80;
            certificate.RecommendationNotes = "Synthetic recommendation";
            return certificate;
        }, ct);

        Assert.Equal(outcome.SessionId, observedSession?.Id);
        Assert.True(outcome.CardId > 0);
        var storedSession = await repository.GetTestSessionWithoutSamplesAsync(outcome.SessionId);
        Assert.NotNull(storedSession);
        Assert.Equal(outcome.CardId, storedSession!.DiskCardId);
        var storedCertificate = await repository.GetCertificateAsync(outcome.Certificate.Id);
        Assert.NotNull(storedCertificate);
        Assert.Equal(outcome.SessionId, storedCertificate!.TestSessionId);
        Assert.Equal(outcome.CardId, storedCertificate.DiskCardId);
        Assert.Equal("SAFE-TEST-0001", storedCertificate.CertificateNumber);
        Assert.Equal("Synthetic recommendation", storedCertificate.RecommendationNotes);
    }

    [Fact]
    public async Task CertificateConfigurationFailureDoesNotStoreCertificate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>().UseSqlite(connection).Options;
        await using var db = new DiskCheckerDbContext(options);
        await db.Database.EnsureCreatedAsync(ct);
        var generator = Substitute.For<ICertificateGenerator>();
        generator.GenerateCertificateAsync(Arg.Any<TestSession>(), Arg.Any<DiskCard>())
            .Returns(_ => Task.FromResult(new DiskCertificate { CertificateNumber = "BASE-UNSET" }));
        var cardService = new DiskCardTestService(db, Substitute.For<IQualityCalculator>(), null, generator);
        var repository = new DiskCardRepository(db);
        var service = new SafeDestructiveResultPersistenceService(cardService, repository, generator);
        var session = new TestSession
        {
            SessionId = Guid.NewGuid(), StartedAt = DateTime.UtcNow, CompletedAt = DateTime.UtcNow,
            TestType = TestType.AbsoluteDestructive, Status = TestStatus.Completed, Result = DiskChecker.Core.Models.TestResult.Pass
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PersistAsync(FakeDrive(), null, session, (_, _, _) => throw new InvalidOperationException("synthetic failure"), ct));

        Assert.Equal(0, await db.DiskCertificates.CountAsync(ct));
        Assert.Equal(1, await db.TestSessions.CountAsync(ct));
    }
}
