using System;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>
/// Shared watchdog for raw image restoration and readback. Does not replay
/// arbitrary writes or reopen a device path. The native operation must drain
/// before the caller may dispose its stream or attempt emergency restoration.
/// </summary>
public static class DiskStreamIoWatchdog
{
    public static async Task<T> RunAsync<T>(Func<T> operation, string phase, long offset,
        Action<string>? onWait, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var result = await IoStallMonitor.ExecuteAsync(
            token => OperatingSystem.IsWindows()
                ? WindowsSynchronousIo.RunAsync(operation, token)
                : Task.Run(operation, token),
            (elapsed, stall) => new SanitizationProgress
            {
                Phase = phase, BytesProcessed = offset,
                StatusDetail = $"{phase}: waiting for device response ({elapsed:g}).",
                CurrentOperationElapsed = elapsed, StallDuration = stall
            },
            onWait is null ? null : new WaitProgress(onWait),
            logger: null, phase, offset, ct, drainOnCancellation: true).ConfigureAwait(false);
        return result.Value;
    }

    private sealed class WaitProgress(Action<string> report) : IProgress<SanitizationProgress>
    {
        public void Report(SanitizationProgress value) => report(value.StatusDetail ?? value.Phase);
    }
}
