namespace DiskChecker.TUI.Services;

/// <summary>Thread-safe snapshot of the currently running native measurement.</summary>
public sealed record TuiMeasurementActivitySnapshot(
    string TestType,
    string DiskModel,
    double? ProgressPercent,
    string? Phase,
    double? ThroughputMbps,
    double? LatencyMs,
    TimeSpan? Eta);

/// <summary>
/// Process-wide activity mailbox written by measurement callbacks and read by the
/// dashboard's live panel. Updates take a short lock only; no UI code is touched.
/// <see cref="Complete"/> clears the activity on finish, cancellation and errors.
/// </summary>
public static class TuiMeasurementActivityTracker
{
    private static readonly object Gate = new();
    private static TuiMeasurementActivitySnapshot? _current;

    public static void Start(string testType, string diskModel)
    {
        lock (Gate)
        {
            _current = new TuiMeasurementActivitySnapshot(
                testType ?? string.Empty, diskModel ?? string.Empty, null, null, null, null, null);
        }
    }

    public static void Report(
        double? progressPercent,
        string? phase = null,
        double? throughputMbps = null,
        double? latencyMs = null,
        TimeSpan? eta = null)
    {
        lock (Gate)
        {
            if (_current == null) return;
            _current = _current with
            {
                ProgressPercent = progressPercent,
                Phase = phase,
                ThroughputMbps = throughputMbps,
                LatencyMs = latencyMs,
                Eta = eta
            };
        }
    }

    public static void Complete()
    {
        lock (Gate)
        {
            _current = null;
        }
    }

    public static TuiMeasurementActivitySnapshot? Current
    {
        get
        {
            lock (Gate)
            {
                return _current;
            }
        }
    }
}
