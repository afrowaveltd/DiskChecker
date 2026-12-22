using System.Text.Json;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>
/// Produces the bounded summary stored in TestSession.SeekResultsJson. Per-sample
/// latencies are authoritative in SeekSamples rows and must not be duplicated in JSON.
/// </summary>
public static class SeekResultStorage
{
    public static SeekTestResult Summarize(SeekTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new SeekTestResult
        {
            TestId = result.TestId,
            StartedAtUtc = result.StartedAtUtc,
            CompletedAtUtc = result.CompletedAtUtc,
            DriveModel = result.DriveModel,
            DriveSerialNumber = result.DriveSerialNumber,
            DrivePath = result.DrivePath,
            DriveTotalBytes = result.DriveTotalBytes,
            PowerOnHours = result.PowerOnHours,
            SmartaData = result.SmartaData,
            TestType = result.TestType,
            SeekCount = result.SeekCount,
            SkipSegments = result.SkipSegments,
            AverageLatencyMs = result.AverageLatencyMs,
            MinLatencyMs = result.MinLatencyMs,
            MaxLatencyMs = result.MaxLatencyMs,
            LatencyStdDevMs = result.LatencyStdDevMs,
            MedianLatencyMs = result.MedianLatencyMs,
            P95LatencyMs = result.P95LatencyMs,
            P99LatencyMs = result.P99LatencyMs,
            ErrorCount = result.ErrorCount,
            Duration = result.Duration,
            IsCompleted = result.IsCompleted,
            WasAborted = result.WasAborted,
            Notes = result.Notes,
            Recommendation = result.Recommendation,
            Samples = new List<SeekLatencySample>()
        };
    }

    public static string SerializeSummary(SeekTestResult result) =>
        JsonSerializer.Serialize(Summarize(result));
}
