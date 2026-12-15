using System.Diagnostics;

namespace DiskChecker.Infrastructure.Hardware;

internal sealed record SeekIoRunResult(
    bool Completed,
    bool IsCanceled,
    bool Value,
    Exception? Error,
    double ElapsedMs,
    Task<bool>? PendingTask);

/// <summary>
/// Serializes one direct-device seek operation at a time. A timed-out or cancelled native
/// call cannot be interrupted safely, so the lease refuses to start another operation and
/// defers buffer/handle cleanup until the in-flight task has drained.
/// </summary>
internal sealed class SeekIoLease
{
    private Task<bool>? _pendingIo;
    private int _cleanedUp;

    internal bool HasPendingIo => _pendingIo is { IsCompleted: false };

    internal SeekIoRunResult Run(Func<bool> operation, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (_pendingIo != null)
        {
            throw new InvalidOperationException(
                "Previous seek I/O is still in flight; refusing to reuse the device buffer or handle.");
        }

        Exception? error = null;
        var task = Task.Run(() =>
        {
            try
            {
                return operation();
            }
            catch (Exception ex)
            {
                error = ex;
                return false;
            }
        });

        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (task.Wait(timeout, cancellationToken))
            {
                stopwatch.Stop();
                return new SeekIoRunResult(true, false, task.Result, error, stopwatch.Elapsed.TotalMilliseconds, null);
            }

            stopwatch.Stop();
            _pendingIo = task;
            return new SeekIoRunResult(false, false, false, null, stopwatch.Elapsed.TotalMilliseconds, task);
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            if (!task.IsCompleted)
            {
                _pendingIo = task;
                return new SeekIoRunResult(
                    false, true, false, null, stopwatch.Elapsed.TotalMilliseconds, task);
            }

            return new SeekIoRunResult(false, true, false, null, stopwatch.Elapsed.TotalMilliseconds, null);
        }
    }

    internal void Cleanup(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        if (Interlocked.Exchange(ref _cleanedUp, 1) != 0)
        {
            return;
        }

        var pending = _pendingIo;
        if (pending != null && !pending.IsCompleted)
        {
            _ = pending.ContinueWith(
                _ =>
                {
                    _pendingIo = null;
                    cleanup();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return;
        }

        _pendingIo = null;
        cleanup();
    }
}
