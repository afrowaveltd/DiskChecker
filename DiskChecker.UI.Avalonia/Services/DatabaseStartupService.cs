using System;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DiskChecker.UI.Avalonia.Services;

/// <summary>Result of asynchronous database initialization at startup.</summary>
public sealed record DatabaseStartupResult(bool Success, string? ErrorDetail);

/// <summary>
/// Runs database creation and compatibility patching off the UI thread and returns a
/// detailed error instead of crashing startup when the database cannot be opened.
/// </summary>
public sealed class DatabaseStartupService
{
    private readonly IServiceScopeFactory _scopeFactory;

    public DatabaseStartupService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<DatabaseStartupResult> InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DiskCheckerDbContext>();
            await dbContext.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
            await Task.Run(() => SchemaCompatibilityPatcher.Apply(dbContext), cancellationToken)
                .ConfigureAwait(false);
            return new DatabaseStartupResult(true, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DatabaseStartupResult(false, PowerSessionGuard.Describe(ex));
        }
    }
}
