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
    private static readonly TuiLiveSeries ThroughputSeries = new(120);
    private static readonly TuiLiveSeries LatencySeries = new(120);

    public static void Start(string testType, string diskModel)
    {
        lock (Gate)
        {
            ThroughputSeries.Clear();
            LatencySeries.Clear();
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
            // Bounded O(1) appends; missing values stay null so the chart shows real gaps.
            ThroughputSeries.Add(throughputMbps);
            LatencySeries.Add(latencyMs);
        }
    }

    public static void Complete()
    {
        lock (Gate)
        {
            _current = null;
            ThroughputSeries.Clear();
            LatencySeries.Clear();
        }
    }

    /// <summary>Immutable chronological snapshots for the dashboard live charts.</summary>
    public static (IReadOnlyList<double?> Throughput, IReadOnlyList<double?> Latency) GetSeriesSnapshots(int maxPoints = 0) =>
        (ThroughputSeries.Snapshot(maxPoints), LatencySeries.Snapshot(maxPoints));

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
