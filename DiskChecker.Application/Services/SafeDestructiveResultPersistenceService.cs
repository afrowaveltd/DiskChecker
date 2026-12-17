using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.Application.Services;

/// <summary>Outcome of persisting a completed safe destructive test.</summary>
public sealed record SafeDestructivePersistenceOutcome(
    int CardId,
    int SessionId,
    DiskCertificate Certificate);

/// <summary>
/// Shared persistence pipeline for completed safe destructive tests: resolves or creates the
/// disk card, stores the test session, generates the base certificate, lets the caller fill
/// test-specific certificate fields, links the certificate to the stored session/card and saves it.
/// </summary>
public class SafeDestructiveResultPersistenceService
{
    private readonly DiskCardTestService _cardService;
    private readonly IDiskCardRepository _repository;
    private readonly ICertificateGenerator _certificateGenerator;

    public SafeDestructiveResultPersistenceService(
        DiskCardTestService cardService,
        IDiskCardRepository repository,
        ICertificateGenerator certificateGenerator)
    {
        _cardService = cardService ?? throw new ArgumentNullException(nameof(cardService));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _certificateGenerator = certificateGenerator ?? throw new ArgumentNullException(nameof(certificateGenerator));
    }

    /// <summary>Persists the session and configured certificate in a single ordered pipeline.</summary>
    public async Task<SafeDestructivePersistenceOutcome> PersistAsync(
        CoreDriveInfo disk,
        SmartaData? smart,
        TestSession session,
        Func<TestSession, DiskCard, DiskCertificate, DiskCertificate>? configureCertificate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(session);
        cancellationToken.ThrowIfCancellationRequested();

        var card = await _cardService.GetOrCreateCardAsync(disk, smart, cancellationToken)
            .ConfigureAwait(false);
        session.DiskCardId = card.Id;
        session = await _repository.CreateTestSessionAsync(session).ConfigureAwait(false);

        var certificate = await _certificateGenerator.GenerateCertificateAsync(session, card)
            .ConfigureAwait(false);
        if (configureCertificate != null)
            certificate = configureCertificate(session, card, certificate);

        certificate.TestSessionId = session.Id;
        certificate.DiskCardId = card.Id;
        certificate = await _repository.CreateCertificateAsync(certificate).ConfigureAwait(false);

        return new SafeDestructivePersistenceOutcome(card.Id, session.Id, certificate);
    }
}
