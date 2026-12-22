using DiskChecker.Core.Interfaces;

namespace DiskChecker.Infrastructure.Hardware;

/// <summary>
/// Applies persisted SMART runtime settings (cache TTL and probe timeout) to a provider.
/// Used at startup before the first SMART call and after settings are changed.
/// </summary>
public static class SmartProviderSettings
{
    public static async Task ApplyPersistedAsync(
        IAdvancedSmartaProvider provider,
        ISettingsService settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(settings);

        int ttlMinutes = await settings.GetSmartCacheTtlMinutesAsync().ConfigureAwait(false);
        await provider.SetCacheTtlMinutesAsync(ttlMinutes, cancellationToken).ConfigureAwait(false);
        int timeoutSeconds = await settings.GetSmartProbeTimeoutSecondsAsync().ConfigureAwait(false);
        await provider.SetProbeTimeoutSecondsAsync(timeoutSeconds, cancellationToken).ConfigureAwait(false);
    }

    public static void ApplyPersisted(IAdvancedSmartaProvider provider, ISettingsService settings) =>
        ApplyPersistedAsync(provider, settings).GetAwaiter().GetResult();
}
