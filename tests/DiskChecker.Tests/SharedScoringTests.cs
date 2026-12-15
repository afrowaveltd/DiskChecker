using System;
using System.Collections.Generic;
using System.Linq;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Scoring;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SharedScoringTests
{
    private static SeekTestResult SeekResult(SeekTestType type, double averageLatency, int seekCount = 100,
        int errorCount = 0, double? stdDev = null, double? median = null, double? p99 = null,
        bool completed = true, bool aborted = false, params double[] latencies)
    {
        var samples = latencies.Length > 0
            ? latencies.Select(l => new SeekLatencySample { LatencyMs = l, HasError = false }).ToList()
            : new List<SeekLatencySample> { new() { LatencyMs = averageLatency, HasError = false } };
        return new SeekTestResult
        {
            TestType = type,
            IsCompleted = completed,
            WasAborted = aborted,
            SeekCount = seekCount,
            ErrorCount = errorCount,
            AverageLatencyMs = averageLatency,
            LatencyStdDevMs = stdDev ?? 0,
            MedianLatencyMs = median ?? 0,
            P99LatencyMs = p99 ?? 0,
            Samples = samples
        };
    }

    [Theory]
    [InlineData(10.0, "A")]
    [InlineData(14.9, "A")]
    [InlineData(15.0, "B")]
    [InlineData(20.0, "C")]
    [InlineData(25.0, "D")]
    [InlineData(30.0, "E")]
    [InlineData(60.0, "E")]
    public void SeekScoring_FullStroke_GradesByLatencyBands(double avg, string expectedGrade)
    {
        var result = SeekResult(SeekTestType.FullStroke, avg);

        var evaluation = SeekScoring.Evaluate(result);

        Assert.Equal(expectedGrade, evaluation.Grade);
        if (expectedGrade == "A") Assert.InRange(evaluation.Score, 80, 100);
        if (expectedGrade == "B") Assert.InRange(evaluation.Score, 60, 80);
        if (expectedGrade == "C") Assert.InRange(evaluation.Score, 40, 60);
        if (expectedGrade == "D") Assert.InRange(evaluation.Score, 20, 40);
        if (expectedGrade == "E") Assert.InRange(evaluation.Score, 1, 20);
    }

    [Fact]
    public void SeekScoring_FailedFullStroke_IsZeroAndF()
    {
        var failed = SeekResult(SeekTestType.FullStroke, 8, aborted: true);
        var incomplete = SeekResult(SeekTestType.FullStroke, 8, completed: false);
        var errors = SeekResult(SeekTestType.FullStroke, 8, errorCount: 1);
        var noSamples = SeekResult(SeekTestType.FullStroke, 0);
        noSamples.Samples.Clear();

        foreach (var result in new[] { failed, incomplete, errors, noSamples })
        {
            Assert.Equal("F", SeekScoring.CalculateGrade(result));
            Assert.Equal(0, SeekScoring.CalculateScore(result));
        }
    }

    [Fact]
    public void SeekScoring_Random_MatchesDesktopFormula()
    {
        var result = SeekResult(SeekTestType.Random, 12.0, seekCount: 100, errorCount: 3,
            stdDev: 0, median: 12.0, p99: 12.0);

        var gradeMethod = typeof(DiskChecker.UI.Avalonia.ViewModels.SeekTestViewModel)
            .GetMethod("CalculateSeekGrade", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var scoreMethod = typeof(DiskChecker.UI.Avalonia.ViewModels.SeekTestViewModel)
            .GetMethod("CalculateSeekScore", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(gradeMethod);
        Assert.NotNull(scoreMethod);
        var desktopGrade = (string)gradeMethod!.Invoke(null, new object[] { result })!;
        var desktopScore = (int)scoreMethod!.Invoke(null, new object[] { result })!;

        Assert.Equal(desktopGrade, SeekScoring.CalculateGrade(result));
        Assert.Equal(desktopScore, SeekScoring.CalculateScore(result));
        // Error rate must use SeekCount (3/100 = 3% -> -15), not Samples.Count (1 sample -> -40).
        Assert.Equal(85, SeekScoring.CalculateScore(result));
    }

    [Fact]
    public void SafeDestructiveScoring_MapsWriteSpeedBandsAndHealth()
    {
        Assert.Equal(95, SafeDestructiveScoring.CalculateScore(260, null));
        Assert.Equal(85, SafeDestructiveScoring.CalculateScore(200, null));
        Assert.Equal(10, SafeDestructiveScoring.CalculateScore(10, null));
        Assert.Equal("A", SafeDestructiveScoring.CalculateGrade(95));
        Assert.Equal("F", SafeDestructiveScoring.CalculateGrade(10));

        var smart = new SmartaData { PendingSectorCount = 1 };
        var penalized = SafeDestructiveScoring.CalculateScore(260, smart);
        Assert.InRange(penalized, 0, 34);
    }

    [Fact]
    public void AbsoluteDestructiveScoring_CapsCriticalSmartAndPenalizesErrors()
    {
        var pass1 = new SanitizationResult { WriteSpeedMBps = 200, ReadSpeedMBps = 200, ErrorsDetected = 0 };
        var pass2 = new SanitizationResult { WriteSpeedMBps = 200, ReadSpeedMBps = 200, ErrorsDetected = 0 };
        var seeks = new[]
        {
            SeekResult(SeekTestType.FullStroke, 10, seekCount: 100, stdDev: 1, latencies: Enumerable.Repeat(10.0, 100).ToArray()),
            SeekResult(SeekTestType.Random, 10, seekCount: 100, stdDev: 1, latencies: Enumerable.Repeat(10.0, 100).ToArray())
        };

        var clean = AbsoluteDestructiveScoring.CalculateScore(pass1, pass2, seeks, null);
        Assert.Equal(100, clean);

        pass1.ErrorsDetected = 2;
        var withErrors = AbsoluteDestructiveScoring.CalculateScore(pass1, pass2, seeks, null);
        Assert.Equal(90, withErrors);

        var critical = new SmartaData { UncorrectableErrorCount = 1 };
        var capped = AbsoluteDestructiveScoring.CalculateScore(pass1, pass2, seeks, critical);
        Assert.InRange(capped, 0, 34);
    }
}
