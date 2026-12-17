using System.Collections.Generic;
using System.Text.Json;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SeekResultStorageTests
{
    [Fact]
    public void SerializeSummary_ExcludesSamplesButKeepsMetrics()
    {
        var result = new SeekTestResult
        {
            TestType = SeekTestType.Random,
            SeekCount = 1000,
            AverageLatencyMs = 12.5,
            P95LatencyMs = 24,
            ErrorCount = 2,
            IsCompleted = true,
            Samples = new List<SeekLatencySample>
            {
                new() { Index = 1, LatencyMs = 11.11 },
                new() { Index = 2, LatencyMs = 99.99 }
            }
        };

        var json = SeekResultStorage.SerializeSummary(result);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(12.5, root.GetProperty("AverageLatencyMs").GetDouble());
        Assert.Equal(1000, root.GetProperty("SeekCount").GetInt32());
        Assert.Equal(0, root.GetProperty("Samples").GetArrayLength());
        Assert.DoesNotContain("99.99", json, System.StringComparison.Ordinal);
        var roundTrip = JsonSerializer.Deserialize<SeekTestResult>(json);
        Assert.NotNull(roundTrip);
        Assert.Empty(roundTrip!.Samples);
        Assert.Equal(12.5, roundTrip.AverageLatencyMs);
    }
}
