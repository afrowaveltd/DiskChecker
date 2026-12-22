using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiSeekNativeTests
{
    private static CoreDriveInfo Disk() => new()
    {
        Name = "Synthetic HDD", Path = "/dev/synth0", TotalSize = 1024L * 1024 * 1024,
        SupportsSmart = true
    };

    private static SeekTestRecommendation Recommendation() => new()
    {
        RecommendedType = SeekTestType.Random,
        RecommendedSeekCount = 1500,
        RecommendedSkipSegments = 777,
        MaxSafeSeekCount = 5000,
        Rationale = "Synthetic rationale"
    };

    [Fact]
    public void BuildRequestUsesRecommendationAndBoundedTimeout()
    {
        var request = TuiSeekModel.BuildRequest(Disk(), Recommendation());

        Assert.Equal("Synthetic HDD", request.Drive.Name);
        Assert.Equal(SeekTestType.Random, request.TestType);
        Assert.Equal(1500, request.SeekCount);
        Assert.Equal(777, request.SkipSegments);
        Assert.Equal(4096, request.BlockSizeBytes);
        Assert.True(request.CollectLatencySamples);
        Assert.Equal(180, request.TimeoutSeconds);
    }

    [Fact]
    public void DefaultSeekTypeIsFullStrokeWithVProfileDescription()
    {
        using var harness = TestHarness.Create(language: "en");
        var request = TuiSeekModel.BuildRequest(Disk(), (SeekTestRecommendation?)null, SeekTestType.FullStroke);
        Assert.Equal(SeekTestType.FullStroke, request.TestType);
        Assert.Equal(1000, request.SeekCount);
        Assert.Equal(1000, request.SkipSegments);
        Assert.Contains("V profile", TuiSeekModel.TypeDescription(SeekTestType.FullStroke, harness.Context));
        Assert.Equal(SeekTestType.Random, TuiSeekModel.NextType(SeekTestType.FullStroke));
        Assert.Equal(SeekTestType.Skip, TuiSeekModel.NextType(SeekTestType.Random));
        Assert.Equal(SeekTestType.FullStroke, TuiSeekModel.NextType(SeekTestType.Skip));
    }

    [Fact]
    public void SelectedSeekTypeOverridesRecommendationTypeAndCount()
    {
        var recommendation = Recommendation();
        var selected = TuiSeekModel.BuildRequest(Disk(), recommendation, SeekTestType.FullStroke);

        Assert.Equal(SeekTestType.FullStroke, selected.TestType);
        Assert.Equal(1000, selected.SeekCount);
        Assert.Equal(777, selected.SkipSegments);

        var recommended = TuiSeekModel.BuildRequest(Disk(), recommendation, SeekTestType.Random);
        Assert.Equal(SeekTestType.Random, recommended.TestType);
        Assert.Equal(1500, recommended.SeekCount);

        var skip = TuiSeekModel.BuildRequest(Disk(), recommendation, SeekTestType.Skip);
        Assert.Equal(SeekTestType.Skip, skip.TestType);
        Assert.Equal(1000, skip.SeekCount);
    }

    [Fact]
    public void ProgressStateUpdatesAndFormatsRealMeasurements()
    {
        using var harness = TestHarness.Create(language: "en");
        var state = new TuiSeekProgressState();

        Assert.Contains("Ready to start", TuiSeekModel.FormatProgress(state.Snapshot(), harness.Context));

        state.Update(new SeekTestProgress
        {
            PercentComplete = 42.5,
            SeeksCompleted = 425,
            TotalSeeks = 1000,
            CurrentAverageLatencyMs = 12.34,
            Elapsed = TimeSpan.FromSeconds(3)
        });
        var snapshot = state.Snapshot();
        var text = TuiSeekModel.FormatProgress(snapshot, harness.Context);

        Assert.Equal(42.5, snapshot.Percent);
        Assert.Equal(425, snapshot.SeeksCompleted);
        Assert.Equal(1000, snapshot.TotalSeeks);
        Assert.True(snapshot.HasSample);
        Assert.Contains("42.5 %", text);
        Assert.Contains("425/1000", text);
        Assert.Contains("12.34 ms", text);
        Assert.Contains("00:00:03", text);
    }

    [Fact]
    public void ResultFormattingUsesRealMetricsAndSavedSummary()
    {
        using var harness = TestHarness.Create(language: "en");
        var result = new SeekTestResult
        {
            IsCompleted = true,
            AverageLatencyMs = 12.5,
            MedianLatencyMs = 11.1,
            P95LatencyMs = 20.2,
            P99LatencyMs = 25.3,
            MinLatencyMs = 8.4,
            MaxLatencyMs = 30.5,
            ErrorCount = 2,
            Samples = new List<SeekLatencySample> { new() { LatencyMs = 12.5 } }
        };
        var saved = new SeekPersistenceOutcome(7, 99, 123, "B", 88, null);

        var lines = TuiSeekModel.FormatResult(result, saved, harness.Context);
        var text = string.Join("\n", lines);

        Assert.Contains("12.50 ms", text);
        Assert.Contains("11.10 ms", text);
        Assert.Contains("20.20 ms", text);
        Assert.Contains("25.30 ms", text);
        Assert.Contains("8.40 ms", text);
        Assert.Contains("30.50 ms", text);
        Assert.Contains("errors 2", text);
        Assert.Contains("grade B", text);
        Assert.Contains("session 99", text);
        Assert.DoesNotContain("[[", text);
    }

    [Fact]
    public void CompletedResultWithoutSamplesShowsNAInsteadOfInventedZero()
    {
        using var harness = TestHarness.Create(language: "en");
        var result = new SeekTestResult { IsCompleted = true };

        var text = string.Join("\n", TuiSeekModel.FormatResult(result, null, harness.Context));

        Assert.Contains("N/A", text);
        Assert.DoesNotContain("0.00 ms", text);
    }

    [Fact]
    public void AbortedDeviceSeekShowsFailureWithUsbAdviceInsteadOfCancelled()
    {
        using var harness = TestHarness.Create(language: "en");
        var result = new SeekTestResult
        {
            IsCompleted = false,
            WasAborted = true,
            Notes = "Seek test aborted at sample 4: DeviceDisappeared",
            FailureKind = DiskChecker.Core.Services.DiskFailureKind.DeviceDisappeared,
            FailureSide = DiskChecker.Core.Services.DiskFailureSide.UsbBridgeOrCable,
            FailureAdviceKey = DiskChecker.Core.Services.DiskFailureClassifier.AdviceUsbDisconnected,
        };

        var failed = TuiSeekModel.FormatOutcomeStatus(result, userCancelled: false, harness.Context);
        var cancelled = TuiSeekModel.FormatOutcomeStatus(result, userCancelled: true, harness.Context);

        Assert.Contains("Test failed", failed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("USB", failed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cancelled by user", failed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cancelled by user", cancelled, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompletedSeekHasNoFailureStatus()
    {
        using var harness = TestHarness.Create(language: "en");
        var result = new SeekTestResult
        {
            IsCompleted = true,
            FailureAdviceKey = DiskChecker.Core.Services.DiskFailureClassifier.AdviceUnknown,
        };

        Assert.Equal(string.Empty, TuiSeekModel.FormatOutcomeStatus(result, false, harness.Context));
    }
}
