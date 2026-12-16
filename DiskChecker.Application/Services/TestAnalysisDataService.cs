using System.Globalization;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;

namespace DiskChecker.Application.Services;

/// <summary>
/// Aggregates all persisted analysis data for a test session: session metadata,
/// throughput telemetry, anomaly events, seek samples and temperature samples.
/// </summary>
public class TestAnalysisDataService : ITestAnalysisDataService
{
    private readonly IDiskCardRepository _repository;
    private readonly ILocaleProvider? _locale;

    public TestAnalysisDataService(IDiskCardRepository repository, ILocaleProvider? locale = null)
    {
        _repository = repository;
        _locale = locale;
    }

    private string Localize(string key, string fallback) =>
        _locale?.GetString(key, fallback) ?? fallback;

    public async Task<TestAnalysisData?> GetAnalysisDataAsync(int testSessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var session = await _repository.GetTestSessionWithoutSamplesAsync(testSessionId);
        if (session == null)
        {
            return null;
        }

        // Check the binary archive before touching SQLite telemetry: on large sessions
        // loading the legacy rows only to discard them wastes memory and I/O.
        List<TestTelemetrySample> telemetry = new();
        var archiveRead = false;
        if (DiskTelemetryArchive.Exists(session.SessionId))
        {
            try
            {
                telemetry = await Task.Run(() => DiskTelemetryArchive.Read(session.SessionId),
                    cancellationToken);
                foreach (var point in telemetry)
                    point.TestSessionId = testSessionId;
                archiveRead = true;
            }
            catch (IOException) { /* Archive unavailable: fall back to SQLite. */ }
        }

        var telemetryTask = archiveRead
            ? Task.FromResult(new List<TestTelemetrySample>())
            : _repository.GetTelemetrySamplesAsync(testSessionId);
        var anomaliesTask = _repository.GetAnomalyEventsAsync(testSessionId);
        var stallsTask = _repository.GetStallEventsAsync(testSessionId);
        var seekTask = _repository.GetSeekSamplesAsync(testSessionId);
        var temperaturesTask = _repository.GetTemperatureSampleSeriesAsync(testSessionId);
        var speedSamplesTask = _repository.GetSpeedSampleSeriesAsync(testSessionId);

        await Task.WhenAll(telemetryTask, anomaliesTask, stallsTask, seekTask, temperaturesTask, speedSamplesTask);

        if (!archiveRead)
        {
            telemetry = telemetryTask.Result;
        }
        var temperatures = temperaturesTask.Result;

        // Fallback: legacy owned speed samples (QuickRead/FullRead/FullWrite/SurfaceScan)
        // are stored in TestSessions_WriteSamples / TestSessions_ReadSamples, not in
        // TestTelemetrySamples. Convert them so the throughput charts render for those
        // test types too.
        if (telemetry.Count == 0)
        {
            var (writeSamples, readSamples) = speedSamplesTask.Result;
            telemetry = ConvertLegacySpeedSamples(testSessionId, writeSamples, readSamples);
        }

        // Do not invent a synthetic temperature line from Start/Max session columns.
        // Missing per-sample measurements stay missing; the UI renders an honest empty state.
        if (temperatures.Count == 0)
        {
            temperatures = new List<TemperatureSample>();
        }

        return new TestAnalysisData
        {
            Session = session,
            TelemetrySamples = telemetry,
            AnomalyEvents = anomaliesTask.Result,
            StallEvents = stallsTask.Result,
            SeekSamples = seekTask.Result,
            TemperatureSamples = temperatures,
            SmartReport = BuildSmartAnalysisReport(session)
        };
    }

    public async Task<List<TestTelemetrySample>> GetTelemetryRangeAsync(
        int testSessionId, double startPercent, double endPercent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = await _repository.GetTestSessionWithoutSamplesAsync(testSessionId);
        if (session == null) return new List<TestTelemetrySample>();
        if (DiskTelemetryArchive.Exists(session.SessionId))
        {
            try
            {
                var result = await Task.Run(() =>
                    DiskTelemetryArchive.Read(session.SessionId, startPercent, endPercent, 2000),
                    cancellationToken);
                foreach (var sample in result)
                    sample.TestSessionId = testSessionId;
                return result;
            }
            catch (IOException) { /* Fallback to persisted samples. */ }
        }

        var low = Math.Clamp(Math.Min(startPercent, endPercent), 0, 100);
        var high = Math.Clamp(Math.Max(startPercent, endPercent), 0, 100);
        var telemetry = await _repository.GetTelemetrySamplesAsync(testSessionId);
        if (telemetry.Count == 0)
        {
            var (writes, reads) = await _repository.GetSpeedSampleSeriesAsync(testSessionId);
            telemetry = ConvertLegacySpeedSamples(testSessionId, writes, reads);
        }
        return telemetry.Where(s => s.ProgressPercent >= low && s.ProgressPercent <= high).ToList();
    }

    private static List<TestTelemetrySample> ConvertLegacySpeedSamples(
        int testSessionId,
        List<SpeedSample> writeSamples,
        List<SpeedSample> readSamples)
    {
        var result = new List<TestTelemetrySample>(writeSamples.Count + readSamples.Count);

        var writeIndex = 0;
        foreach (var s in writeSamples.OrderBy(s => s.ProgressPercent))
        {
            result.Add(new TestTelemetrySample
            {
                TestSessionId = testSessionId,
                Phase = TelemetrySamplePhase.Write,
                SequenceIndex = writeIndex++,
                TimestampUtc = s.Timestamp == default ? DateTime.UtcNow : s.Timestamp,
                ProgressPercent = s.ProgressPercent,
                BytesProcessed = s.BytesProcessed,
                SpeedMBps = s.SpeedMBps,
                IsStalled = s.IsStalled,
                IsAnomaly = false
            });
        }

        var readIndex = 0;
        foreach (var s in readSamples.OrderBy(s => s.ProgressPercent))
        {
            result.Add(new TestTelemetrySample
            {
                TestSessionId = testSessionId,
                Phase = TelemetrySamplePhase.Read,
                SequenceIndex = readIndex++,
                TimestampUtc = s.Timestamp == default ? DateTime.UtcNow : s.Timestamp,
                ProgressPercent = s.ProgressPercent,
                BytesProcessed = s.BytesProcessed,
                SpeedMBps = s.SpeedMBps,
                IsStalled = s.IsStalled,
                IsAnomaly = false
            });
        }

        return result;
    }

    private static List<TemperatureSample> SynthesizeTemperatureSamples(TestSession session)
    {
        var result = new List<TemperatureSample>();

        var start = session.StartTemperature ?? (int?)session.AverageTemperature ?? session.MaxTemperature;
        var end = session.MaxTemperature ?? (int?)session.AverageTemperature ?? session.StartTemperature;

        if (start.HasValue)
        {
            result.Add(new TemperatureSample
            {
                Timestamp = session.StartedAt,
                TemperatureCelsius = start.Value,
                Phase = "Start",
                ProgressPercent = 0
            });
        }

        if (end.HasValue)
        {
            result.Add(new TemperatureSample
            {
                Timestamp = session.CompletedAt ?? session.StartedAt,
                TemperatureCelsius = end.Value,
                Phase = "End",
                ProgressPercent = 100
            });
        }

        return result;
    }

    public async Task<List<TestAnalysisSummary>> GetDiskAnalysisSummariesAsync(int diskCardId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var card = await _repository.GetByIdAsync(diskCardId);
        if (card == null)
        {
            return new List<TestAnalysisSummary>();
        }

        var sessions = await _repository.GetTestSessionsAsync(diskCardId);
        var summaries = new List<TestAnalysisSummary>(sessions.Count);

        foreach (var session in sessions.OrderByDescending(s => s.StartedAt))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Summary lists only need counts; count/projection queries avoid loading
            // full telemetry, anomaly, stall and seek collections just to call .Count.
            var telemetryCountTask = _repository.GetTelemetrySampleCountAsync(session.Id, cancellationToken);
            var anomalyCountTask = _repository.GetAnomalyEventCountAsync(session.Id, cancellationToken);
            var stallCountTask = _repository.GetStallEventCountAsync(session.Id, cancellationToken);
            var seekCountTask = _repository.GetSeekSampleCountAsync(session.Id, cancellationToken);
            await Task.WhenAll(telemetryCountTask, anomalyCountTask, stallCountTask, seekCountTask);

            summaries.Add(new TestAnalysisSummary
            {
                TestSessionId = session.Id,
                DiskCardId = diskCardId,
                DiskModel = card.ModelName,
                SerialNumber = card.SerialNumber,
                TestType = session.TestType,
                StartedAt = session.StartedAt,
                CompletedAt = session.CompletedAt,
                Duration = session.Duration,
                Grade = session.Grade,
                Score = session.Score,
                TelemetrySampleCount = telemetryCountTask.Result,
                AnomalyCount = anomalyCountTask.Result,
                StallCount = stallCountTask.Result,
                SeekSampleCount = seekCountTask.Result
            });
        }

        return summaries;
    }
    private SmartAnalysisReport BuildSmartAnalysisReport(TestSession session)
    {
        var before = ToSnapshot(session.SmartBefore);
        var after = ToSnapshot(session.SmartAfter) ?? before;
        var report = new SmartAnalysisReport
        {
            Before = before,
            After = after
        };

        if (before == null && after == null)
        {
            return report;
        }

        AddDelta(report.Deltas, "Teplota", before?.Temperature, after?.Temperature, higherIsWorse: true, warningDelta: 8, criticalDelta: 15,
            Localize("Analysis.Smart.Delta.Temperature", "Nárůst teploty během testu."));
        AddDelta(report.Deltas, "Power-on hours", before?.PowerOnHours, after?.PowerOnHours, higherIsWorse: false, warningDelta: long.MaxValue, criticalDelta: long.MaxValue,
            Localize("Analysis.Smart.Delta.PowerOnHours", "Provozní hodiny."));
        AddDelta(report.Deltas, "Power cycles", before?.PowerCycleCount, after?.PowerCycleCount, higherIsWorse: false, warningDelta: long.MaxValue, criticalDelta: long.MaxValue,
            Localize("Analysis.Smart.Delta.PowerCycles", "Počet startů."));
        AddDelta(report.Deltas, "Reallocated sectors", before?.ReallocatedSectorCount, after?.ReallocatedSectorCount, higherIsWorse: true, warningDelta: 1, criticalDelta: 10,
            Localize("Analysis.Smart.Delta.Reallocated", "Nárůst realokovaných sektorů značí degradaci povrchu."));
        AddDelta(report.Deltas, "Pending sectors", before?.PendingSectorCount, after?.PendingSectorCount, higherIsWorse: true, warningDelta: 1, criticalDelta: 5,
            Localize("Analysis.Smart.Delta.Pending", "Pending sektory jsou nestabilní/obtížně čitelné oblasti."));
        AddDelta(report.Deltas, "Uncorrectable errors", before?.UncorrectableErrorCount, after?.UncorrectableErrorCount, higherIsWorse: true, warningDelta: 1, criticalDelta: 3,
            Localize("Analysis.Smart.Delta.Uncorrectable", "Neopravitelné chyby jsou závažný signál problému média."));
        AddDelta(report.Deltas, "Media errors", before?.MediaErrors, after?.MediaErrors, higherIsWorse: true, warningDelta: 1, criticalDelta: 10,
            Localize("Analysis.Smart.Delta.MediaErrors", "NVMe media/data integrity errors."));
        AddDelta(report.Deltas, "Unsafe shutdowns", before?.UnsafeShutdowns, after?.UnsafeShutdowns, higherIsWorse: true, warningDelta: 1, criticalDelta: 10,
            Localize("Analysis.Smart.Delta.UnsafeShutdowns", "NVMe unsafe shutdown counter."));

        AddWearIndicator(report.WearIndicators, "NVMe percentage used", after?.PercentageUsed, higherIsWorse: true, warning: 50, critical: 80,
            Localize("Analysis.Smart.Wear.PercentageUsed", "% odhadovaného opotřebení NVMe."));
        AddWearIndicator(report.WearIndicators, "NVMe available spare", after?.AvailableSpare, higherIsWorse: false, warning: 20, critical: 10,
            Localize("Analysis.Smart.Wear.AvailableSpare", "% dostupné rezervy NVMe."));
        AddWearIndicator(report.WearIndicators, "Wear leveling remaining", after?.WearLevelingCount, higherIsWorse: false, warning: 30, critical: 10,
            Localize("Analysis.Smart.Wear.WearLeveling", "Vendor-specific SSD wear indicator; interpretace nemusí být normalizovaná."));

        if (after?.IsFailing == true)
        {
            report.WearIndicators.Add(new SmartDeltaItem
            {
                Name = "SMART failure prediction",
                After = 1,
                Severity = SmartAnalysisSeverity.Critical,
                Note = string.IsNullOrWhiteSpace(after.FailurePrediction)
                    ? Localize("Analysis.Smart.FailurePrediction", "SMART hlásí predikované selhání.")
                    : after.FailurePrediction
            });
        }

        var critical = report.Deltas.Count(d => d.Severity == SmartAnalysisSeverity.Critical) + report.WearIndicators.Count(d => d.Severity == SmartAnalysisSeverity.Critical);
        var warnings = report.Deltas.Count(d => d.Severity == SmartAnalysisSeverity.Warning) + report.WearIndicators.Count(d => d.Severity == SmartAnalysisSeverity.Warning);
        report.Summary = critical > 0
            ? string.Format(CultureInfo.InvariantCulture,
                Localize("Analysis.Smart.Summary.Critical", "SMART: {0} kritických varování, {1} upozornění."),
                critical, warnings)
            : warnings > 0
                ? string.Format(CultureInfo.InvariantCulture,
                    Localize("Analysis.Smart.Summary.Warnings", "SMART: {0} upozornění, bez kritických změn."),
                    warnings)
                : Localize("Analysis.Smart.Summary.Ok", "SMART: bez významných negativních změn.");
        return report;
    }

    private static SmartAnalysisSnapshot? ToSnapshot(SmartaData? smart)
    {
        if (smart == null) return null;
        return new SmartAnalysisSnapshot
        {
            RetrievedAtUtc = smart.RetrievedAtUtc,
            IsHealthy = smart.IsHealthy,
            IsFailing = smart.IsFailing,
            FailurePrediction = smart.FailurePrediction,
            Temperature = smart.Temperature,
            PowerOnHours = smart.PowerOnHours,
            PowerCycleCount = smart.PowerCycleCount,
            ReallocatedSectorCount = smart.ReallocatedSectorCount,
            PendingSectorCount = smart.PendingSectorCount,
            UncorrectableErrorCount = smart.UncorrectableErrorCount,
            WearLevelingCount = smart.WearLevelingCount,
            AvailableSpare = smart.AvailableSpare,
            PercentageUsed = smart.PercentageUsed,
            MediaErrors = smart.MediaErrors,
            UnsafeShutdowns = smart.UnsafeShutdowns
        };
    }

    private static void AddDelta(List<SmartDeltaItem> target, string name, long? before, long? after, bool higherIsWorse, long warningDelta, long criticalDelta, string note)
    {
        if (!before.HasValue && !after.HasValue) return;
        var b = before ?? 0;
        var a = after ?? b;
        var delta = a - b;
        var severity = SmartAnalysisSeverity.Info;
        if (higherIsWorse && delta >= criticalDelta) severity = SmartAnalysisSeverity.Critical;
        else if (higherIsWorse && delta >= warningDelta) severity = SmartAnalysisSeverity.Warning;
        if (delta != 0 || severity != SmartAnalysisSeverity.Info)
        {
            target.Add(new SmartDeltaItem { Name = name, Before = before, After = after, Delta = delta, Severity = severity, Note = note });
        }
    }

    private static void AddWearIndicator(List<SmartDeltaItem> target, string name, int? value, bool higherIsWorse, int warning, int critical, string note)
    {
        if (!value.HasValue) return;
        var severity = SmartAnalysisSeverity.Info;
        if (higherIsWorse)
        {
            if (value.Value >= critical) severity = SmartAnalysisSeverity.Critical;
            else if (value.Value >= warning) severity = SmartAnalysisSeverity.Warning;
        }
        else
        {
            if (value.Value <= critical) severity = SmartAnalysisSeverity.Critical;
            else if (value.Value <= warning) severity = SmartAnalysisSeverity.Warning;
        }
        target.Add(new SmartDeltaItem { Name = name, After = value.Value, Severity = severity, Note = note });
    }

}
