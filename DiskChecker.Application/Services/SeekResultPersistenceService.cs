using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Scoring;

namespace DiskChecker.Application.Services;

/// <summary>Identifiers and summary produced after a completed seek test is persisted.</summary>
public sealed record SeekPersistenceOutcome(
    int CardId,
    int SessionId,
    int CertificateId,
    string Grade,
    double Score,
    string? PdfPath);

/// <summary>
/// Persists a completed seek test (session, latency samples and certificate) using the
/// same shared scoring and certificate pipeline as the desktop and classic TUI screens.
/// Callers own the lifetime of the returned selections and user-facing status text.
/// </summary>
public class SeekResultPersistenceService
{
    private readonly DiskCardTestService _cardService;
    private readonly IDiskCardRepository _repository;
    private readonly ICertificateGenerator _certificateGenerator;

    public SeekResultPersistenceService(
        DiskCardTestService cardService,
        IDiskCardRepository repository,
        ICertificateGenerator certificateGenerator)
    {
        _cardService = cardService ?? throw new ArgumentNullException(nameof(cardService));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _certificateGenerator = certificateGenerator ?? throw new ArgumentNullException(nameof(certificateGenerator));
    }

    public async Task<SeekPersistenceOutcome> PersistAsync(
        CoreDriveInfo disk,
        SmartaData? smart,
        SeekTestResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(result);

        cancellationToken.ThrowIfCancellationRequested();
        var card = await _cardService.GetOrCreateCardAsync(disk, smart, cancellationToken)
            .ConfigureAwait(false);
        var evaluation = SeekScoring.Evaluate(result);
        var grade = (Grade: evaluation.Grade, Score: (int)Math.Round(evaluation.Score));
        var session = new TestSession
        {
            DiskCardId = card.Id,
            SessionId = Guid.NewGuid(),
            TestType = TestType.Seek,
            StartedAt = result.StartedAtUtc,
            CompletedAt = DateTime.UtcNow,
            Duration = result.Duration,
            Status = TestStatus.Completed,
            IsDestructive = false,
            Result = TestResult.Pass,
            Grade = grade.Grade,
            Score = grade.Score,
            Notes = $"Seek test: {result.TestType}, {result.SeekCount} seeků, avg {result.AverageLatencyMs:F2} ms",
            SmartBefore = smart,
            AverageReadSpeedMBps = 0,
        };

        session = await _repository.CreateTestSessionAsync(session).ConfigureAwait(false);
        await _repository.CreateSeekSamplesAsync(session.Id, result.TestType, result.Samples)
            .ConfigureAwait(false);

        var certificate = await _certificateGenerator.GenerateCertificateAsync(session, card)
            .ConfigureAwait(false);
        certificate.CertificateNumber = $"SEEK-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..24];
        certificate.TestType = "Seek test (" + result.TestType + ")";
        certificate.SeekAvgLatencyMs = result.AverageLatencyMs;
        certificate.SeekMinLatencyMs = result.MinLatencyMs;
        certificate.SeekMaxLatencyMs = result.MaxLatencyMs;
        certificate.SeekStdDevLatencyMs = result.LatencyStdDevMs;
        certificate.SeekMedianLatencyMs = result.MedianLatencyMs;
        certificate.SeekP95LatencyMs = result.P95LatencyMs;
        certificate.SeekP99LatencyMs = result.P99LatencyMs;
        certificate.SeekTotalCount = result.Samples.Count;
        certificate.SeekErrorCount = result.ErrorCount;
        certificate.SeekTestSummary =
            $"{result.TestType}: {result.SeekCount} seeků, avg {result.AverageLatencyMs:F2} ms, p95 {result.P95LatencyMs:F2} ms";
        await _repository.CreateCertificateAsync(certificate).ConfigureAwait(false);

        return new SeekPersistenceOutcome(
            card.Id,
            session.Id,
            certificate.Id,
            grade.Grade,
            session.Score,
            certificate.PdfPath);
    }
}
