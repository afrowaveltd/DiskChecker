using DiskChecker.Core.Models;

namespace DiskChecker.Application.Services;

/// <summary>Identifiers created when a surface test result is stored in history.</summary>
public sealed record SurfacePersistenceOutcome(int CardId, int SessionId);

/// <summary>
/// Persists a completed surface test (card, session and samples) through the shared
/// <see cref="DiskCardTestService"/> so native and classic TUI paths store identical data.
/// </summary>
public class SurfaceResultPersistenceService
{
    private readonly DiskCardTestService _cardService;

    public SurfaceResultPersistenceService(DiskCardTestService cardService)
    {
        _cardService = cardService ?? throw new ArgumentNullException(nameof(cardService));
    }

    public async Task<SurfacePersistenceOutcome> PersistAsync(
        CoreDriveInfo disk,
        SmartaData? smart,
        SurfaceTestResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();

        var card = await _cardService.GetOrCreateCardAsync(disk, smart, cancellationToken)
            .ConfigureAwait(false);
        var session = await _cardService.SaveSurfaceTestAsync(card, result, smart, cancellationToken)
            .ConfigureAwait(false);
        return new SurfacePersistenceOutcome(card.Id, session.Id);
    }
}
