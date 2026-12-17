using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiskChecker.UI.Avalonia.ViewModels;

public partial class AnalysisViewModel : ViewModelBase
{
    private readonly IDialogService _dialogService;
    private readonly ITestAnalysisDataService _analysisDataService;
    private readonly IDiskCardRepository _diskCardRepository;
    private readonly ISettingsService _settingsService;
    private readonly SmartTrendService _smartTrendService;
    private ChartAppearanceSettings _chartAppearance = ChartAppearanceSettings.Default;

    private ObservableCollection<TestAnalysisSummary> _analysisSummaries = new();
    private TestAnalysisSummary? _selectedSummary;
    private TestAnalysisData? _analysisData;
    private ObservableCollection<string> _workspaceModes = new(Enum.GetNames<AnalysisWorkspaceMode>());
    private string _selectedWorkspaceMode = AnalysisWorkspaceMode.Auto.ToString();
    private AnalysisWorkspaceMode _effectiveWorkspaceMode = AnalysisWorkspaceMode.Compact;
    private double _availableWidth;
    private bool _isLoadingAnalysis;
    private bool _isLoadingWorkspace;
    private bool _isLoadingSelection;
    private string _statusMessage = string.Empty;
    private string _throughputProgressWritePoints = string.Empty;
    private string _throughputProgressReadPoints = string.Empty;
    private string _throughputTimeWritePoints = string.Empty;
    private string _throughputTimeReadPoints = string.Empty;
    private string _seekLatencyPoints = string.Empty;
    private string _temperaturePoints = string.Empty;
    private ObservableCollection<AnalysisChartOverlayRegion> _anomalyOverlays = new();
    private ObservableCollection<AnalysisChartOverlayRegion> _stallOverlays = new();
    private ObservableCollection<AnalysisAnomalyListItem> _topAnomalies = new();
    private ObservableCollection<AnalysisStallListItem> _topStalls = new();
    private AnalysisAnomalyListItem? _selectedAnomaly;
    private AnalysisStallListItem? _selectedStall;
    private double? _zoomStartPercent;
    private double? _zoomEndPercent;
    private double _manualZoomStart;
    private double _manualZoomEnd = 10;
    private int _zoomRequestVersion;
    private int _selectedAnalysisRequestVersion;

    // SMART trend properties
    private SmartTrendReport? _smartTrendReport;
    private string _smartTrendSummary = string.Empty;
    private string _smartWearAssessment = string.Empty;
    private string _smartTrendTemperaturePoints = string.Empty;
    private string _smartTrendReallocatedPoints = string.Empty;
    private string _smartTrendWearPoints = string.Empty;
    private string _smartTrendPercentageUsedPoints = string.Empty;
    private string _smartTrendPendingSectorsPoints = string.Empty;

    public AnalysisViewModel(
        IDialogService dialogService,
        ITestAnalysisDataService analysisDataService,
        IDiskCardRepository diskCardRepository,
        ISettingsService settingsService,
        SmartTrendService smartTrendService)
    {
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _analysisDataService = analysisDataService ?? throw new ArgumentNullException(nameof(analysisDataService));
        _diskCardRepository = diskCardRepository ?? throw new ArgumentNullException(nameof(diskCardRepository));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _smartTrendService = smartTrendService ?? throw new ArgumentNullException(nameof(smartTrendService));

        RefreshWorkspaceCommand = new AsyncRelayCommand(
            cancellationToken => LoadWorkspaceAsync(cancellationToken),
            () => !IsLoadingAnalysis);
        LoadSelectedAnalysisCommand = new AsyncRelayCommand(LoadSelectedAnalysisAsync, () => SelectedSummary != null && !IsLoadingAnalysis);
        SelectSummaryCommand = new RelayCommand<TestAnalysisSummary>(SelectSummary);
        SelectAnomalyCommand = new RelayCommand<AnalysisAnomalyListItem>(SelectAnomaly);
        SelectStallCommand = new RelayCommand<AnalysisStallListItem>(SelectStall);
        ResetZoomCommand = new RelayCommand(ResetZoom);
        ApplyManualZoomCommand = new RelayCommand(() => SetZoom(ManualZoomStart, ManualZoomEnd, padding: false));

        StatusMessage = L.Get("Analysis.Status.Ready");
        _ = InitializeWorkspaceAsync();
    }

    protected override void OnLocaleChanged()
    {
        base.OnLocaleChanged();
        foreach (var name in new[] { nameof(EffectiveWorkspaceModeText), nameof(SelectedAnomalyDetail),
            nameof(SelectedStallDetail), nameof(ZoomText), nameof(SummaryLine), nameof(CompactPrimaryChartTitle),
            nameof(FullTelemetryLine), nameof(FullEventsLine), nameof(SmartAnalysisLine) })
            OnPropertyChanged(name);
    }

    public ObservableCollection<TestAnalysisSummary> AnalysisSummaries { get => _analysisSummaries; set => SetProperty(ref _analysisSummaries, value); }

    public TestAnalysisSummary? SelectedSummary
    {
        get => _selectedSummary;
        set
        {
            if (SetProperty(ref _selectedSummary, value))
            {
                // Invalidate BOTH in-flight zoom and full analysis requests.
                // Never leave the preceding disk's graphs visible under a new row.
                Interlocked.Increment(ref _zoomRequestVersion);
                Interlocked.Increment(ref _selectedAnalysisRequestVersion);
                AnalysisData = null;
                ResetSmartTrends();
                OnPropertyChanged(nameof(SummaryLine));
                _zoomStartPercent = _zoomEndPercent = null;
                OnPropertyChanged(nameof(IsZoomActive));
                OnPropertyChanged(nameof(ZoomText));
                LoadSelectedAnalysisCommand.NotifyCanExecuteChanged();
                _ = LoadSelectedAnalysisAsync();
            }
        }
    }

    public TestAnalysisData? AnalysisData
    {
        get => _analysisData;
        set
        {
            if (SetProperty(ref _analysisData, value))
            {
                RebuildChartData();
                OnPropertyChanged(nameof(HasAnalysisData));
                OnPropertyChanged(nameof(CompactPrimaryChartTitle));
                OnPropertyChanged(nameof(SummaryLine));
                OnPropertyChanged(nameof(FullTelemetryLine));
                OnPropertyChanged(nameof(FullEventsLine));
                OnPropertyChanged(nameof(SmartAnalysisLine));
                OnPropertyChanged(nameof(SmartAnalysisDetails));
                OnPropertyChanged(nameof(SmartBeforeText));
                OnPropertyChanged(nameof(SmartAfterText));
                OnPropertyChanged(nameof(HasSmartSnapshotText));
            }
        }
    }

    public bool HasAnalysisData => AnalysisData != null;
    public ObservableCollection<string> WorkspaceModes => _workspaceModes;

    public string SelectedWorkspaceMode
    {
        get => _selectedWorkspaceMode;
        set
        {
            if (SetProperty(ref _selectedWorkspaceMode, value))
            {
                _ = SaveWorkspaceModeAsync();
                UpdateEffectiveMode();
            }
        }
    }

    public AnalysisWorkspaceMode EffectiveWorkspaceMode
    {
        get => _effectiveWorkspaceMode;
        private set
        {
            if (SetProperty(ref _effectiveWorkspaceMode, value))
            {
                OnPropertyChanged(nameof(IsCompactLayout));
                OnPropertyChanged(nameof(IsFullLayout));
                OnPropertyChanged(nameof(EffectiveWorkspaceModeText));
            }
        }
    }

    public double AvailableWidth
    {
        get => _availableWidth;
        set
        {
            if (SetProperty(ref _availableWidth, value))
                UpdateEffectiveMode();
        }
    }

    public bool IsCompactLayout => EffectiveWorkspaceMode == AnalysisWorkspaceMode.Compact;
    public bool IsFullLayout => EffectiveWorkspaceMode == AnalysisWorkspaceMode.Full;
    public string EffectiveWorkspaceModeText => L.Get("Analysis.Status.Mode", EffectiveWorkspaceMode);

    public bool IsLoadingAnalysis
    {
        get => _isLoadingAnalysis;
        set { if (SetProperty(ref _isLoadingAnalysis, value)) { RefreshWorkspaceCommand.NotifyCanExecuteChanged(); LoadSelectedAnalysisCommand.NotifyCanExecuteChanged(); } }
    }

    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    public string ThroughputProgressWritePoints { get => _throughputProgressWritePoints; set => SetProperty(ref _throughputProgressWritePoints, value); }
    public string ThroughputProgressReadPoints { get => _throughputProgressReadPoints; set => SetProperty(ref _throughputProgressReadPoints, value); }
    public string ThroughputTimeWritePoints { get => _throughputTimeWritePoints; set => SetProperty(ref _throughputTimeWritePoints, value); }
    public string ThroughputTimeReadPoints { get => _throughputTimeReadPoints; set => SetProperty(ref _throughputTimeReadPoints, value); }
    public string SeekLatencyPoints { get => _seekLatencyPoints; set => SetProperty(ref _seekLatencyPoints, value); }
    public string TemperaturePoints { get => _temperaturePoints; set => SetProperty(ref _temperaturePoints, value); }

    // Historical analysis curves use the "previous"/completed styles; seek uses its own style.
    private ChartLineStyle WriteChartStyle => _chartAppearance.PreviousWrite;
    private ChartLineStyle ReadChartStyle => _chartAppearance.PreviousRead;
    private ChartLineStyle SeekChartStyle => _chartAppearance.Seek;
    public global::Avalonia.Media.IBrush WriteChartBrush => new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(WriteChartStyle.Color));
    public global::Avalonia.Media.IBrush ReadChartBrush => new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(ReadChartStyle.Color));
    public global::Avalonia.Media.IBrush SeekChartBrush => new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(SeekChartStyle.Color));
    public double WriteChartWidth => WriteChartStyle.Width;
    public double ReadChartWidth => ReadChartStyle.Width;
    public double SeekChartWidth => SeekChartStyle.Width;
    public global::Avalonia.Collections.AvaloniaList<double>? WriteChartDashes => ChartStrokeFactory.LegendDashes(WriteChartStyle);
    public global::Avalonia.Collections.AvaloniaList<double>? ReadChartDashes => ChartStrokeFactory.LegendDashes(ReadChartStyle);
    public global::Avalonia.Collections.AvaloniaList<double>? SeekChartDashes => ChartStrokeFactory.LegendDashes(SeekChartStyle);

    /// <summary>Reloads shared chart presentation settings without changing analysis data.</summary>
    internal async Task ReloadChartAppearanceAsync()
    {
        var loaded = await _settingsService.GetChartAppearanceAsync();
        _chartAppearance = ChartAppearanceSettings.Normalize(loaded);
        foreach (var name in new[]
        {
            nameof(WriteChartBrush), nameof(ReadChartBrush), nameof(SeekChartBrush),
            nameof(WriteChartWidth), nameof(ReadChartWidth), nameof(SeekChartWidth),
            nameof(WriteChartDashes), nameof(ReadChartDashes), nameof(SeekChartDashes)
        })
            OnPropertyChanged(name);
    }

    public bool HasThroughputGraph => !string.IsNullOrWhiteSpace(ThroughputProgressWritePoints) || !string.IsNullOrWhiteSpace(ThroughputProgressReadPoints);
    public bool HasSeekGraph => !string.IsNullOrWhiteSpace(SeekLatencyPoints);
    public bool HasTemperatureGraph => !string.IsNullOrWhiteSpace(TemperaturePoints);
    public ObservableCollection<AnalysisChartOverlayRegion> AnomalyOverlays { get => _anomalyOverlays; set => SetProperty(ref _anomalyOverlays, value); }
    public ObservableCollection<AnalysisChartOverlayRegion> StallOverlays { get => _stallOverlays; set => SetProperty(ref _stallOverlays, value); }
    public ObservableCollection<AnalysisAnomalyListItem> TopAnomalies { get => _topAnomalies; set => SetProperty(ref _topAnomalies, value); }
    public ObservableCollection<AnalysisStallListItem> TopStalls { get => _topStalls; set => SetProperty(ref _topStalls, value); }

    public AnalysisAnomalyListItem? SelectedAnomaly
    {
        get => _selectedAnomaly;
        set
        {
            if (SetProperty(ref _selectedAnomaly, value))
            {
                OnPropertyChanged(nameof(SelectedAnomalyDetail));
            }
        }
    }

    public AnalysisStallListItem? SelectedStall
    {
        get => _selectedStall;
        set
        {
            if (SetProperty(ref _selectedStall, value))
            {
                OnPropertyChanged(nameof(SelectedStallDetail));
            }
        }
    }

    public string SelectedAnomalyDetail => SelectedAnomaly?.DetailText ?? L.Get("Analysis.Status.SelectAnomaly");
    public string SelectedStallDetail => SelectedStall?.DetailText ?? L.Get("Analysis.Status.SelectStall");
    public bool IsZoomActive => _zoomStartPercent.HasValue && _zoomEndPercent.HasValue;
    public string ZoomText => IsZoomActive ? $"Zoom: {_zoomStartPercent:F2}-{_zoomEndPercent:F2}%" : L.Get("Analysis.Status.ZoomFull");

    public string SummaryLine => SelectedSummary == null
        ? L.Get("Analysis.Status.SelectMeasurement")
        : L.Get("Analysis.Status.SummaryLine", SelectedSummary.DiskModel, SelectedSummary.TestType, SelectedSummary.StartedAt, SelectedSummary.Grade, SelectedSummary.Score);

    public string CompactPrimaryChartTitle => AnalysisData?.HasSeekSamples == true
        ? L.Get("Analysis.Status.MainChartSeek")
        : L.Get("Analysis.Status.MainChartThroughput");

    public string FullTelemetryLine => AnalysisData == null
        ? L.Get("Analysis.Status.TelemetryNotLoaded")
        : L.Get("Analysis.Status.TelemetryLine", AnalysisData.TelemetrySamples.Count, AnalysisData.TemperatureSamples.Count, AnalysisData.SeekSamples.Count);

    public string FullEventsLine => AnalysisData == null
        ? L.Get("Analysis.Status.EventsNotLoaded")
        : L.Get("Analysis.Status.EventsLine", AnalysisData.AnomalyEvents.Count, AnalysisData.StallEvents.Count);

    public string SmartAnalysisLine => AnalysisData?.SmartReport?.Summary ?? L.Get("Analysis.Status.SmartNotLoaded");

    // ========== SMART Trend Properties ==========

    public SmartTrendReport? SmartTrendReport
    {
        get => _smartTrendReport;
        set
        {
            if (SetProperty(ref _smartTrendReport, value))
            {
                OnPropertyChanged(nameof(HasSmartTrendData));
                OnPropertyChanged(nameof(SmartTrendSummary));
                OnPropertyChanged(nameof(SmartWearAssessment));
                OnPropertyChanged(nameof(HasSmartWearAssessment));
                OnPropertyChanged(nameof(SmartTrendSnapshotCount));
                OnPropertyChanged(nameof(SmartTrendDateRange));
            }
        }
    }

    public bool HasSmartTrendData => SmartTrendReport != null && SmartTrendReport.SnapshotCount >= 2;

    public string SmartTrendSummary
    {
        get => SmartTrendReport?.Summary ?? L.Get("Analysis.Smart.NoTrends");
        set => SetProperty(ref _smartTrendSummary, value);
    }

    public string SmartWearAssessment
    {
        get => SmartTrendReport?.WearAssessment?.Description ?? "N/A";
        set => SetProperty(ref _smartWearAssessment, value);
    }

    public bool HasSmartWearAssessment => SmartTrendReport?.WearAssessment != null;

    public string SmartTrendSnapshotCount => SmartTrendReport != null
        ? L.Get("Analysis.Smart.SnapshotCount", SmartTrendReport.SnapshotCount)
        : "0";

    public string SmartTrendDateRange => SmartTrendReport?.FirstSnapshot != null && SmartTrendReport?.LastSnapshot != null
        ? $"{SmartTrendReport.FirstSnapshot:dd.MM.yyyy} – {SmartTrendReport.LastSnapshot:dd.MM.yyyy}"
        : "N/A";

    public string SmartTrendTemperaturePoints
    {
        get => _smartTrendTemperaturePoints;
        set => SetProperty(ref _smartTrendTemperaturePoints, value);
    }

    public string SmartTrendReallocatedPoints
    {
        get => _smartTrendReallocatedPoints;
        set => SetProperty(ref _smartTrendReallocatedPoints, value);
    }

    public string SmartTrendWearPoints
    {
        get => _smartTrendWearPoints;
        set => SetProperty(ref _smartTrendWearPoints, value);
    }

    public string SmartTrendPercentageUsedPoints
    {
        get => _smartTrendPercentageUsedPoints;
        set => SetProperty(ref _smartTrendPercentageUsedPoints, value);
    }

    public string SmartTrendPendingSectorsPoints
    {
        get => _smartTrendPendingSectorsPoints;
        set => SetProperty(ref _smartTrendPendingSectorsPoints, value);
    }

    public bool HasSmartTrendCharts =>
        !string.IsNullOrWhiteSpace(SmartTrendTemperaturePoints) ||
        !string.IsNullOrWhiteSpace(SmartTrendReallocatedPoints) ||
        !string.IsNullOrWhiteSpace(SmartTrendWearPoints) ||
        !string.IsNullOrWhiteSpace(SmartTrendPercentageUsedPoints) ||
        !string.IsNullOrWhiteSpace(SmartTrendPendingSectorsPoints);

    public string SmartAnalysisDetails => AnalysisData?.SmartReport == null
        ? string.Empty
        : string.Join(Environment.NewLine, AnalysisData.SmartReport.WearIndicators
            .Concat(AnalysisData.SmartReport.Deltas)
            .OrderByDescending(d => d.Severity)
            .Take(8)
            .Select(d => $"{d.Severity}: {d.Name} {FormatNullable(d.Before)} -> {FormatNullable(d.After)} (Δ {FormatNullable(d.Delta)}) - {d.Note}"));

    /// <summary>Full SMART snapshot text (before test).</summary>
    public string SmartBeforeText => BuildSmartSnapshotText(AnalysisData?.SmartReport?.Before);

    /// <summary>Full SMART snapshot text (after test).</summary>
    public string SmartAfterText => BuildSmartSnapshotText(AnalysisData?.SmartReport?.After);

    /// <summary>Whether any SMART snapshot is available for display.</summary>
    public bool HasSmartSnapshotText =>
        AnalysisData?.SmartReport?.Before != null || AnalysisData?.SmartReport?.After != null;

    private string BuildSmartSnapshotText(SmartAnalysisSnapshot? s)
    {
        if (s == null) return string.Empty;

        var lines = new List<string>
        {
            L.Get("Analysis.Smart.SnapshotStatus", s.IsFailing ? L.Get("Analysis.Smart.Status.Failing") : s.IsHealthy ? L.Get("Analysis.Smart.Status.Healthy") : L.Get("Analysis.Smart.Status.Warning")),
            $"Teplota: {FormatNullable(s.Temperature)} °C",
            $"Power-on hours: {FormatNullable(s.PowerOnHours)} h",
            $"Power cycles: {s.PowerCycleCount:N0}",
            $"Reallocated: {FormatNullable(s.ReallocatedSectorCount)}",
            $"Pending: {FormatNullable(s.PendingSectorCount)}",
            $"Uncorrectable: {FormatNullable(s.UncorrectableErrorCount)}",
            $"Wear leveling: {FormatNullable(s.WearLevelingCount)}",
            $"Available spare: {FormatNullable(s.AvailableSpare)} %",
            $"Percentage used: {FormatNullable(s.PercentageUsed)} %",
            $"Media errors: {FormatNullable(s.MediaErrors)}",
            $"Unsafe shutdowns: {FormatNullable(s.UnsafeShutdowns)}"
        };

        if (!string.IsNullOrWhiteSpace(s.FailurePrediction))
        {
            lines.Add(L.Get("Analysis.Smart.Prediction", s.FailurePrediction));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatNullable(long? value) => value.HasValue ? value.Value.ToString("N0") : "n/a";

    public IAsyncRelayCommand RefreshWorkspaceCommand { get; }
    public IAsyncRelayCommand LoadSelectedAnalysisCommand { get; }
    public IRelayCommand<TestAnalysisSummary> SelectSummaryCommand { get; }
    public IRelayCommand<AnalysisAnomalyListItem> SelectAnomalyCommand { get; }
    public IRelayCommand<AnalysisStallListItem> SelectStallCommand { get; }
    public IRelayCommand ResetZoomCommand { get; }
    public IRelayCommand ApplyManualZoomCommand { get; }
    public double ManualZoomStart { get => _manualZoomStart; set => SetProperty(ref _manualZoomStart, Math.Clamp(value, 0, 100)); }
    public double ManualZoomEnd { get => _manualZoomEnd; set => SetProperty(ref _manualZoomEnd, Math.Clamp(value, 0, 100)); }

    private void RebuildChartData()
    {
        const double width = 520;
        const double height = 180;
        if (AnalysisData == null)
        {
            ThroughputProgressWritePoints = ThroughputProgressReadPoints = string.Empty;
            ThroughputTimeWritePoints = ThroughputTimeReadPoints = string.Empty;
            SeekLatencyPoints = TemperaturePoints = string.Empty;
            AnomalyOverlays = new ObservableCollection<AnalysisChartOverlayRegion>();
            StallOverlays = new ObservableCollection<AnalysisChartOverlayRegion>();
            TopAnomalies = new ObservableCollection<AnalysisAnomalyListItem>();
            TopStalls = new ObservableCollection<AnalysisStallListItem>();
            SelectedAnomaly = null;
            SelectedStall = null;
            NotifyChartFlags();
            return;
        }

        var zoomStart = _zoomStartPercent ?? 0;
        var zoomEnd = _zoomEndPercent ?? 100;
        var write = AnalysisData.TelemetrySamples
            .Where(s => s.Phase is TelemetrySamplePhase.Write or TelemetrySamplePhase.Sanitize1Write or TelemetrySamplePhase.Sanitize2Write)
            .Where(s => !IsZoomActive || (s.ProgressPercent >= zoomStart && s.ProgressPercent <= zoomEnd))
            .OrderBy(s => s.SequenceIndex)
            .ToList();
        var read = AnalysisData.TelemetrySamples
            .Where(s => s.Phase is TelemetrySamplePhase.Read or TelemetrySamplePhase.Sanitize1Read or TelemetrySamplePhase.Sanitize2Read)
            .Where(s => !IsZoomActive || (s.ProgressPercent >= zoomStart && s.ProgressPercent <= zoomEnd))
            .OrderBy(s => s.SequenceIndex)
            .ToList();
        var maxSpeed = write.Concat(read).Where(s => s.SpeedMBps > 0).Select(s => s.SpeedMBps).DefaultIfEmpty(1).Max();
        ThroughputProgressWritePoints = BuildTelemetryPolyline(write, width, height, maxSpeed, useTimeAxis: false, zoomStart, zoomEnd, IsZoomActive);
        ThroughputProgressReadPoints = BuildTelemetryPolyline(read, width, height, maxSpeed, useTimeAxis: false, zoomStart, zoomEnd, IsZoomActive);
        ThroughputTimeWritePoints = BuildTelemetryPolyline(write, width, height, maxSpeed, useTimeAxis: true, zoomStart, zoomEnd, IsZoomActive);
        ThroughputTimeReadPoints = BuildTelemetryPolyline(read, width, height, maxSpeed, useTimeAxis: true, zoomStart, zoomEnd, IsZoomActive);

        var seekMax = AnalysisData.SeekSamples.Where(s => s.LatencyMs > 0).Select(s => s.LatencyMs).DefaultIfEmpty(1).Max();
        SeekLatencyPoints = BuildSeekPolyline(AnalysisData.SeekSamples, width, height, seekMax);

        var tempValues = AnalysisData.TemperatureSamples.OrderBy(t => t.Timestamp).ToList();
        var minTemp = tempValues.Select(t => t.TemperatureCelsius).DefaultIfEmpty(0).Min();
        var maxTemp = tempValues.Select(t => t.TemperatureCelsius).DefaultIfEmpty(1).Max();
        TemperaturePoints = BuildTemperaturePolyline(tempValues, width, height, minTemp, maxTemp);

        AnomalyOverlays = new ObservableCollection<AnalysisChartOverlayRegion>(
            AnalysisData.AnomalyEvents
                .OrderByDescending(a => a.SeverityScore)
                .Take(30)
                .Where(a => !IsZoomActive || (a.EndProgressPercent >= zoomStart && a.StartProgressPercent <= zoomEnd))
                .Select(a => BuildProgressOverlay(a.StartProgressPercent, a.EndProgressPercent, width, $"A {a.SeverityScore:F0}", zoomStart, zoomEnd, IsZoomActive)));
        StallOverlays = new ObservableCollection<AnalysisChartOverlayRegion>(
            AnalysisData.StallEvents
                .OrderByDescending(s => s.DurationMs)
                .Take(30)
                .Where(s => !IsZoomActive || (s.EndProgressPercent >= zoomStart && s.StartProgressPercent <= zoomEnd))
                .Select(s => BuildProgressOverlay(s.StartProgressPercent, s.EndProgressPercent, width, $"S {s.DurationMs / 1000:F1}s", zoomStart, zoomEnd, IsZoomActive)));
        TopAnomalies = new ObservableCollection<AnalysisAnomalyListItem>(AnalysisData.AnomalyEvents
            .OrderByDescending(a => a.SeverityScore)
            .Take(8)
            .Select(a => new AnalysisAnomalyListItem(a, L)));
        TopStalls = new ObservableCollection<AnalysisStallListItem>(AnalysisData.StallEvents
            .OrderByDescending(s => s.DurationMs)
            .Take(8)
            .Select(s => new AnalysisStallListItem(s, L)));
        SelectedAnomaly = TopAnomalies.FirstOrDefault();
        SelectedStall = TopStalls.FirstOrDefault();
        NotifyChartFlags();
    }

    private static AnalysisChartOverlayRegion BuildProgressOverlay(double startPercent, double endPercent, double chartWidth, string label, double zoomStart = 0, double zoomEnd = 100, bool zoom = false)
    {
        var start = Math.Clamp(Math.Min(startPercent, endPercent), zoom ? zoomStart : 0, zoom ? zoomEnd : 100);
        var end = Math.Clamp(Math.Max(startPercent, endPercent), zoom ? zoomStart : 0, zoom ? zoomEnd : 100);
        var range = Math.Max(0.001, (zoom ? zoomEnd - zoomStart : 100));
        var x = (start - (zoom ? zoomStart : 0)) / range * chartWidth;
        var width = Math.Max(2, (end - start) / range * chartWidth);
        return new AnalysisChartOverlayRegion(x, width, label);
    }

    private void NotifyChartFlags()
    {
        OnPropertyChanged(nameof(HasThroughputGraph));
        OnPropertyChanged(nameof(HasSeekGraph));
        OnPropertyChanged(nameof(HasTemperatureGraph));
    }

    private static string BuildTelemetryPolyline(IReadOnlyList<TestTelemetrySample> samples, double width, double height, double maxSpeed, bool useTimeAxis, double zoomStart = 0, double zoomEnd = 100, bool zoom = false)
    {
        var valid = samples.Where(s => s.SpeedMBps > 0 || s.IsStalled).ToList();
        if (valid.Count == 0) return string.Empty;
        var minElapsed = zoom && useTimeAxis
            ? valid.Select(s => s.ElapsedMs ?? 0).DefaultIfEmpty(0).Min()
            : 0d;
        var maxElapsed = valid.Select(s => s.ElapsedMs ?? 0).DefaultIfEmpty(0).Max();
        if (useTimeAxis && maxElapsed - minElapsed <= 0)
            maxElapsed = minElapsed + Math.Max(1, valid.Count - 1);
        return string.Join(' ', valid.Select((s, i) =>
        {
            var xRatio = useTimeAxis
                ? Math.Clamp(((s.ElapsedMs ?? i) - minElapsed) / Math.Max(1, maxElapsed - minElapsed), 0, 1)
                : zoom
                    ? (Math.Clamp(s.ProgressPercent, zoomStart, zoomEnd) - zoomStart) / Math.Max(0.001, zoomEnd - zoomStart)
                    : Math.Clamp(s.ProgressPercent, 0, 100) / 100.0;
            var speed = s.IsStalled ? 0 : Math.Max(0, s.SpeedMBps);
            var yRatio = speed / Math.Max(1, maxSpeed);
            return FormattableString.Invariant($"{xRatio * width:F1},{height - yRatio * height:F1}");
        }));
    }

    private static string BuildSeekPolyline(IReadOnlyList<SeekSampleRecord> samples, double width, double height, double maxLatency)
    {
        var valid = samples.Where(s => s.LatencyMs > 0 && !s.HasError).OrderBy(s => s.Index).ToList();
        if (valid.Count == 0) return string.Empty;
        var maxIndex = Math.Max(1, valid.Max(s => s.Index));
        return string.Join(' ', valid.Select(s =>
        {
            var x = (s.Index - 1) / (double)Math.Max(1, maxIndex - 1) * width;
            var y = height - (s.LatencyMs / Math.Max(1, maxLatency) * height);
            return FormattableString.Invariant($"{x:F1},{y:F1}");
        }));
    }

    private static string BuildTemperaturePolyline(IReadOnlyList<TemperatureSample> samples, double width, double height, int minTemp, int maxTemp)
    {
        if (samples.Count == 0) return string.Empty;
        var range = Math.Max(1, maxTemp - minTemp);
        return string.Join(' ', samples.Select((s, i) =>
        {
            var x = samples.Count == 1 ? 0 : i / (double)(samples.Count - 1) * width;
            var y = height - ((s.TemperatureCelsius - minTemp) / (double)range * height);
            return FormattableString.Invariant($"{x:F1},{y:F1}");
        }));
    }

    private void SelectSummary(TestAnalysisSummary? summary)
    {
        if (summary == null) return;
        SelectedSummary = summary;
    }

    private void SelectAnomaly(AnalysisAnomalyListItem? item)
    {
        if (item == null) return;
        SelectedAnomaly = item;
        SetZoom(item.Anomaly.StartProgressPercent, item.Anomaly.EndProgressPercent);
        StatusMessage = L.Get("Analysis.Status.AnomalySelected", item.DisplayText);
    }

    private void SelectStall(AnalysisStallListItem? item)
    {
        if (item == null) return;
        SelectedStall = item;
        SetZoom(item.Stall.StartProgressPercent, item.Stall.EndProgressPercent);
        StatusMessage = L.Get("Analysis.Status.StallSelected", item.DisplayText);
    }

    private void SetZoom(double startPercent, double endPercent, bool padding = true)
    {
        var pad = padding ? 0.5 : 0d;
        var start = Math.Clamp(Math.Min(startPercent, endPercent) - pad, 0, 100);
        var end = Math.Clamp(Math.Max(startPercent, endPercent) + pad, 0, 100);
        if (end - start < 0.000001)
        {
            start = Math.Max(0, start - 0.0005);
            end = Math.Min(100, end + 0.0005);
        }
        _zoomStartPercent = start;
        _zoomEndPercent = end;
        OnPropertyChanged(nameof(IsZoomActive));
        OnPropertyChanged(nameof(ZoomText));
        RebuildChartData();
        _ = ReloadZoomTelemetryAsync();
    }

    private void ResetZoom()
    {
        _zoomStartPercent = null;
        _zoomEndPercent = null;
        OnPropertyChanged(nameof(IsZoomActive));
        OnPropertyChanged(nameof(ZoomText));
        RebuildChartData();
        _ = ReloadZoomTelemetryAsync();
    }

    private async Task ReloadZoomTelemetryAsync()
    {
        var data = AnalysisData;
        if (data == null) return;
        var sessionId = data.Session.Id;
        var start = _zoomStartPercent ?? 0d;
        var end = _zoomEndPercent ?? 100d;
        var request = Interlocked.Increment(ref _zoomRequestVersion);
        try
        {
            var highResolution = await _analysisDataService.GetTelemetryRangeAsync(
                sessionId, start, end);
            if (request != _zoomRequestVersion || !ReferenceEquals(data, AnalysisData))
                return;
            data.TelemetrySamples = highResolution;
            OnPropertyChanged(nameof(FullTelemetryLine));
            RebuildChartData();
        }
        catch (Exception ex)
        {
            if (request == _zoomRequestVersion)
                StatusMessage = L.Get("Analysis.Status.ZoomDetailFailed", ex.Message);
        }
    }

    private async Task InitializeWorkspaceAsync()
    {
        var mode = await _settingsService.GetAnalysisWorkspaceModeAsync();
        _selectedWorkspaceMode = mode.ToString();
        OnPropertyChanged(nameof(SelectedWorkspaceMode));
        UpdateEffectiveMode();
        await LoadWorkspaceAsync();
    }

    private async Task SaveWorkspaceModeAsync()
    {
        if (Enum.TryParse<AnalysisWorkspaceMode>(SelectedWorkspaceMode, out var mode))
            await _settingsService.SetAnalysisWorkspaceModeAsync(mode);
    }

    private void UpdateEffectiveMode()
    {
        var selected = Enum.TryParse<AnalysisWorkspaceMode>(SelectedWorkspaceMode, out var parsed) ? parsed : AnalysisWorkspaceMode.Auto;
        EffectiveWorkspaceMode = selected switch
        {
            AnalysisWorkspaceMode.Compact => AnalysisWorkspaceMode.Compact,
            AnalysisWorkspaceMode.Full => AnalysisWorkspaceMode.Full,
            _ => AvailableWidth >= 1400 ? AnalysisWorkspaceMode.Full : AnalysisWorkspaceMode.Compact
        };
    }

    private void UpdateAnalysisBusyState() => IsLoadingAnalysis = _isLoadingWorkspace || _isLoadingSelection;

    private Task LoadWorkspaceAsync() => LoadWorkspaceAsync(CancellationToken.None);

    private async Task LoadWorkspaceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ReloadChartAppearanceAsync();
        }
        catch
        {
            _chartAppearance = ChartAppearanceSettings.Default;
        }
        try
        {
            _isLoadingWorkspace = true;
            UpdateAnalysisBusyState();
            StatusMessage = L.Get("Analysis.Status.LoadingData");
            var cards = await _diskCardRepository.GetAllAsync();
            var all = new ObservableCollection<TestAnalysisSummary>();
            foreach (var card in cards.OrderBy(c => c.ModelName))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var summaries = await _analysisDataService.GetDiskAnalysisSummariesAsync(card.Id, cancellationToken);
                foreach (var summary in summaries)
                    all.Add(summary);
            }
            int? previouslySelectedSessionId = SelectedSummary?.TestSessionId;
            AnalysisSummaries = all;
            // Refreshed summaries are new objects; retain a selection only if
            // the underlying TestSession is still present.
            StatusMessage = L.Get("Analysis.Status.LoadedCount", AnalysisSummaries.Count);
            SelectedSummary = AnalysisSummaries.FirstOrDefault(s =>
                s.TestSessionId == previouslySelectedSessionId) ??
                AnalysisSummaries.FirstOrDefault();
        }
        catch (Exception ex)
        {
            StatusMessage = L.Get("Analysis.Status.LoadFailed", ex.Message);
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), StatusMessage);
        }
        finally
        {
            _isLoadingWorkspace = false;
            UpdateAnalysisBusyState();
        }
    }

    private async Task LoadSelectedAnalysisAsync()
    {
        var summary = SelectedSummary;
        int request = Interlocked.Increment(ref _selectedAnalysisRequestVersion);
        Interlocked.Increment(ref _zoomRequestVersion);
        ResetSmartTrends();
        if (summary == null)
        {
            AnalysisData = null;
            // A cancelled/cleared selection has no successor request whose
            // finally block could release the busy state.
            _isLoadingSelection = false;
            UpdateAnalysisBusyState();
            return;
        }

        try
        {
            _isLoadingSelection = true;
            UpdateAnalysisBusyState();
            var result = await _analysisDataService.GetAnalysisDataAsync(summary.TestSessionId);
            // An older DB query must not display a different session's graph,
            // notes, SMART snapshot or error summaries.
            if (request != Volatile.Read(ref _selectedAnalysisRequestVersion) ||
                !ReferenceEquals(summary, SelectedSummary))
                return;

            AnalysisData = result;
            StatusMessage = result == null ? L.Get("Analysis.Status.MeasurementNotFound") :
                L.Get("Analysis.Status.DetailLoaded", summary.TestSessionId);

            await LoadSmartTrendsAsync(summary.DiskCardId, request);
        }
        catch (Exception ex)
        {
            if (request == Volatile.Read(ref _selectedAnalysisRequestVersion))
            {
                StatusMessage = L.Get("Analysis.Status.DetailFailed", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), StatusMessage);
            }
        }
        finally
        {
            if (request == Volatile.Read(ref _selectedAnalysisRequestVersion))
            {
                _isLoadingSelection = false;
                UpdateAnalysisBusyState();
            }
        }
    }

    private void ResetSmartTrends()
    {
        SmartTrendReport = null;
        SmartTrendTemperaturePoints = string.Empty;
        SmartTrendReallocatedPoints = string.Empty;
        SmartTrendWearPoints = string.Empty;
        SmartTrendPercentageUsedPoints = string.Empty;
        SmartTrendPendingSectorsPoints = string.Empty;
        OnPropertyChanged(nameof(HasSmartTrendCharts));
    }

    private async Task LoadSmartTrendsAsync(int diskCardId, int request)
    {
        try
        {
            var report = await _smartTrendService.BuildTrendReportAsync(diskCardId);
            if (request != Volatile.Read(ref _selectedAnalysisRequestVersion))
                return;
            SmartTrendReport = report;

            if (report.SnapshotCount >= 2)
            {
                // Build chart data for key metrics
                const double chartWidth = 520;
                const double chartHeight = 160;

                var tempTrend = report.Trends.FirstOrDefault(t => t.MetricName == "Teplota");
                if (tempTrend != null)
                    SmartTrendTemperaturePoints = _smartTrendService.BuildChartData(tempTrend, chartWidth, chartHeight).PolylinePoints;

                var reallocTrend = report.Trends.FirstOrDefault(t => t.MetricName == "Reallocated Sectors");
                if (reallocTrend != null)
                    SmartTrendReallocatedPoints = _smartTrendService.BuildChartData(reallocTrend, chartWidth, chartHeight).PolylinePoints;

                var wearTrend = report.Trends.FirstOrDefault(t => t.MetricName == "Wear Leveling");
                if (wearTrend != null)
                    SmartTrendWearPoints = _smartTrendService.BuildChartData(wearTrend, chartWidth, chartHeight).PolylinePoints;

                var pctUsedTrend = report.Trends.FirstOrDefault(t => t.MetricName == "Percentage Used");
                if (pctUsedTrend != null)
                    SmartTrendPercentageUsedPoints = _smartTrendService.BuildChartData(pctUsedTrend, chartWidth, chartHeight).PolylinePoints;

                var pendingTrend = report.Trends.FirstOrDefault(t => t.MetricName == "Pending Sectors");
                if (pendingTrend != null)
                    SmartTrendPendingSectorsPoints = _smartTrendService.BuildChartData(pendingTrend, chartWidth, chartHeight).PolylinePoints;

                OnPropertyChanged(nameof(HasSmartTrendCharts));
            }
        }
        catch
        {
            // Non-critical - trends are supplementary, but a stale request
            // must not erase the newly selected disk's trend display.
            if (request == Volatile.Read(ref _selectedAnalysisRequestVersion))
                ResetSmartTrends();
        }
    }

}

public sealed record AnalysisChartOverlayRegion(double X, double Width, string Label);

public sealed class AnalysisAnomalyListItem
{
    private readonly LocaleService _locale;
    public AnalysisAnomalyListItem(TestAnomalyEvent anomaly, LocaleService locale)
    {
        Anomaly = anomaly;
        _locale = locale;
    }
    public TestAnomalyEvent Anomaly { get; }
    public string DisplayText => $"Severity {Anomaly.SeverityScore:F0} | @{Anomaly.StartProgressPercent:F1}-{Anomaly.EndProgressPercent:F1}% | {Anomaly.MinSpeedMBps:F1}-{Anomaly.MaxSpeedMBps:F1} MB/s";
    public string DetailText => _locale.Get("Analysis.Anomaly.Detail",
        Anomaly.Phase,
        Anomaly.StartProgressPercent, Anomaly.EndProgressPercent,
        Anomaly.DurationMs / 1000d,
        Anomaly.MinSpeedMBps, Anomaly.AvgSpeedMBps, Anomaly.MaxSpeedMBps,
        Anomaly.MaxDeviationPercent, Anomaly.SeverityScore,
        Anomaly.StartLba512, Anomaly.EndLba512,
        Anomaly.StartBytesProcessed, Anomaly.EndBytesProcessed,
        Anomaly.DefectType ?? "n/a");
}

public sealed class AnalysisStallListItem
{
    private readonly LocaleService _locale;
    public AnalysisStallListItem(TestStallEvent stall, LocaleService locale)
    {
        Stall = stall;
        _locale = locale;
    }
    public TestStallEvent Stall { get; }
    public string DisplayText => $"{Stall.DurationMs / 1000:F2}s | @{Stall.StartProgressPercent:F1}-{Stall.EndProgressPercent:F1}% | {FormatSpeed(Stall.LastSpeedBeforeStallMBps)} -> {FormatSpeed(Stall.FirstSpeedAfterStallMBps)}";
    public string DetailText => _locale.Get("Analysis.Stall.Detail",
        Stall.Phase,
        Stall.StartedAtUtc, Stall.EndedAtUtc,
        Stall.DurationMs / 1000d,
        Stall.StartProgressPercent, Stall.EndProgressPercent,
        Stall.BytesProcessed,
        FormatSpeed(Stall.LastSpeedBeforeStallMBps), FormatSpeed(Stall.FirstSpeedAfterStallMBps));
    private static string FormatSpeed(double? value) => value.HasValue ? $"{value.Value:F1} MB/s" : "n/a";
}
