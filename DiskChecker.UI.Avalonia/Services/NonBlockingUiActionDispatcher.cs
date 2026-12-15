namespace DiskChecker.UI.Avalonia.Services;

/// <summary>
/// Queues UI updates from worker/measurement threads without blocking them.
/// Actions are drained in FIFO order on the UI thread; only one dispatch is
/// scheduled at a time, so progress bursts cannot create unbounded dispatcher work.
/// </summary>
public sealed class NonBlockingUiActionDispatcher
{
    private readonly object _gate = new();
    private readonly Queue<Action> _queue = new();
    private readonly Action<Action> _schedule;
    private bool _scheduled;
    private bool _stopped;

    /// <param name="schedule">Posts an action to the UI thread (e.g. Dispatcher.UIThread.Post).</param>
    public NonBlockingUiActionDispatcher(Action<Action> schedule)
    {
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
    }

    /// <summary>Enqueues a UI action; returns immediately and never waits for the UI thread.</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        bool scheduleNow;
        lock (_gate)
        {
            if (_stopped) return;
            _queue.Enqueue(action);
            scheduleNow = !_scheduled;
            _scheduled = true;
        }

        if (scheduleNow)
        {
            try
            {
                _schedule(Drain);
            }
            catch
            {
                lock (_gate) { _scheduled = false; }
                throw;
            }
        }
    }

    /// <summary>Stops accepting new actions and discards pending ones (used on view disposal).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            _queue.Clear();
            _scheduled = false;
        }
    }

    /// <summary>Drains queued actions in order on the scheduling/UI thread.</summary>
    private void Drain()
    {
        while (true)
        {
            Action? next = null;
            lock (_gate)
            {
                if (_stopped)
                {
                    _queue.Clear();
                    _scheduled = false;
                    return;
                }

                if (_queue.Count > 0)
                {
                    next = _queue.Dequeue();
                }
                else
                {
                    _scheduled = false;
                    return;
                }
            }

            next();
        }
    }
}
