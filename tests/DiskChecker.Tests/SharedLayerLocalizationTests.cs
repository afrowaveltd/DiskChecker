using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SharedLayerLocalizationTests
{
    private sealed class FakeLocale : ILocaleProvider
    {
        private readonly Dictionary<string, string> _values;
        public FakeLocale(Dictionary<string, string> values) => _values = values;
        public string GetString(string key) => _values.TryGetValue(key, out var value) ? value : key;
        public string GetString(string key, string fallback) => _values.TryGetValue(key, out var value) ? value : fallback;
    }

    private static SmartaData HistoricalThermalSmart() => new()
    {
        DeviceModel = "Test HDD",
        SerialNumber = "SYNTH-THERMAL-1",
        IsHealthy = true,
        IsFailing = true,
        Temperature = 38,
        Attributes = new List<SmartaAttributeItem>
        {
            new()
            {
                Id = 190, Name = "Airflow_Temperature_Cel", Value = 60, Worst = 40,
                Threshold = 45, IsOk = false, WhenFailed = "In_the_past"
            }
        }
    };

    [Fact]
    public void QualityCalculator_UsesLocaleProviderForHistoricalThermalExplanation()
    {
        var locale = new FakeLocale(new Dictionary<string, string>
        {
            ["Quality.Warning.HistoricalThermalFailure"] = "English thermal explanation."
        });

        var rating = new QualityCalculator(locale).CalculateQuality(HistoricalThermalSmart())!;

        Assert.Contains("English thermal explanation.", rating.Warnings);
        Assert.DoesNotContain(rating.Warnings, w => w.Contains("překročení povoleného", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TestAnalysisDataService_LocalizesSmartNotesAndSummary()
    {
        var repository = Substitute.For<IDiskCardRepository>();
        var session = new TestSession
        {
            Id = 31,
            TestType = TestType.QuickRead,
            SmartBefore = new SmartaData { Temperature = 30 },
            SmartAfter = new SmartaData { Temperature = 40, ReallocatedSectorCount = 1 }
        };
        repository.GetTestSessionWithoutSamplesAsync(31).Returns(session);
        repository.GetTelemetrySamplesAsync(31).Returns(new List<TestTelemetrySample>());
        repository.GetAnomalyEventsAsync(31).Returns(new List<TestAnomalyEvent>());
        repository.GetStallEventsAsync(31).Returns(new List<TestStallEvent>());
        repository.GetSeekSamplesAsync(31).Returns(new List<SeekSampleRecord>());
        repository.GetTemperatureSampleSeriesAsync(31).Returns(new List<TemperatureSample>());
        repository.GetSpeedSampleSeriesAsync(31).Returns((new List<SpeedSample>(), new List<SpeedSample>()));

        var locale = new FakeLocale(new Dictionary<string, string>
        {
            ["Analysis.Smart.Delta.Temperature"] = "English temperature note.",
            ["Analysis.Smart.Delta.Reallocated"] = "English reallocated note.",
            ["Analysis.Smart.Summary.Warnings"] = "SMART: {0} advisories, no critical changes."
        });

        var service = new TestAnalysisDataService(repository, locale);
        var data = await service.GetAnalysisDataAsync(31, TestContext.Current.CancellationToken);

        Assert.NotNull(data);
        Assert.Contains(data!.SmartReport.Deltas, d => d.Note == "English temperature note.");
        Assert.Contains(data.SmartReport.Deltas, d => d.Note == "English reallocated note.");
        Assert.Equal("SMART: 2 advisories, no critical changes.", data.SmartReport.Summary);
        Assert.DoesNotContain("upozornění", data.SmartReport.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
