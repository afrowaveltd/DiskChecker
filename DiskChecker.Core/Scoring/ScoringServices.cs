using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Scoring;

/// <summary>Shared score-to-grade bands used by every front end.</summary>
public static class ScoreGradeBands
{
    public static string FromScore(double score) => score switch
    {
        >= 90 => "A",
        >= 80 => "B",
        >= 70 => "C",
        >= 55 => "D",
        >= 40 => "E",
        _ => "F"
    };
}

/// <summary>
/// Authoritative seek test scoring used by Avalonia, TUI and certificates.
/// FullStroke is graded by average latency; Random/Skip by reliability
/// (error rate, CV, tail ratio, outlier rate and extreme latency).
/// </summary>
public static class SeekScoring
{
    public static (string Grade, double Score) Evaluate(SeekTestResult result) =>
        (CalculateGrade(result), CalculateScore(result));

    public static string CalculateGrade(SeekTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.TestType == SeekTestType.FullStroke)
            return CalculateFullStrokeGrade(result);

        return ScoreGradeBands.FromScore(CalculateScore(result));
    }

    public static string CalculateFullStrokeGrade(SeekTestResult result)
    {
        if (!result.IsCompleted || result.WasAborted || result.ErrorCount > 0)
            return "F";

        var successful = result.Samples.Where(s => !s.HasError && s.LatencyMs > 0).ToList();
        if (successful.Count == 0)
            return "F";

        var avg = result.AverageLatencyMs > 0
            ? result.AverageLatencyMs
            : successful.Average(s => s.LatencyMs);

        if (avg < 15) return "A";
        if (avg < 20) return "B";
        if (avg < 25) return "C";
        if (avg < 30) return "D";
        return "E";
    }

    public static int CalculateFullStrokeScore(SeekTestResult result)
    {
        if (!result.IsCompleted || result.WasAborted || result.ErrorCount > 0)
            return 0;

        var successful = result.Samples.Where(s => !s.HasError && s.LatencyMs > 0).ToList();
        if (successful.Count == 0)
            return 0;

        var avg = result.AverageLatencyMs > 0
            ? result.AverageLatencyMs
            : successful.Average(s => s.LatencyMs);

        if (avg < 15) return (int)Math.Round(100 - (avg / 15.0) * 20.0);
        if (avg < 20) return (int)Math.Round(80 - ((avg - 15) / 5.0) * 20.0);
        if (avg < 25) return (int)Math.Round(60 - ((avg - 20) / 5.0) * 20.0);
        if (avg < 30) return (int)Math.Round(40 - ((avg - 25) / 5.0) * 20.0);
        return Math.Max(1, (int)Math.Round(20 - (avg - 30) * 0.5));
    }

    public static int CalculateScore(SeekTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.TestType == SeekTestType.FullStroke)
            return CalculateFullStrokeScore(result);

        var successful = result.Samples.Where(s => !s.HasError && s.LatencyMs > 0).ToList();
        if (successful.Count == 0)
            return result.ErrorCount > 0 ? 0 : 50; // no data = neutral

        var latencies = successful.Select(s => s.LatencyMs).ToList();
        var avg = latencies.Average();
        var stdDev = result.LatencyStdDevMs;
        if (stdDev <= 0 && latencies.Count > 1)
            stdDev = Math.Sqrt(latencies.Sum(l => (l - avg) * (l - avg)) / latencies.Count);

        double score = 100;

        var errorRate = (double)result.ErrorCount / Math.Max(1, result.SeekCount);
        if (errorRate > 0.10) score -= 40;
        else if (errorRate > 0.05) score -= 25;
        else if (errorRate > 0.02) score -= 15;
        else if (errorRate > 0) score -= 5;

        if (avg > 0 && stdDev > 0)
        {
            var cv = stdDev / avg;
            if (cv > 0.50) score -= 30;
            else if (cv > 0.30) score -= 20;
            else if (cv > 0.20) score -= 10;
            else if (cv > 0.10) score -= 3;
        }

        var ordered = latencies.OrderBy(l => l).ToList();
        var median = result.MedianLatencyMs > 0 ? result.MedianLatencyMs : SortedPercentile(ordered, 0.50);
        var p99 = result.P99LatencyMs > 0 ? result.P99LatencyMs : SortedPercentile(ordered, 0.99);
        if (median > 0 && p99 > 0)
        {
            var tailRatio = p99 / median;
            if (tailRatio > 5.0) score -= 25;
            else if (tailRatio > 3.0) score -= 15;
            else if (tailRatio > 2.0) score -= 8;
            else if (tailRatio > 1.5) score -= 3;
        }

        if (stdDev > 0)
        {
            var outlierThreshold = avg + 2 * stdDev;
            var outlierCount = latencies.Count(l => l > outlierThreshold);
            var outlierRate = (double)outlierCount / latencies.Count;
            if (outlierRate > 0.10) score -= 20;
            else if (outlierRate > 0.05) score -= 10;
            else if (outlierRate > 0.02) score -= 5;
        }

        if (avg > 100) score -= 15;
        else if (avg > 60) score -= 5;

        return Math.Max(0, (int)Math.Clamp(score, 0, 100));
    }

    private static double SortedPercentile(List<double> sorted, double percentile)
    {
        if (sorted.Count == 0) return 0;
        if (sorted.Count == 1) return sorted[0];
        double index = percentile * (sorted.Count - 1);
        int lower = (int)Math.Floor(index);
        int upper = (int)Math.Ceiling(index);
        if (lower == upper) return sorted[lower];
        double fraction = index - lower;
        return sorted[lower] + fraction * (sorted[upper] - sorted[lower]);
    }
}

/// <summary>Shared safe-destructive health classification.</summary>
public enum SafeDestructiveHealth
{
    Healthy,
    Warning,
    Critical
}

/// <summary>Shared safe destructive scoring (write-speed bands + SMART ceilings).</summary>
public static class SafeDestructiveScoring
{
    public static string CalculateGrade(double score) => ScoreGradeBands.FromScore(score);

    public static SafeDestructiveHealth EvaluateHealth(SmartaData? smart)
    {
        if (smart == null) return SafeDestructiveHealth.Healthy;
        var realloc = smart.ReallocatedSectorCount ?? 0;
        var pending = smart.PendingSectorCount ?? 0;
        var uncorr = smart.UncorrectableErrorCount ?? 0;
        var media = smart.MediaErrors ?? 0;
        if (smart.IsFailing || pending > 0 || uncorr > 0 || media > 0 || realloc > 50)
            return SafeDestructiveHealth.Critical;
        return realloc > 0 ? SafeDestructiveHealth.Warning : SafeDestructiveHealth.Healthy;
    }

    public static int CalculateScore(double averageWriteSpeedMBps, SmartaData? smart)
    {
        double score = averageWriteSpeedMBps switch
        {
            >= 250 => 95,
            >= 200 => 85,
            >= 150 => 70,
            >= 100 => 55,
            >= 60 => 40,
            >= 30 => 25,
            _ => 10
        };

        if (smart != null)
        {
            var realloc = smart.ReallocatedSectorCount ?? 0;
            var pending = smart.PendingSectorCount ?? 0;
            var uncorr = smart.UncorrectableErrorCount ?? 0;
            var media = smart.MediaErrors ?? 0;
            score -= Math.Min(40, realloc * 3.0);
            score -= Math.Min(55, pending * 18.0);
            score -= Math.Min(55, uncorr * 15.0);
            score -= Math.Min(55, media * 15.0);
            if (pending > 0 || uncorr > 0 || media > 0 || smart.IsFailing) score = Math.Min(score, 34);
            else if (realloc > 50) score = Math.Min(score, 49);
            else if (realloc > 0) score = Math.Min(score, 79);
        }

        return (int)Math.Clamp(score, 0, 100);
    }
}

/// <summary>Shared absolute destructive scoring used by Avalonia and TUI.</summary>
public static class AbsoluteDestructiveScoring
{
    public static string CalculateGrade(double score) => ScoreGradeBands.FromScore(score);

    public static double CalculateScore(
        SanitizationResult? pass1,
        SanitizationResult? pass2,
        IEnumerable<SeekTestResult>? seekResults,
        SmartaData? smart,
        double anomalyPenalty = 0)
    {
        double score = 100;
        var totalErrors = (pass1?.ErrorsDetected ?? 0) + (pass2?.ErrorsDetected ?? 0);
        score -= totalErrors * 5;

        if (pass1 != null && pass2 != null && pass1.WriteSpeedMBps > 0 && pass2.WriteSpeedMBps > 0)
        {
            var writeDegradation = (1 - pass2.WriteSpeedMBps / pass1.WriteSpeedMBps) * 100;
            if (writeDegradation > 5) score -= (writeDegradation - 5) * 2;
        }

        var allSeekResults = (seekResults ?? Enumerable.Empty<SeekTestResult>())
            .Where(r => r != null && r.Samples != null).ToList();
        var allSeekSamples = allSeekResults
            .SelectMany(r => r.Samples.Where(s => !s.HasError && s.LatencyMs > 0)).ToList();

        if (allSeekSamples.Count > 0)
        {
            var latencies = allSeekSamples.Select(s => s.LatencyMs).ToList();
            var avgLatency = latencies.Average();
            var stdDev = Math.Sqrt(latencies.Average(l => Math.Pow(l - avgLatency, 2)));

            var totalSeekErrors = allSeekResults.Sum(r => r.ErrorCount);
            var totalSeekCount = allSeekResults.Sum(r => r.SeekCount);
            if (totalSeekCount > 0)
            {
                var errorRate = (double)totalSeekErrors / totalSeekCount;
                if (errorRate > 0.10) score -= 30;
                else if (errorRate > 0.05) score -= 20;
                else if (errorRate > 0.02) score -= 10;
                else if (errorRate > 0) score -= 3;
            }

            if (avgLatency > 0 && stdDev > 0)
            {
                var cv = stdDev / avgLatency;
                if (cv > 0.50) score -= 25;
                else if (cv > 0.30) score -= 15;
                else if (cv > 0.20) score -= 8;
                else if (cv > 0.10) score -= 2;
            }

            if (stdDev > 0)
            {
                var outlierThreshold = avgLatency + 2 * stdDev;
                var outlierCount = latencies.Count(l => l > outlierThreshold);
                var outlierRate = (double)outlierCount / latencies.Count;
                if (outlierRate > 0.10) score -= 15;
                else if (outlierRate > 0.05) score -= 8;
                else if (outlierRate > 0.02) score -= 3;
            }

            if (avgLatency > 100) score -= 10;
            else if (avgLatency > 60) score -= 3;
        }

        if (smart != null)
        {
            var realloc = smart.ReallocatedSectorCount ?? 0;
            var pending = smart.PendingSectorCount ?? 0;
            var uncorr = smart.UncorrectableErrorCount ?? 0;
            var media = smart.MediaErrors ?? 0;
            score -= Math.Min(40, realloc * 3.0);
            score -= Math.Min(55, pending * 18.0);
            score -= Math.Min(55, uncorr * 15.0);
            score -= Math.Min(55, media * 15.0);
            if (pending > 0 || uncorr > 0 || media > 0 || smart.IsFailing) score = Math.Min(score, 34);
            else if (realloc > 50) score = Math.Min(score, 49);
            else if (realloc > 0) score = Math.Min(score, 79);
        }

        score -= Math.Max(0, anomalyPenalty);
        return Math.Clamp(score, 0, 100);
    }
}
