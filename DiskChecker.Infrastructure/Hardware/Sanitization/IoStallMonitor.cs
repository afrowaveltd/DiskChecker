using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>
/// Emits progress while a single disk I/O operation is still outstanding so device stalls are visible.
/// This helper does not start another I/O until the current one completes.
/// </summary>
internal static class IoStallMonitor
{
    internal static readonly TimeSpan DefaultStallReportThreshold = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan DefaultReportInterval = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan DefaultWarningThreshold = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromMinutes(2);

    internal static async Task<MonitoredIoResult<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        Func<TimeSpan, TimeSpan, SanitizationProgress> stalledProgressFactory,
        IProgress<SanitizationProgress>? progress,
        ILogger? logger,
        string phase,
        long offsetBytes,
        CancellationToken cancellationToken,
        TimeSpan? stallReportThreshold = null,
        TimeSpan? reportInterval = null,
        TimeSpan? warningThreshold = null,
        TimeSpan? operationTimeout = null,
        bool drainOnCancellation = false,
        Func<CancellationToken, Task>? timeoutRecovery = null,
        bool usbReadTransition = false)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(stalledProgressFactory);

        var threshold = stallReportThreshold ?? DefaultStallReportThreshold;
        var interval = reportInterval ?? DefaultReportInterval;
        var warningAt = warningThreshold ?? DefaultWarningThreshold;
        var timeout = operationTimeout ?? DefaultOperationTimeout;
        var stopwatch = Stopwatch.StartNew();
        using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var task = operation(operationCancellation.Token);
        var stalledReported = false;
        var warningReported = false;
        TimeSpan totalReportedStall = TimeSpan.Zero;

        try
        {
            while (!task.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var delay = Task.Delay(interval, cancellationToken);
                var completed = await Task.WhenAny(task, delay).ConfigureAwait(false);
                if (completed == task)
                {
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var elapsed = stopwatch.Elapsed;
                if (elapsed >= threshold)
                {
                    var stallDuration = elapsed - threshold;
                    totalReportedStall = stallDuration;
                    stalledReported = true;

                    var sample = stalledProgressFactory(elapsed, stallDuration);
                    sample.IsStalled = true;
                    sample.IsWaitingForDevice = true;
                    sample.CurrentOperationElapsed = elapsed;
                    sample.StallDuration = stallDuration;
                    sample.CurrentSpeedMBps = 0;
                    sample.RawOperationSpeedMBps = 0;
                    sample.StatusDetail ??= $"Waiting for device response... stalled for {stallDuration:g}.";
                    progress?.Report(sample);
                }

                if (!warningReported && elapsed >= warningAt)
                {
                    warningReported = true;
                    logger?.LogWarning(
                        "Disk I/O stall during {Phase} at offset {Offset}. Operation has been outstanding for {Elapsed}.",
                        phase,
                        offsetBytes,
                        elapsed);
                }

                if (timeout > TimeSpan.Zero && elapsed >= timeout)
                {
                    throw new TimeoutException(
                        $"Device did not respond during {phase} at offset {offsetBytes:#,0} for {elapsed:g}.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var value = await task.ConfigureAwait(false);
            stopwatch.Stop();
            return new MonitoredIoResult<T>(value, stopwatch.Elapsed, stalledReported, totalReportedStall);
        }
        catch (Exception failure)
        {
            // Cancellation is a request, not completion. An out-of-band control
            // request may be necessary to release a wedged USB read.
            try { operationCancellation.Cancel(); }
            catch (Exception ex) { logger?.LogWarning(ex, "Unable to request I/O cancellation."); }
            if (drainOnCancellation)
            {
                using var recoveryCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var resetStarted = failure is TimeoutException && timeoutRecovery != null
                    && !cancellationToken.IsCancellationRequested;
                Task recovery = Task.CompletedTask;
                if (resetStarted)
                {
                    recoveryCancellation.CancelAfter(TimeSpan.FromSeconds(10));
                    // Never wait for the data request before submitting recovery.
                    // A driver may serialize or refuse this device control request.
                    recovery = Task.Run(() => timeoutRecovery!(recoveryCancellation.Token), CancellationToken.None);
                }

                var both = Task.WhenAll((Task)task, recovery);
                var draining = Stopwatch.StartNew();
                void ReportDrain()
                {
                    try
                    {
                        var elapsed = stopwatch.Elapsed;
                        var stall = elapsed > threshold ? elapsed - threshold : TimeSpan.Zero;
                        var sample = stalledProgressFactory(elapsed, stall);
                        sample.IsStalled = sample.IsWaitingForDevice = true;
                        sample.CurrentOperationElapsed = elapsed;
                        sample.StallDuration = stall;
                        sample.CurrentSpeedMBps = 0;
                        sample.RawOperationSpeedMBps = 0;
                        sample.RecoveryState = cancellationToken.IsCancellationRequested
                            ? (usbReadTransition ? SanitizationRecoveryState.CancelDisconnectUsb : SanitizationRecoveryState.Cancelling)
                            : resetStarted && draining.Elapsed < TimeSpan.FromSeconds(10)
                                ? SanitizationRecoveryState.ResettingUsb
                                : usbReadTransition ? SanitizationRecoveryState.DisconnectUsb : SanitizationRecoveryState.Draining;
                        sample.StatusDetail = SanitizationRecoveryMessages.Describe(sample.RecoveryState);
                        progress?.Report(sample);
                    }
                    catch (Exception ex) { logger?.LogWarning(ex, "Unable to report cancellation/recovery progress."); }
                }

                // Both requests must finish before either handle or buffer can
                // be released. Never issue another data read during this drain.
                if (!both.IsCompleted || resetStarted) ReportDrain();
                while (!both.IsCompleted)
                {
                    if (await Task.WhenAny(both, Task.Delay(interval)).ConfigureAwait(false) == both)
                        break;
                    ReportDrain();
                }
                try { await both.ConfigureAwait(false); }
                catch { /* preserve original failure/cancellation */ }
            }
            else
            {
                // Observe a late fault even for legacy non-draining callers.
                _ = task.ContinueWith(t => { _ = t.Exception; },
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }
}

internal sealed record MonitoredIoResult<T>(
    T Value,
    TimeSpan OperationElapsed,
    bool WasStalled,
    TimeSpan StallDuration);
