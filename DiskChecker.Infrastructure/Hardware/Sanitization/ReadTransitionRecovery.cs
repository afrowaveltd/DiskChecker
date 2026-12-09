using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>
/// Retry only the first unverified read and only after the previous operation
/// has drained and the device-scoped recovery callback explicitly permits retry.
/// </summary>
internal static class ReadTransitionRecovery
{
    internal static async Task<T> ExecuteAsync<T>(long offset, Func<CancellationToken, Task<T>> read,
        Func<CancellationToken, Task<bool>> recover, int maxRetries, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await read(ct).ConfigureAwait(false); }
            catch (TimeoutException) when (offset == 0 && attempt < maxRetries)
            {
                ct.ThrowIfCancellationRequested();
                if (!await recover(ct).ConfigureAwait(false))
                    throw;
            }
        }
    }
}
