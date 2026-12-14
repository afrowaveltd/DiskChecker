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
        Func<CancellationToken, Task<bool>> recover, int maxRetries, CancellationToken ct,
        Func<Exception, bool>? additionalFailure = null,
        Func<CancellationToken, Task<bool>>? reconnect = null)
    {
        var attempts = 0;
        var reconnected = false;
        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            try { return await read(ct).ConfigureAwait(false); }
            catch (Exception ex) when (offset == 0 && ex is not OperationCanceledException
                && (ex is TimeoutException || additionalFailure?.Invoke(ex) == true))
            {
                ct.ThrowIfCancellationRequested();
                if (!reconnected && attempts < maxRetries)
                {
                    attempts++;
                    if (await recover(ct).ConfigureAwait(false))
                        continue;
                }

                if (!reconnected && reconnect != null && await reconnect(ct).ConfigureAwait(false))
                {
                    reconnected = true;
                    continue;
                }
                throw;
            }
        }
    }
}
