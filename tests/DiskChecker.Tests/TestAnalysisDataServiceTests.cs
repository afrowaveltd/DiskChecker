using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

/// <summary>
/// Tests for <see cref="TestAnalysisDataService.GetAnalysisDataAsync"/> fallback
/// behavior: legacy owned speed samples and session-level temperature metrics must
/// be surfaced so the Analysis card charts render for non-Seek/non-Sanitization tests.
/// </summary>
public class TestAnalysisDataServiceTests
{
    [Fact]
    public async Task GetAnalysisDataAsync_LoadsLegacySpeedSamples_WhenTelemetryEmpty()
    {
        var repository = Substitute.For<IDiskCardRepository>();
        var session = new TestSession { Id = 4, TestType = TestType.QuickRead };

        repository.GetTestSessionWithoutSamplesAsync(4).Returns(session);
        repository.GetTelemetrySamplesAsync(4).Returns(new List<TestTelemetrySample>());
        repository.GetAnomalyEventsAsync(4).Returns(new List<TestAnomalyEvent>());
        repository.GetStallEventsAsync(4).Returns(new List<TestStallEvent>());
        repository.GetSeekSamplesAsync(4).Returns(new List<SeekSampleRecord>());
        repository.GetTemperatureSampleSeriesAsync(4).Returns(new List<TemperatureSample>());
        repository.GetSpeedSampleSeriesAsync(4).Returns((
            new List<SpeedSample>
            {
                new() { ProgressPercent = 0, SpeedMBps = 100 },
                new() { ProgressPercent = 50, SpeedMBps = 150 },
                new() { ProgressPercent = 100, SpeedMBps = 120 },
            },
            new List<SpeedSample>
            {
                new() { ProgressPercent = 0, SpeedMBps = 200 },
                new() { ProgressPercent = 100, SpeedMBps = 180 },
            }));

        var service = new TestAnalysisDataService(repository);
        var data = await service.GetAnalysisDataAsync(4, TestContext.Current.CancellationToken);

        Assert.NotNull(data);
        Assert.Equal(5, data!.TelemetrySamples.Count);
        Assert.Contains(data.TelemetrySamples, s => s.Phase == TelemetrySamplePhase.Write);
        Assert.Contains(data.TelemetrySamples, s => s.Phase == TelemetrySamplePhase.Read);
    }

    [Fact]
    public async Task GetAnalysisDataAsync_DoesNotSynthesizeTemperature_WhenNoSamplesExist()
    {
        var repository = Substitute.For<IDiskCardRepository>();
        var session = new TestSession
        {
            Id = 6,
            TestType = TestType.Sanitization,
            StartTemperature = 30,
            MaxTemperature = 44,
            AverageTemperature = 37
        };

        repository.GetTestSessionWithoutSamplesAsync(6).Returns(session);
        repository.GetTelemetrySamplesAsync(6).Returns(new List<TestTelemetrySample>());
        repository.GetAnomalyEventsAsync(6).Returns(new List<TestAnomalyEvent>());
        repository.GetStallEventsAsync(6).Returns(new List<TestStallEvent>());
        repository.GetSeekSamplesAsync(6).Returns(new List<SeekSampleRecord>());
        repository.GetTemperatureSampleSeriesAsync(6).Returns(new List<TemperatureSample>());
        repository.GetSpeedSampleSeriesAsync(6).Returns((new List<SpeedSample>(), new List<SpeedSample>()));

        var service = new TestAnalysisDataService(repository);
        var data = await service.GetAnalysisDataAsync(6, TestContext.Current.CancellationToken);

        Assert.NotNull(data);
        // Unknown per-sample temperature must stay unknown, never fabricated from Start/Max.
        Assert.Empty(data!.TemperatureSamples);
        Assert.Equal(30, data.Session.StartTemperature);
        Assert.Equal(44, data.Session.MaxTemperature);
    }

    [Fact]
    public async Task GetAnalysisDataAsync_ReadsArchiveWithoutLoadingSqliteTelemetry()
    {
        var sessionId = Guid.NewGuid();
        var archivePath = DiskTelemetryArchive.GetSessionPath(sessionId);
        try
        {
            using (var archive = new DiskTelemetryArchive())
            {
                archive.Append(new SpeedSample
                {
                    Timestamp = DateTime.UtcNow, ProgressPercent = 10, SpeedMBps = 321, Phase = "Write"
                });
                archive.Append(new SpeedSample
                {
                    Timestamp = DateTime.UtcNow.AddSeconds(1), ProgressPercent = 60, SpeedMBps = 299, Phase = "Read"
                });
                archive.Complete(sessionId);
            }

            var repository = Substitute.For<IDiskCardRepository>();
            var session = new TestSession { Id = 21, SessionId = sessionId, TestType = TestType.Sanitization };
            repository.GetTestSessionWithoutSamplesAsync(21).Returns(session);
            repository.GetTelemetrySamplesAsync(21).Returns(new List<TestTelemetrySample>
            {
                new() { SpeedMBps = 1, Phase = TelemetrySamplePhase.Write }
            });
            repository.GetAnomalyEventsAsync(21).Returns(new List<TestAnomalyEvent>());
            repository.GetStallEventsAsync(21).Returns(new List<TestStallEvent>());
            repository.GetSeekSamplesAsync(21).Returns(new List<SeekSampleRecord>());
            repository.GetTemperatureSampleSeriesAsync(21).Returns(new List<TemperatureSample>());
            repository.GetSpeedSampleSeriesAsync(21).Returns((new List<SpeedSample>(), new List<SpeedSample>()));

            var service = new TestAnalysisDataService(repository);
            var data = await service.GetAnalysisDataAsync(21, TestContext.Current.CancellationToken);

            Assert.NotNull(data);
            Assert.Contains(data!.TelemetrySamples, sample => sample.SpeedMBps == 321);
            await repository.DidNotReceive().GetTelemetrySamplesAsync(Arg.Any<int>(), Arg.Any<TelemetrySamplePhase?>());
        }
        finally
        {
            if (File.Exists(archivePath)) File.Delete(archivePath);
        }
    }

    [Fact]
    public async Task GetDiskAnalysisSummariesAsync_UsesCountQueriesWithoutLoadingCollections()
    {
        var repository = Substitute.For<IDiskCardRepository>();
        var card = new DiskCard { Id = 7, ModelName = "Test Disk", SerialNumber = "SYNTH-007" };
        var session = new TestSession { Id = 42, DiskCardId = 7, TestType = TestType.Sanitization };
        repository.GetByIdAsync(7).Returns(card);
        repository.GetTestSessionsAsync(7).Returns(new List<TestSession> { session });
        repository.GetTelemetrySampleCountAsync(42, Arg.Any<CancellationToken>()).Returns(123);
        repository.GetAnomalyEventCountAsync(42, Arg.Any<CancellationToken>()).Returns(4);
        repository.GetStallEventCountAsync(42, Arg.Any<CancellationToken>()).Returns(2);
        repository.GetSeekSampleCountAsync(42, Arg.Any<CancellationToken>()).Returns(55);

        var service = new TestAnalysisDataService(repository);
        var summaries = await service.GetDiskAnalysisSummariesAsync(7, TestContext.Current.CancellationToken);

        var summary = Assert.Single(summaries);
        Assert.Equal(123, summary.TelemetrySampleCount);
        Assert.Equal(4, summary.AnomalyCount);
        Assert.Equal(2, summary.StallCount);
        Assert.Equal(55, summary.SeekSampleCount);
        await repository.DidNotReceive().GetTelemetrySamplesAsync(Arg.Any<int>(), Arg.Any<TelemetrySamplePhase?>());
        await repository.DidNotReceive().GetAnomalyEventsAsync(Arg.Any<int>(), Arg.Any<TelemetrySamplePhase?>());
        await repository.DidNotReceive().GetStallEventsAsync(Arg.Any<int>(), Arg.Any<TelemetrySamplePhase?>());
        await repository.DidNotReceive().GetSeekSamplesAsync(Arg.Any<int>(), Arg.Any<SeekTestType?>());
    }

    [Fact]
    public async Task GetAnalysisDataAsync_KeepsTelemetry_WhenPresent()
    {
        var repository = Substitute.For<IDiskCardRepository>();
        var session = new TestSession { Id = 18, TestType = TestType.Sanitization };

        var telemetry = new List<TestTelemetrySample>
        {
            new() { Phase = TelemetrySamplePhase.Write, SpeedMBps = 100 },
            new() { Phase = TelemetrySamplePhase.Write, SpeedMBps = 120 },
        };

        repository.GetTestSessionWithoutSamplesAsync(18).Returns(session);
        repository.GetTelemetrySamplesAsync(18).Returns(telemetry);
        repository.GetAnomalyEventsAsync(18).Returns(new List<TestAnomalyEvent>());
        repository.GetStallEventsAsync(18).Returns(new List<TestStallEvent>());
        repository.GetSeekSamplesAsync(18).Returns(new List<SeekSampleRecord>());
        repository.GetTemperatureSampleSeriesAsync(18).Returns(new List<TemperatureSample>());
        repository.GetSpeedSampleSeriesAsync(18).Returns((new List<SpeedSample>(), new List<SpeedSample>()));

        var service = new TestAnalysisDataService(repository);
        var data = await service.GetAnalysisDataAsync(18, TestContext.Current.CancellationToken);

        Assert.NotNull(data);
        Assert.Equal(2, data!.TelemetrySamples.Count);
    }
}
