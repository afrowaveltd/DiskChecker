using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace DiskChecker.UI.Avalonia.ViewModels;

/// <summary>
/// Manual test profile for when SMART data is unavailable.
/// </summary>
public enum ManualTestProfile
{
    /// <summary>Conservative — aged/fragile disk, reduced seek counts.</summary>
    Conservative = 0,
    /// <summary>Standard — medium-wear disk, balanced test (default).</summary>
    Standard = 1,
    /// <summary>Aggressive — young/healthy disk, full test intensity.</summary>
    Aggressive = 2
}

/// <summary>
/// Represents one phase in the Absolute Destructive Test timeline.
/// </summary>
public partial class TestPhaseViewModel : ObservableObject
{
    [ObservableProperty] private string _name = string.Empty;
    public string Icon { get; init; } = string.Empty;
    public int PhaseIndex { get; init; }

    [ObservableProperty] private TestPhaseStatus _status = TestPhaseStatus.Pending;
    [ObservableProperty] private string _detail = string.Empty;
    [ObservableProperty] private double _progressPercent;
}

public enum TestPhaseStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Skipped
}

/// <summary>
/// Orchestrates the Absolute Destructive Test: Sanitize₁ → Seek×3 → Sanitize₂ → Certificate.
/// Captures SMART snapshots and temperature at every checkpoint.
/// </summary>
public partial class AbsoluteDestructiveTestViewModel : ViewModelBase, INavigableViewModel, IDisposable, INavigationActivity
{
    /// <inheritdoc />
    public bool IsNavigationBlocked => IsTesting;

    // ──────────────────────────────────────────────
    //  Dependencies
    // ──────────────────────────────────────────────

    private readonly INavigationService _navigationService;
    private readonly ISelectedDiskService _selectedDiskService;
    private readonly IDialogService _dialogService;
    private readonly IDiskSanitizationService _sanitizationService;
    private readonly DestructiveTargetGuard? _targetGuard;
    private DestructiveTargetIdentity? _confirmedTarget;
    private readonly SeekTestService _seekTestService;
    private readonly ISmartaProvider _smartaProvider;
    private readonly SmartCheckService _smartCheckService;
    private readonly IDiskCardRepository _diskCardRepository;
    private readonly ICertificateGenerator _certificateGenerator;
    private readonly TestCompletionNotificationService _notificationService;
    private readonly IPowerManagementService _powerManagementService;
    private readonly IDiskTemperatureMonitor _temperatureMonitor;

    // ──────────────────────────────────────────────
    //  State
    // ──────────────────────────────────────────────

    private CancellationTokenSource? _testCancellation;
    private LongTestRecoveryJournal? _recoveryJournal;
    private bool _disposed;
    private DateTime _testStartTime;
    private DateTime _phaseStartTime;
    private DateTime _lastUiUpdate = DateTime.MinValue;
    private SanitizationPassCounters? _sanitizeCounters;
    private readonly ISettingsService? _appearanceSettings;
    private readonly DiskCardTestService? _cardTestService;
    private CoreDriveInfo? _resultDrive;
    private string? _pendingSessionJson;
    private bool _sessionPersisted;
    private bool _certificatePersisted;
    private string? _saveFailure;
    private string? _recoveryWarning;
    private ChartAppearanceSettings _chartAppearance = ChartAppearanceSettings.Default;
    private int _activeSanitizePass;
    private bool _activeSanitizeWrite;
    public global::Avalonia.Media.IBrush Pass1WriteBrush => LegendBrush(1, true);
    public global::Avalonia.Media.IBrush Pass1ReadBrush => LegendBrush(1, false);
    public global::Avalonia.Media.IBrush Pass2WriteBrush => LegendBrush(2, true);
    public global::Avalonia.Media.IBrush Pass2ReadBrush => LegendBrush(2, false);
    public double Pass1WriteWidth => StyleFor(1, true).Width;
    public double Pass1ReadWidth => StyleFor(1, false).Width;
    public double Pass2WriteWidth => StyleFor(2, true).Width;
    public double Pass2ReadWidth => StyleFor(2, false).Width;
    private const int UiUpdateThrottleMs = 100; // Update UI max every 100ms
    private IPowerManagementSession? _powerSession;

    // SMART snapshots at each checkpoint
    private SmartaData? _smartBaseline;
    private SmartaData? _smartAfterSanitize1;
    private SmartaData? _smartPreSeekFs;
    private SmartaData? _smartPostSeekFs;
    private SmartaData? _smartPreSeekRandom;
    private SmartaData? _smartPostSeekRandom;
    private SmartaData? _smartPreSeekSkip;
    private SmartaData? _smartPostSeekSkip;
    private SmartaData? _smartFinal;

    // Sanitization results
    private SanitizationResult? _sanitize1Result;
    private SanitizationResult? _sanitize2Result;

    // Adaptive speed samplers for anomaly detection
    private AdaptiveSpeedSampler? _samplerPass1;
    private AdaptiveSpeedSampler? _samplerPass2;
    private string? _anomalyReport;

    // Seek results
    private SeekTestResult? _seekFullStrokeResult;
    private SeekTestResult? _seekRandomResult;
    private SeekTestResult? _seekSkipResult;

    // Chart data for current phase
    private readonly ObservableCollection<ObservablePoint> _currentPhasePoints = new();
    private readonly ObservableCollection<ObservablePoint> _readPhasePoints = new();

    // ── Sanitization chart (persists across both sanitization passes) ──
    private readonly ObservableCollection<ObservablePoint> _sanitizePass1WritePoints = new();
    private readonly ObservableCollection<ObservablePoint> _sanitizePass1ReadPoints = new();
    private readonly ObservableCollection<ObservablePoint> _sanitizePass2WritePoints = new();
    private readonly ObservableCollection<ObservablePoint> _sanitizePass2ReadPoints = new();

    // ── Seek result charts (one per seek type, switchable) ──
    private readonly ObservableCollection<ObservablePoint> _seekFullStrokePoints = new();
    private readonly ObservableCollection<ObservablePoint> _seekRandomPoints = new();
    private readonly ObservableCollection<ObservablePoint> _seekSkipPoints = new();

    // ──────────────────────────────────────────────
    //  Observable properties
    // ──────────────────────────────────────────────

    [ObservableProperty] private CoreDriveInfo? _selectedDrive;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private bool _wasAborted;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private double _currentPhaseProgress;
    [ObservableProperty] private string _currentPhaseName = string.Empty;
    [ObservableProperty] private string _elapsedTime = "00:00";
    [ObservableProperty] private string _estimatedRemaining = "--:--";
    [ObservableProperty] private int _currentTemperature;
    [ObservableProperty] private int _minTemperature = int.MaxValue;
    [ObservableProperty] private int _maxTemperature;
    [ObservableProperty] private bool _isSmartAvailable;
    [ObservableProperty] private bool _showManualProfileSelector;
    [ObservableProperty] private ManualTestProfile _selectedManualProfile = ManualTestProfile.Standard;
    [ObservableProperty] private string _smartBaselineSummary = string.Empty;
    [ObservableProperty] private string _smartCurrentSummary = string.Empty;
    [ObservableProperty] private string _smartDeltaSummary = "—";
    [ObservableProperty] private bool _hasResults;
    [ObservableProperty] private string _resultsSummary = string.Empty;
    [ObservableProperty] private string _sanitizeComparisonSummary = string.Empty;
    [ObservableProperty] private string _seekResultsSummary = string.Empty;
    [ObservableProperty] private bool _isCertificateReady;
    [ObservableProperty] private DiskCertificate? _certificate;

    // ── Sanitization chart properties ──
    [ObservableProperty] private string _sanitizeChartTitle = "Sanitizace"; // Will be set from locale in constructor
    [ObservableProperty] private string _sanitizeDataWritten = "Zapsáno: 0 / 0 GB";
    [ObservableProperty] private string _sanitizeDataRead = "Přečteno: 0 / 0 GB";
    [ObservableProperty] private double _sanitizeProgressPercent;
    [ObservableProperty] private bool _isSanitizePass2; // true when second pass is running

    // ── Sanitization chart series toggles ──
    [ObservableProperty] private bool _showSanitizePass1Write = true;
    [ObservableProperty] private bool _showSanitizePass1Read = true;
    [ObservableProperty] private bool _showSanitizePass2Write = true;
    [ObservableProperty] private bool _showSanitizePass2Read = true;

    // ── Seek chart properties (switchable) ──
    [ObservableProperty] private string _seekChartTitle = "Seek: Full Stroke";
    [ObservableProperty] private int _selectedSeekChartIndex; // 0=FullStroke, 1=Random, 2=Skip
    [ObservableProperty] private bool _hasSeekCharts;

    // ── Post-test statistics ──
    [ObservableProperty] private string _postTestStatistics = string.Empty;
    [ObservableProperty] private string _smartChangeDetails = string.Empty;

    // ── Disk recovery ──
    private SanitizationRecoveryState _activeRecoveryState;
    [ObservableProperty] private bool _isDiskRecoveryActive;
    [ObservableProperty] private string _diskRecoveryStatus = string.Empty;
    [ObservableProperty] private int _diskRecoverySecondsRemaining;
    [ObservableProperty] private string _diskRecoveryCountdown = string.Empty;
    [ObservableProperty] private int _diskDisappearanceCount;
    [ObservableProperty] private string _diskDisappearanceLog = string.Empty;

    // Phase timeline
    public ObservableCollection<TestPhaseViewModel> Phases { get; } = new();

    // Manual profile options
    public ObservableCollection<ManualProfileOption> ManualProfiles { get; } = new();

    // LiveCharts for current phase
    public ObservableCollection<ObservablePoint> CurrentPhasePoints => _currentPhasePoints;
    public ObservableCollection<ObservablePoint> ReadPhasePoints => _readPhasePoints;

    [ObservableProperty] private ISeries[] _currentPhaseSeries = Array.Empty<ISeries>();

    public Axis[] CurrentPhaseXAxes { get; }

    public Axis[] CurrentPhaseYAxes { get; }

    // ── Sanitization chart series (two passes, different colors) ──
    // MUST initialize with dummy series + axes so LiveCharts2 SkiaSharp initializes
    // its render surface immediately. Array.Empty causes a permanently black chart.
    [ObservableProperty] private ISeries[] _sanitizeChartSeries = new ISeries[]
    {
        new LineSeries<ObservablePoint>
        {
            Values = new ObservableCollection<ObservablePoint>(),
            Fill = null, Stroke = null, GeometrySize = 0, LineSmoothness = 0
        }
    };
    [ObservableProperty] private Axis[] _sanitizeChartXAxes = new Axis[]
    {
        new Axis { Name = "Progres (%)", NameTextSize = 10, TextSize = 9, MinLimit = 0, MaxLimit = 100, Labeler = v => v.ToString("F0") }
    };
    [ObservableProperty] private Axis[] _sanitizeChartYAxes = new Axis[]
    {
        new Axis { Name = "MB/s", NameTextSize = 10, TextSize = 9, MinLimit = 0, Labeler = v => $"{v:F0}" }
    };

    // ── Seek chart series (switchable) ──
    // MUST initialize with dummy series + axes so LiveCharts2 SkiaSharp initializes
    // its render surface immediately. Array.Empty causes a permanently black chart.
    [ObservableProperty] private ISeries[] _seekChartSeries = new ISeries[]
    {
        new LineSeries<ObservablePoint>
        {
            Values = new ObservableCollection<ObservablePoint>(),
            Fill = null, Stroke = null, GeometrySize = 0, LineSmoothness = 0
        }
    };
    [ObservableProperty] private Axis[] _seekChartXAxes = new Axis[]
    {
        new Axis { Name = "Seek #", NameTextSize = 10, TextSize = 9, MinLimit = 0, Labeler = v => v.ToString("F0") }
    };
    [ObservableProperty] private Axis[] _seekChartYAxes = new Axis[]
    {
        new Axis { Name = "Latence (ms)", NameTextSize = 10, TextSize = 9, MinLimit = 0, Labeler = v => $"{v:F1}" }
    };
    [ObservableProperty] private bool _isGeneratingCertificate;
    [ObservableProperty] private string _certificateProgressText = string.Empty;

    // ──────────────────────────────────────────────
    //  Constructor
    // ──────────────────────────────────────────────

    public AbsoluteDestructiveTestViewModel(
        INavigationService navigationService,
        ISelectedDiskService selectedDiskService,
        IDialogService dialogService,
        IDiskSanitizationService sanitizationService,
        SeekTestService seekTestService,
        ISmartaProvider smartaProvider,
        SmartCheckService smartCheckService,
        IDiskCardRepository diskCardRepository,
        ICertificateGenerator certificateGenerator,
        TestCompletionNotificationService notificationService,
        IPowerManagementService powerManagementService,
        IDiskTemperatureMonitor temperatureMonitor,
        DestructiveTargetGuard? targetGuard = null,
        ISettingsService? appearanceSettings = null,
        DiskCardTestService? cardTestService = null)
    {
        _navigationService = navigationService;
        _selectedDiskService = selectedDiskService;
        _dialogService = dialogService;
        _sanitizationService = sanitizationService;
        _targetGuard = targetGuard;
        _appearanceSettings = appearanceSettings;
        _cardTestService = cardTestService;
        _seekTestService = seekTestService;
        _smartaProvider = smartaProvider;
        _smartCheckService = smartCheckService;
        _diskCardRepository = diskCardRepository;
        _certificateGenerator = certificateGenerator;
        _notificationService = notificationService;
        _powerManagementService = powerManagementService;
        _temperatureMonitor = temperatureMonitor;
        _temperatureMonitor.TemperatureChanged += OnMonitorTemperatureChanged;
        _temperatureMonitor.ThresholdExceeded += OnMonitorThresholdExceeded;

        // Build manual profiles
        ManualProfiles.Add(new() { Profile = ManualTestProfile.Conservative, Name = L.Get("DestructiveTest.Profile.Conservative"), Description = L.Get("DestructiveTest.Profile.ConservativeDesc"), SeekCount = 800 });
        ManualProfiles.Add(new() { Profile = ManualTestProfile.Standard, Name = L.Get("DestructiveTest.Profile.Standard"), Description = L.Get("DestructiveTest.Profile.StandardDesc"), SeekCount = 1500 });
        ManualProfiles.Add(new() { Profile = ManualTestProfile.Aggressive, Name = L.Get("DestructiveTest.Profile.Aggressive"), Description = L.Get("DestructiveTest.Profile.AggressiveDesc"), SeekCount = 3000 });

        // Build phase timeline
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.Prep"), Icon = "🔍", PhaseIndex = 0 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.Sanitize1"), Icon = "🧹", PhaseIndex = 1 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.SeekFS"), Icon = "↔️", PhaseIndex = 2 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.SeekRND"), Icon = "🎲", PhaseIndex = 3 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.SeekSKIP"), Icon = "⏭️", PhaseIndex = 4 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.Sanitize2"), Icon = "🧹", PhaseIndex = 5 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.Finalize"), Icon = "📄", PhaseIndex = 6 });
        Phases.Add(new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.Partition"), Icon = "📋", PhaseIndex = 7 });

        // Initialize localized strings
        SmartCurrentSummary = L.Get("DestructiveTest.Waiting");

        // LiveCharts setup
        SetCurrentPhaseStyle(_chartAppearance.ActiveWrite, _currentPhasePoints);

        CurrentPhaseXAxes = new Axis[]
        {
            new Axis
            {
                Name = L.Get("DestructiveTest.Chart.Sample"),
                MinLimit = null,
                MaxLimit = null,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        CurrentPhaseYAxes = new Axis[]
        {
            new Axis
            {
                Name = "ms / MB/s",
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        RebuildSanitizeChart();

        SanitizeChartXAxes = new Axis[]
        {
            new Axis
            {
                Name = L.Get("DestructiveTest.Chart.Progress"),
                MinLimit = 0,
                MaxLimit = 100,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        SanitizeChartYAxes = new Axis[]
        {
            new Axis
            {
                Name = "MB/s",
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        // Seek chart – single chart, switchable data
        SeekChartSeries = new ISeries[]
        {
            new LineSeries<ObservablePoint>
            {
                Name = L.Get("DestructiveTest.Chart.Latency"),
                Values = _seekFullStrokePoints,
                Fill = null,
                GeometrySize = 3,
                GeometryFill = new SolidColorPaint(SKColor.Parse(_chartAppearance.Seek.Color)),
                GeometryStroke = new SolidColorPaint(SKColor.Parse(_chartAppearance.Seek.Color), 1),
                Stroke = CreateChartStroke(_chartAppearance.Seek),
                LineSmoothness = 0,
                AnimationsSpeed = TimeSpan.Zero
            }
        };

        SeekChartXAxes = new Axis[]
        {
            new Axis
            {
                Name = L.Get("DestructiveTest.Chart.SeekNumber"),
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        SeekChartYAxes = new Axis[]
        {
            new Axis
            {
                Name = L.Get("DestructiveTest.Chart.LatencyMs"),
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        // Initialize observable properties with localized values
        SetLocalizedStatus("DestructiveTest.Status.Ready");
        SmartBaselineSummary = L.Get("DestructiveTest.Waiting");
        OnLocaleChanged();
    }

    // ──────────────────────────────────────────────
    //  Navigation
    // ──────────────────────────────────────────────

    public void OnNavigatedTo()
    {
        SelectedDrive = _selectedDiskService.SelectedDisk;
        if (SelectedDrive == null)
        {
            SetLocalizedStatus("DestructiveTest.Status.NoDisk");
            return;
        }

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            await ReloadChartAppearanceAsync();
            SetLocalizedStatus("DestructiveTest.Status.CheckingSmart");

            // Use pre-detected SMART support flag to avoid device contention
            if (SelectedDrive!.SupportsSmart)
            {
                var smarta = await _smartaProvider.GetSmartaDataAsync(
                    SelectedDrive.Path, CancellationToken.None);

                if (smarta != null)
                {
                    IsSmartAvailable = true;
                    ShowManualProfileSelector = false;
                    _smartBaseline = smarta;
                    SmartBaselineSummary = FormatSmartSummary(smarta, "Výchozí");
                    SetLocalizedStatus("DestructiveTest.Status.SmartAvailable", smarta.DeviceModel);
                }
                else
                {
                    IsSmartAvailable = false;
                    ShowManualProfileSelector = true;
                    SmartBaselineSummary = L.Get("DestructiveTest.Status.SmartUnavailable");
                    SetLocalizedStatus("DestructiveTest.Status.SmartUnavailable");
                }
            }
            else
            {
                IsSmartAvailable = false;
                ShowManualProfileSelector = true;
                SmartBaselineSummary = L.Get("DestructiveTest.Status.SmartUnavailable");
                SetLocalizedStatus("DestructiveTest.Status.SmartUnavailable");
            }
        }
        catch
        {
            IsSmartAvailable = false;
            ShowManualProfileSelector = true;
            SmartBaselineSummary = L.Get("DestructiveTest.Status.SmartUnavailable");
            SetLocalizedStatus("DestructiveTest.Status.SmartUnavailable");
        }
    }

    // ──────────────────────────────────────────────
    //  Commands
    // ──────────────────────────────────────────────

    [RelayCommand]
    private async Task StartTestAsync()
    {
        if (SelectedDrive == null)
        {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Common.NoDiskSelected"));
            return;
        }

        if (!IsSmartAvailable && ShowManualProfileSelector)
        {
            ShowManualProfileSelector = false;
        }

        _confirmedTarget = DestructiveTargetIdentity.Capture(SelectedDrive);
        var confirmed = await _dialogService.ShowDangerConfirmationAsync(
            L.Get("DestructiveTest.ConfirmTitle"),
            string.Format(L.Get("DestructiveTest.ConfirmMessage"),
                SelectedDrive.Name, SelectedDrive.Path,
                FormatBytes(SelectedDrive.TotalSize)));








        if (!confirmed) return;

        try
        {
            await VerifyConfirmedTargetAsync(SelectedDrive.Path, CancellationToken.None);
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), ex.Message);
            return;
        }

        // Same persistence readiness checks as ordinary sanitization.
        if (_cardTestService == null)
        {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), "Disk result persistence service is unavailable.");
            return;
        }
        var databaseReady = await _cardTestService.CheckDatabaseWriteReadyAsync();
        if (!databaseReady.IsReady)
        {
            SetLocalizedStatus("SurfaceTest.Preflight.DatabaseFailed", databaseReady.Detail);
            await _dialogService.ShowErrorAsync(L.Get("SurfaceTest.Preflight.Title"), StatusMessage);
            return;
        }
        var telemetryReady = DiskTelemetryArchive.InspectStorage();
        if (!telemetryReady.IsWritable)
        {
            SetLocalizedStatus("SurfaceTest.Preflight.TelemetryFailed",
                telemetryReady.DirectoryPath, telemetryReady.Failure ?? "unknown error");
            await _dialogService.ShowErrorAsync(L.Get("SurfaceTest.Preflight.Title"), StatusMessage);
            return;
        }
        if (telemetryReady.PendingCount > 0)
            await _dialogService.ShowWarningAsync(L.Get("SurfaceTest.Preflight.Title"),
                L.Get("SurfaceTest.Preflight.Pending", telemetryReady.PendingCount,
                    telemetryReady.OlderThanOneDayCount, telemetryReady.DirectoryPath));

        // The checkpoint header must exist before any physical destructive I/O.
        try
        {
            _recoveryJournal = new LongTestRecoveryJournal(SelectedDrive, "AbsoluteDestructive");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await _dialogService.ShowErrorAsync("Recovery storage",
                "Unable to create a durable test checkpoint; no raw disk operation was started. " +
                ex.Message);
            return;
        }

        _testCancellation = new CancellationTokenSource();
        _testStartTime = DateTime.UtcNow;
        IsTesting = true;
        _activeRecoveryState = SanitizationRecoveryState.None;
        IsDiskRecoveryActive = false;
        DiskRecoveryStatus = string.Empty;
        DiskDisappearanceCount = 0;
        DiskDisappearanceLog = string.Empty;
        IsCompleted = false;
        WasAborted = false;
        HasResults = false;
        IsCertificateReady = false;
        Certificate = null;
        _pendingSessionJson = null;
        _sessionPersisted = false;
        _certificatePersisted = false;
        _saveFailure = null;
        _recoveryWarning = null;
        // Freeze the identity used to store/retry this measurement, not a
        // mutable selection that can later point at a different physical disk.
        _resultDrive = new CoreDriveInfo
        {
            Path = SelectedDrive.Path, Name = SelectedDrive.Name, Model = SelectedDrive.Model,
            SerialNumber = SelectedDrive.SerialNumber, SerialNumberFromSmart = SelectedDrive.SerialNumberFromSmart,
            FirmwareVersion = SelectedDrive.FirmwareVersion, TotalSize = SelectedDrive.TotalSize,
            Interface = SelectedDrive.Interface, BusType = SelectedDrive.BusType,
            IsPhysical = SelectedDrive.IsPhysical, IsRemovable = SelectedDrive.IsRemovable,
            IsRotational = SelectedDrive.IsRotational, IsSolidState = SelectedDrive.IsSolidState,
            MediaType = SelectedDrive.MediaType, SupportsSmart = SelectedDrive.SupportsSmart
        };
        OverallProgress = 0;
        ResetSanitizationCounters(_confirmedTarget!.Capacity);

        // Reset all phases
        _phaseDetailRenderers.Clear();
        foreach (var p in Phases) { p.Status = TestPhaseStatus.Pending; p.Detail = string.Empty; p.ProgressPercent = 0; }

        try
        {
            // Start power management session
            try
            {
                _powerSession = await _powerManagementService.BeginTestSessionAsync(_testCancellation.Token);
                SetLocalizedStatus("DestructiveTest.Status.PowerActive");
            }
            catch (Exception ex)
            {
                // Non-critical — test can continue without power management
                await _dialogService.ShowWarningAsync(L.Get("Common.Warning"), 
                    string.Format(L.Get("DestructiveTest.PowerManagementFailed"), ex.Message) + "\n\n" +
                    L.Get("DestructiveTest.PowerManagementWarning"));
            }

            await ReloadChartAppearanceAsync();
            await RunAllPhasesAsync(_testCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            TryRecoveryUpdate(j => j.RecordFailure("User cancelled the absolute destructive test.", cancelled: true));
            WasAborted = true;
            SetLocalizedStatus("DestructiveTest.Cancelled");
        }
        catch (Exception ex)
        {
            TryRecoveryUpdate(j => j.RecordFailure(ex.Message));
            WasAborted = true;
            SetLocalizedStatus("DestructiveTest.Error", ex.Message);
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), string.Format(L.Get("Common.TestFailedWith"), ex.Message));
        }
        finally
        {
            // Restore power settings
            if (_powerSession != null)
            {
                try
                {
                    await _powerSession.RestoreAsync();
                    _powerSession.Dispose();
                    _powerSession = null;
                    // A successful power restore must not replace the final
                    // disk result or a later SMTP/PDF delivery warning.
                }
                catch (Exception ex)
                {
                    // Preserve an existing completion/notification message,
                    // but still report the independent power restore failure.
                    var powerWarning = L.Get("DestructiveTest.Status.PowerRestoreError", ex.Message);
                    StatusMessage = string.IsNullOrWhiteSpace(StatusMessage)
                        ? powerWarning : StatusMessage + Environment.NewLine + powerWarning;
                }
            }

            IsDiskRecoveryActive = false;
            _activeRecoveryState = SanitizationRecoveryState.None;
            IsTesting = false;
            _temperatureMonitor.StopMonitoring();
            _testCancellation?.Dispose();
            _testCancellation = null;
        }
    }

    [RelayCommand]
    private void CancelTest()
    {
        SetLocalizedStatus("DestructiveTest.Status.Interrupting");
        _testCancellation?.Cancel();
    }

    [RelayCommand]
    private async Task GenerateCertificateAsync()
    {
        if (!IsCertificateReady || Certificate == null)
        {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Common.CertNotReady"));
            return;
        }

        try
        {
            SetLocalizedStatus("DestructiveTest.Status.GeneratingCert");
            if (!_certificatePersisted && !await SaveTestSessionAsync())
            {
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), _saveFailure ?? L.Get("Notification.CertificateNotSaved"));
                return;
            }
            SetLocalizedStatus("DestructiveTest.Status.CertSaved", Certificate.CertificateNumber);

            _selectedDiskService.SelectedCertificateId = Certificate.Id;
            _navigationService.NavigateTo<CertificateViewModel>();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), string.Format(L.Get("Common.CertSaveFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void GoBack()
    {
        if (IsTesting)
        {
            _ = _dialogService.ShowErrorAsync(L.Get("Common.TestRunning"), L.Get("Common.CannotLeaveDuringTest"));
            return;
        }
        _navigationService.NavigateTo<DiskSelectionViewModel>();
    }

    [RelayCommand]
    private void SwitchSeekChart(string param)
    {
        if (!int.TryParse(param, out var index)) return;
        SelectedSeekChartIndex = index;

        var (title, points) = index switch
        {
            0 => (L.Get("SeekTest.FullStroke"), _seekFullStrokePoints),
            1 => (L.Get("SeekTest.Random"), _seekRandomPoints),
            2 => (L.Get("SeekTest.Skip"), _seekSkipPoints),
            _ => (L.Get("SeekTest.FullStroke"), _seekFullStrokePoints)
        };

        SeekChartTitle = title;
        ApplySeekChartSeries(points);
    }

    /// <summary>
    /// Refreshes the seek chart to show the currently selected seek type.
    /// Called after a seek phase completes so the chart renders the collected data.
    /// </summary>
    private void RefreshSeekChart()
    {
        var points = SelectedSeekChartIndex switch
        {
            0 => _seekFullStrokePoints,
            1 => _seekRandomPoints,
            2 => _seekSkipPoints,
            _ => _seekFullStrokePoints
        };
        ApplySeekChartSeries(points);
    }

    private void ApplySeekChartSeries(ObservableCollection<ObservablePoint> points)
    {
        var newSeries = new ISeries[]
        {
            new LineSeries<ObservablePoint>
            {
                Name = L.Get("DestructiveTest.Chart.Latency"),
                Values = points,
                Fill = null,
                GeometrySize = 3,
                GeometryFill = new SolidColorPaint(SKColor.Parse(_chartAppearance.Seek.Color)),
                GeometryStroke = new SolidColorPaint(SKColor.Parse(_chartAppearance.Seek.Color), 1),
                Stroke = CreateChartStroke(_chartAppearance.Seek),
                LineSmoothness = 0,
                AnimationsSpeed = TimeSpan.Zero
            }
        };
        var newXAxes = new Axis[]
        {
            new Axis
            {
                Name = L.Get("DestructiveTest.Chart.SeekNumber"),
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };
        var newYAxes = new Axis[]
        {
            new Axis
            {
                Name = L.Get("DestructiveTest.Chart.LatencyMs"),
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10
            }
        };

        // Two-step assignment forces LiveCharts2 SkiaSharp to detect the change and redraw
        SeekChartSeries = Array.Empty<ISeries>();
        SeekChartXAxes = Array.Empty<Axis>();
        SeekChartYAxes = Array.Empty<Axis>();
        SeekChartSeries = newSeries;
        SeekChartXAxes = newXAxes;
        SeekChartYAxes = newYAxes;
    }

    [RelayCommand]
    private void ToggleSanitizeSeries(string param)
    {
        switch (param)
        {
            case "pass1write": ShowSanitizePass1Write = !ShowSanitizePass1Write; break;
            case "pass1read": ShowSanitizePass1Read = !ShowSanitizePass1Read; break;
            case "pass2write": ShowSanitizePass2Write = !ShowSanitizePass2Write; break;
            case "pass2read": ShowSanitizePass2Read = !ShowSanitizePass2Read; break;
        }
        RebuildSanitizeChart();
    }

    private ChartLineStyle StyleFor(int pass, bool write) =>
        _chartAppearance.ForSanitization(write, _activeSanitizePass == pass && _activeSanitizeWrite == write);

    private global::Avalonia.Media.IBrush LegendBrush(int pass, bool write) =>
        new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(StyleFor(pass, write).Color));

    internal static SolidColorPaint CreateChartStroke(ChartLineStyle style) => ChartStrokeFactory.Create(style);

    private LineSeries<ObservablePoint> CreateChartLine(string name, ObservableCollection<ObservablePoint> points, ChartLineStyle style) =>
        new()
        {
            Name = name, Values = points, Fill = null, GeometrySize = 0,
            Stroke = CreateChartStroke(style), LineSmoothness = 0, AnimationsSpeed = TimeSpan.Zero
        };

    private void SetCurrentPhaseStyle(ChartLineStyle style, ObservableCollection<ObservablePoint> points)
    {
        CurrentPhaseSeries = new ISeries[] { CreateChartLine("", points, style) };
    }

    private void SetActiveSanitizePhase(int pass, bool write)
    {
        if (_activeSanitizePass == pass && _activeSanitizeWrite == write) return;
        _activeSanitizePass = pass;
        _activeSanitizeWrite = write;
        RebuildSanitizeChart();
        if (pass > 0)
            SetCurrentPhaseStyle(_chartAppearance.ForSanitization(write, true),
                write ? _currentPhasePoints : _readPhasePoints);
    }

    private void RebuildSanitizeChart()
    {
        var entries = new[]
        {
            (Pass: 1, Write: true, Show: ShowSanitizePass1Write, Key: "DestructiveTest.Sanitize.Write1", Points: _sanitizePass1WritePoints),
            (Pass: 1, Write: false, Show: ShowSanitizePass1Read, Key: "DestructiveTest.Sanitize.Read1", Points: _sanitizePass1ReadPoints),
            (Pass: 2, Write: true, Show: ShowSanitizePass2Write, Key: "DestructiveTest.Sanitize.Write2", Points: _sanitizePass2WritePoints),
            (Pass: 2, Write: false, Show: ShowSanitizePass2Read, Key: "DestructiveTest.Sanitize.Read2", Points: _sanitizePass2ReadPoints)
        };
        // Add the active series last and give its paint priority when curves overlap.
        var seriesList = new List<ISeries>();
        foreach (var entry in entries.Where(e => e.Show).OrderBy(e => e.Pass == _activeSanitizePass && e.Write == _activeSanitizeWrite))
        {
            var line = CreateChartLine(L.Get(entry.Key), entry.Points, StyleFor(entry.Pass, entry.Write));
            if (line.Stroke is SolidColorPaint stroke)
                stroke.ZIndex = entry.Pass == _activeSanitizePass && entry.Write == _activeSanitizeWrite ? 10 : 1;
            seriesList.Add(line);
        }
        SanitizeChartSeries = Array.Empty<ISeries>();
        SanitizeChartSeries = seriesList.ToArray();
        OnPropertyChanged(nameof(Pass1WriteBrush));
        OnPropertyChanged(nameof(Pass1ReadBrush));
        OnPropertyChanged(nameof(Pass2WriteBrush));
        OnPropertyChanged(nameof(Pass2ReadBrush));
        OnPropertyChanged(nameof(Pass1WriteWidth));
        OnPropertyChanged(nameof(Pass1ReadWidth));
        OnPropertyChanged(nameof(Pass2WriteWidth));
        OnPropertyChanged(nameof(Pass2ReadWidth));
    }

    private async Task ReloadChartAppearanceAsync()
    {
        _chartAppearance = ChartAppearanceSettings.Normalize(_appearanceSettings == null
            ? null : await _appearanceSettings.GetChartAppearanceAsync());
        RebuildSanitizeChart();
        SetCurrentPhaseStyle(_chartAppearance.ActiveWrite, _currentPhasePoints);
        RefreshSeekChart();
    }

    // ──────────────────────────────────────────────
    //  Phase orchestration
    // ──────────────────────────────────────────────

    private async Task RunAllPhasesAsync(CancellationToken ct)
    {
        // Phase 0: Preparation
        await RunPhaseAsync(0, "Příprava", async () =>
        {
            ct.ThrowIfCancellationRequested();
            SetPhaseLocalized(0, TestPhaseStatus.Running, "DestructiveTest.Phase.ReadingSmart");

            // Capture baseline SMART if not already done (only if drive supports SMART)
            if (_smartBaseline == null && SelectedDrive!.SupportsSmart)
            {
                try
                {
                    _smartBaseline = await _smartaProvider.GetSmartaDataAsync(SelectedDrive.Path, ct);
                }
                catch { /* SMART unavailable — already handled */ }
            }

            SmartBaselineSummary = _smartBaseline != null
                ? FormatSmartSummary(_smartBaseline, "Výchozí před testem")
                : "SMART nedostupný";

            // Capture initial temperature
            var temp = _smartBaseline?.Temperature ?? await ReadTemperatureAsync(ct);
            UpdateTemperature(temp);

            // Start live temperature monitoring (non-blocking SMART polling)
            _temperatureMonitor.Start(
                SelectedDrive!.Path,
                SelectedDrive.SupportsSmart,
                _smartBaseline?.DeviceType,
                ResolveSmartTemperatureThreshold(_smartBaseline));

            // Validate disk is not SSD (seek tests are for HDDs)
            if (_smartBaseline?.DeviceType?.Contains("nvme", StringComparison.OrdinalIgnoreCase) == true ||
                _smartBaseline?.DeviceType?.Contains("ssd", StringComparison.OrdinalIgnoreCase) == true)
            {
                var cont = await _dialogService.ShowConfirmationAsync(
                    L.Get("DestructiveTest.SsdDetected"),
                    "Disk byl detekován jako SSD. Seek testy na SSD nemají diagnostickou hodnotu " +
                    "(absence mechanických hlav).\n\nChcete přesto pokračovat?");
                if (!cont) throw new OperationCanceledException();
            }

            SetPhaseLocalized(0, TestPhaseStatus.Completed, "DestructiveTest.Status.Ready");
        }, ct);

        // Phase 1: First sanitization
        await RunPhaseAsync(1, "1. Sanitizace", async () =>
        {
            ct.ThrowIfCancellationRequested();
            SetPhaseLocalized(1, TestPhaseStatus.Running, "DestructiveTest.Detail.WriteVerify");

            IsSanitizePass2 = false;
            SanitizeChartTitle = L.Get("DestructiveTest.SanitizeChart1");
            _sanitizePass1WritePoints.Clear();
            _sanitizePass1ReadPoints.Clear();
            _sanitizePass2WritePoints.Clear();
            _sanitizePass2ReadPoints.Clear();

            // Initialize adaptive sampler for pass 1
            _samplerPass1 = new AdaptiveSpeedSampler();
            _samplerPass1.Initialize(SelectedDrive!.TotalSize);

            var sanitize1DrivePath = SelectedDrive!.Path;
            await VerifyConfirmedTargetAsync(sanitize1DrivePath, ct);
            var sanitize1DriveSize = _confirmedTarget!.Capacity;
            var counters = ResetSanitizationCounters(sanitize1DriveSize);
            SetActiveSanitizePhase(1, true);
            _sanitize1Result = await Task.Run(() => _sanitizationService.SanitizeDiskAsync(
                sanitize1DrivePath,
                sanitize1DriveSize,
                createPartition: false,
                format: false,
                volumeLabel: "",
                new CallbackProgress<SanitizationProgress>(p =>
                {
                    if (p.RecoveryState != SanitizationRecoveryState.None)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_disposed || !IsTesting || !ReferenceEquals(_sanitizeCounters, counters)) return;
                            ApplyRecoveryProgress(1, p.RecoveryState, ct);
                        });
                        return; // Control states are not measured samples or checkpoints.
                    }
                    if (ct.IsCancellationRequested) return;
                    TryRecoveryUpdate(j => j.Checkpoint(
                        p.IsReadVerifyPhase ? "Sanitize1_ReadVerify" : "Sanitize1_Write",
                        p.BytesProcessed, p.TotalBytes, p.ProgressPercent, p.Errors));
                    // Feed adaptive sampler
                    _samplerPass1?.AddSample(p.CurrentSpeedMBps, (long)(SelectedDrive!.TotalSize * p.ProgressPercent / 100.0), DateTime.UtcNow);

                    // Throttle UI updates to max every 100ms
                    var now = DateTime.UtcNow;
                    if ((now - _lastUiUpdate).TotalMilliseconds < UiUpdateThrottleMs && p.ProgressPercent < 100)
                        return;

                    _lastUiUpdate = now;

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_disposed || !IsTesting || ct.IsCancellationRequested || !ReferenceEquals(_sanitizeCounters, counters)) return;
                        ResumeRecoveryDisplay(p);
                        CurrentPhaseProgress = p.ProgressPercent;
                        Phases[1].ProgressPercent = p.ProgressPercent;
                        SetLivePhaseDetail(1, () => FormatSanitizationProgressDetail(p));
                        UpdateTemperature(_temperatureMonitor.CurrentTemperature ?? _smartBaseline?.Temperature ?? 30);
                        UpdateOverallProgress();

                        if (p.IsWritePhase || p.IsReadVerifyPhase)
                            SetActiveSanitizePhase(1, p.IsWritePhase && !p.IsReadVerifyPhase);
                        // Feed into sanitization chart (pass 1)
                        if (p.IsReadVerifyPhase)
                            _sanitizePass1ReadPoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));
                        else
                            _sanitizePass1WritePoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));

                        // Also feed the current phase chart (backward compat)
                        if (p.IsReadVerifyPhase)
                            _readPhasePoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));
                        else
                            _currentPhasePoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));

                        // Update each counter from actual bytes, only for its own I/O phase.
                        if (counters.Observe(p))
                        {
                            UpdateSanitizationCounters(counters);
                            SanitizeProgressPercent = p.ProgressPercent;
                        }
                    });
                }),
                ct, ConfirmedSanitizationTarget()), ct);

            SetActiveSanitizePhase(0, false);
            counters.ObserveResult(_sanitize1Result);
            UpdateSanitizationCounters(counters);
            ct.ThrowIfCancellationRequested();
            if (!_sanitize1Result.Success)
                throw new IOException(_sanitize1Result.ErrorMessage ?? "Sanitization did not complete.");

            // Capture SMART after first sanitization
            _smartAfterSanitize1 = await CaptureSmartAsync(ct);

            // Finalize adaptive sampler for pass 1
            _samplerPass1?.FinalizePhase();

            SetPhaseLocalized(1, TestPhaseStatus.Completed, "DestructiveTest.Detail.SanitizeResult",
                _sanitize1Result.WriteSpeedMBps, _sanitize1Result.ReadSpeedMBps, _sanitize1Result.ErrorsDetected);
        }, ct);

        // Cooldown 1
        await CooldownAsync(TimeSpan.FromMinutes(1), ct);

        // Phase 2: Seek FullStroke
        await RunSeekPhaseAsync(2, L.Get("SeekTest.FullStroke"), SeekTestType.FullStroke, ct);

        // Cooldown 2
        await CooldownAsync(TimeSpan.FromMinutes(1), ct);

        // Phase 3: Seek Random
        await RunSeekPhaseAsync(3, L.Get("SeekTest.Random"), SeekTestType.Random, ct);

        // Cooldown 3
        await CooldownAsync(TimeSpan.FromMinutes(1), ct);

        // Phase 4: Seek Skip
        await RunSeekPhaseAsync(4, L.Get("SeekTest.Skip"), SeekTestType.Skip, ct);

        // Cooldown 4
        await CooldownAsync(TimeSpan.FromMinutes(1), ct);

        // Phase 5: Second sanitization
        await RunPhaseAsync(5, "2. Sanitizace", async () =>
        {
            ct.ThrowIfCancellationRequested();
            SetPhaseLocalized(5, TestPhaseStatus.Running, "DestructiveTest.Detail.WriteVerifyFinal");

            IsSanitizePass2 = true;
            SanitizeChartTitle = L.Get("DestructiveTest.SanitizeChart2");

            // Initialize adaptive sampler for pass 2
            _samplerPass2 = new AdaptiveSpeedSampler();
            _samplerPass2.Initialize(SelectedDrive!.TotalSize);

            var sanitize2DrivePath = SelectedDrive!.Path;
            await VerifyConfirmedTargetAsync(sanitize2DrivePath, ct);
            var sanitize2DriveSize = _confirmedTarget!.Capacity;
            var counters = ResetSanitizationCounters(sanitize2DriveSize);
            SetActiveSanitizePhase(2, true);
            _sanitize2Result = await Task.Run(() => _sanitizationService.SanitizeDiskAsync(
                sanitize2DrivePath,
                sanitize2DriveSize,
                createPartition: false,
                format: false,
                volumeLabel: "",
                new CallbackProgress<SanitizationProgress>(p =>
                {
                    if (p.RecoveryState != SanitizationRecoveryState.None)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_disposed || !IsTesting || !ReferenceEquals(_sanitizeCounters, counters)) return;
                            ApplyRecoveryProgress(5, p.RecoveryState, ct);
                        });
                        return; // Control states are not measured samples or checkpoints.
                    }
                    if (ct.IsCancellationRequested) return;
                    TryRecoveryUpdate(j => j.Checkpoint(
                        p.IsReadVerifyPhase ? "Sanitize2_ReadVerify" : "Sanitize2_Write",
                        p.BytesProcessed, p.TotalBytes, p.ProgressPercent, p.Errors));
                    // Feed adaptive sampler
                    _samplerPass2?.AddSample(p.CurrentSpeedMBps, (long)(SelectedDrive!.TotalSize * p.ProgressPercent / 100.0), DateTime.UtcNow);

                    // Throttle UI updates to max every 100ms
                    var now = DateTime.UtcNow;
                    if ((now - _lastUiUpdate).TotalMilliseconds < UiUpdateThrottleMs && p.ProgressPercent < 100)
                        return;

                    _lastUiUpdate = now;

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_disposed || !IsTesting || ct.IsCancellationRequested || !ReferenceEquals(_sanitizeCounters, counters)) return;
                        ResumeRecoveryDisplay(p);
                        CurrentPhaseProgress = p.ProgressPercent;
                        Phases[5].ProgressPercent = p.ProgressPercent;
                        SetLivePhaseDetail(5, () => FormatSanitizationProgressDetail(p));
                        UpdateOverallProgress();

                        if (p.IsWritePhase || p.IsReadVerifyPhase)
                            SetActiveSanitizePhase(2, p.IsWritePhase && !p.IsReadVerifyPhase);
                        // Feed into sanitization chart (pass 2)
                        if (p.IsReadVerifyPhase)
                            _sanitizePass2ReadPoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));
                        else
                            _sanitizePass2WritePoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));

                        // Also feed the current phase chart (backward compat)
                        if (p.IsReadVerifyPhase)
                            _readPhasePoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));
                        else
                            _currentPhasePoints.Add(new ObservablePoint(p.ProgressPercent, p.CurrentSpeedMBps));

                        // Update each counter from actual bytes, only for its own I/O phase.
                        if (counters.Observe(p))
                        {
                            UpdateSanitizationCounters(counters);
                            SanitizeProgressPercent = p.ProgressPercent;
                        }
                    });
                }),
                ct, ConfirmedSanitizationTarget()), ct);

            SetActiveSanitizePhase(0, false);
            counters.ObserveResult(_sanitize2Result);
            UpdateSanitizationCounters(counters);
            ct.ThrowIfCancellationRequested();
            if (!_sanitize2Result.Success)
                throw new IOException(_sanitize2Result.ErrorMessage ?? "Sanitization did not complete.");

            // Finalize adaptive sampler for pass 2
            _samplerPass2?.FinalizePhase();

            SetPhaseLocalized(5, TestPhaseStatus.Completed, "DestructiveTest.Detail.SanitizeResult",
                _sanitize2Result.WriteSpeedMBps, _sanitize2Result.ReadSpeedMBps, _sanitize2Result.ErrorsDetected);
        }, ct);

        // An email may only be sent after certificate persistence.
        bool certificatePersisted = false;
        // Phase 6: Finalization
        await RunPhaseAsync(6, "Finalizace", async () =>
        {
            ct.ThrowIfCancellationRequested();
            SetPhaseLocalized(6, TestPhaseStatus.Running, "DestructiveTest.Detail.Collecting");

            // Final SMART snapshot
            _smartFinal = await CaptureSmartAsync(ct);

            // Build SMART delta
            SmartDeltaSummary = BuildSmartDeltaSummary();

            // Build results
            BuildResultsSummary();

            // Generate certificate
            await BuildCertificateAsync();

            // Freeze actual result data before any database operation.
            var session = BuildTestSession();
            _pendingSessionJson = JsonSerializer.Serialize(session);
            try
            {
                _recoveryJournal?.FinishAbsoluteDestructive(session);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or JsonException)
            {
                _recoveryWarning = "Recovery checkpoint: " + ex.Message;
            }

            // Persist the authoritative measurement before optional artifacts.
            certificatePersisted = await SaveTestSessionAsync();

            SetPhase(6, TestPhaseStatus.Completed, certificatePersisted
                ? "Hotovo — certifikát uložen"
                : _saveFailure ?? L.Get("Notification.CertificateNotSaved"));
            IsCompleted = true;
            HasResults = true;
            IsCertificateReady = Certificate != null;
            StatusMessage = certificatePersisted
                ? L.Get("DestructiveTest.Completed")
                : _saveFailure ?? L.Get("Notification.CertificateNotSaved");
            if (_recoveryWarning != null)
                StatusMessage += Environment.NewLine + _recoveryWarning;
            if (!certificatePersisted)
                await _dialogService.ShowWarningAsync(L.Get("Common.Error"), StatusMessage);
        }, ct);

        // Phase 7: optional preparation, ONLY after test results and certificate
        // have been persisted. Never silently recreate partitions after a test.
        await RunPhaseAsync(7, "Příprava disku", async () =>
        {
            if (!certificatePersisted || SelectedDrive == null)
            {
                SetPhaseLocalized(7, TestPhaseStatus.Skipped, "DestructiveTest.Detail.CertRequired");
                return;
            }

            try
            {
                var prepared = await PostTestPartitionPreparation.OfferAsync(
                    _dialogService, _sanitizationService,
                    SelectedDrive.Path, SelectedDrive.Name, ct,
                    VerifyConfirmedTargetAsync, ConfirmedSanitizationTarget());

                if (prepared == null)
                {
                    SetPhaseLocalized(7, TestPhaseStatus.Skipped, "DestructiveTest.Detail.PartitionSkipped");
                }
                else if (prepared.Success)
                {
                    SetPhase(7, TestPhaseStatus.Completed,
                        $"Vytvořen oddíl GPT / {prepared.FileSystem}, název SCCM.");
                }
                else
                {
                    SetPhase(7, TestPhaseStatus.Failed,
                        prepared.ErrorMessage ?? "Vytvoření oddílu selhalo.");
                    await _dialogService.ShowWarningAsync("Příprava disku",
                        prepared.ErrorMessage ?? "Nepodařilo se vytvořit souborový systém.");
                }
            }
            catch (OperationCanceledException)
            {
                SetPhaseLocalized(7, TestPhaseStatus.Skipped, "DestructiveTest.Detail.PartitionCancelled");
            }
            catch (Exception ex)
            {
                // Certificate is durable; optional formatting must not invalidate it.
                SetPhase(7, TestPhaseStatus.Failed, ex.Message);
                await _dialogService.ShowWarningAsync("Příprava disku", ex.Message);
            }
        }, ct);

        if (certificatePersisted && Certificate != null)
        {
            try
            {
                await _notificationService.SendStoredCertificateIfConfiguredAsync(Certificate, ct);
            }
            catch (OperationCanceledException)
            {
                SetLocalizedStatus("Notification.CertificateSendCancelled");
            }
            catch (Exception ex)
            {
                // Failed email does not invalidate completed destructive tests.
                StatusMessage = L.Get("SurfaceTest.Status.EmailDeliveryFailed") + ": " + ex.Message;
            }
        }
    }

    // ──────────────────────────────────────────────
    //  Phase helpers
    // ──────────────────────────────────────────────

    private int _displayPhaseIndex = -1;
    private string? _statusKey;
    private object[] _statusArgs = Array.Empty<object>();
    private static readonly string[] PhaseKeys =
    {
        "DestructiveTest.Phase.Prep", "DestructiveTest.Phase.Sanitize1",
        "DestructiveTest.Phase.SeekFS", "DestructiveTest.Phase.SeekRND",
        "DestructiveTest.Phase.SeekSKIP", "DestructiveTest.Phase.Sanitize2",
        "DestructiveTest.Phase.Finalize", "DestructiveTest.Phase.Partition"
    };

    private void SetLocalizedStatus(string key, params object[] args)
    {
        StatusMessage = L.Get(key, args);
        _statusKey = key;
        _statusArgs = args;
    }

    partial void OnStatusMessageChanged(string value) => _statusKey = null;

    protected override void OnLocaleChanged()
    {
        base.OnLocaleChanged();
        if (_disposed) return;
        foreach (var phase in Phases)
            phase.Name = L.Get(PhaseKeys[phase.PhaseIndex]);
        foreach (var profile in ManualProfiles)
        {
            var key = "DestructiveTest.Profile." + profile.Profile;
            profile.Name = L.Get(key);
            profile.Description = L.Get(key + "Desc");
        }
        if (_displayPhaseIndex >= 0)
            CurrentPhaseName = L.Get(PhaseKeys[_displayPhaseIndex]);
        if (_statusKey is { } keyStatus)
            SetLocalizedStatus(keyStatus, _statusArgs);
        if (_activeRecoveryState != SanitizationRecoveryState.None)
            DiskRecoveryStatus = L.Get("DestructiveTest.Recovery." + _activeRecoveryState);
        SanitizeChartTitle = L.Get(IsSanitizePass2 ? "DestructiveTest.SanitizeChart2" : "DestructiveTest.SanitizeChart1");
        if (_sanitizeCounters is { } counters)
            UpdateSanitizationCounters(counters);
        else
        {
            SanitizeDataWritten = L.Get("DestructiveTest.Sanitize.Written") + ": 0 / 0 GiB";
            SanitizeDataRead = L.Get("DestructiveTest.Sanitize.Read") + ": 0 / 0 GiB";
        }
        CurrentPhaseXAxes[0].Name = L.Get("DestructiveTest.Chart.Sample");
        SanitizeChartXAxes[0].Name = L.Get("DestructiveTest.Chart.Progress");
        SeekChartXAxes[0].Name = L.Get("DestructiveTest.Chart.SeekNumber");
        SeekChartYAxes[0].Name = L.Get("DestructiveTest.Chart.LatencyMs");
        SeekChartTitle = L.Get(SelectedSeekChartIndex switch
        {
            1 => "SeekTest.Random", 2 => "SeekTest.Skip", _ => "SeekTest.FullStroke"
        });
        foreach (var series in SeekChartSeries.OfType<LineSeries<ObservablePoint>>())
            series.Name = L.Get("DestructiveTest.Chart.Latency");
        RebuildSanitizeChart();
        foreach (var entry in _phaseDetailRenderers)
            Phases[entry.Key].Detail = entry.Value();
    }

    private async Task RunPhaseAsync(int index, string name, Func<Task> action, CancellationToken ct)
    {
        _displayPhaseIndex = index;
        CurrentPhaseName = L.Get(PhaseKeys[index]);
        _phaseStartTime = DateTime.UtcNow;
        _currentPhasePoints.Clear();
        _readPhasePoints.Clear();
        SetActiveSanitizePhase(0, false);
        if (index is 2 or 3 or 4) SetCurrentPhaseStyle(_chartAppearance.Seek, _currentPhasePoints);
        TryRecoveryUpdate(j => j.Checkpoint("Phase_" + index + "_" + name, 0, 0, 0));

        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            SetPhaseLocalized(index, TestPhaseStatus.Failed, "DestructiveTest.Detail.Interrupted");
            throw;
        }
        catch (Exception ex)
        {
            SetPhase(index, TestPhaseStatus.Failed, ex.Message);
            throw;
        }

        TryRecoveryUpdate(j => j.Checkpoint("Phase_" + index + "_Finished", 1, 1, 100));
        UpdateOverallProgress();
    }

    private async Task RunSeekPhaseAsync(int index, string name, SeekTestType seekType, CancellationToken ct)
    {
        await RunPhaseAsync(index, name, async () =>
        {
            ct.ThrowIfCancellationRequested();

            // Capture pre-seek SMART
            var preSmart = await CaptureSmartAsync(ct);
            StorePreSeekSmart(seekType, preSmart);

            SetPhase(index, TestPhaseStatus.Running, () => L.Get("DestructiveTest.Detail.StartSeek", L.Get(PhaseKeys[index])));

            var seekCount = GetSeekCount();
            var request = new SeekTestRequest
            {
                Drive = SelectedDrive!,
                TestType = seekType,
                SeekCount = seekCount,
                SkipSegments = 1000,
                BlockSizeBytes = 4096,
                TimeoutSeconds = 30
            };

            SeekTestResult? result = null;
            var progressSamples = new List<double>();

            // Determine which seek chart collection to populate
            var targetPoints = seekType switch
            {
                SeekTestType.FullStroke => _seekFullStrokePoints,
                SeekTestType.Random => _seekRandomPoints,
                SeekTestType.Skip => _seekSkipPoints,
                _ => _seekFullStrokePoints
            };
            targetPoints.Clear();

            result = await _seekTestService.RunAsync(
                request,
                progress =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_disposed) return;
                        CurrentPhaseProgress = progress.PercentComplete;
                        Phases[index].ProgressPercent = progress.PercentComplete;
                        SetLivePhaseDetail(index, () => L.Get("DestructiveTest.Detail.Seeks", progress.SeeksCompleted, progress.TotalSeeks));

                        if (progress.LatestSample != null && !progress.LatestSample.HasError)
                        {
                            _currentPhasePoints.Add(new ObservablePoint(
                                progress.SeeksCompleted,
                                progress.LatestSample.LatencyMs));
                            progressSamples.Add(progress.LatestSample.LatencyMs);

                            // Also populate the persistent seek chart
                            targetPoints.Add(new ObservablePoint(
                                progress.SeeksCompleted,
                                progress.LatestSample.LatencyMs));
                        }

                        UpdateOverallProgress();
                    });
                },
                ct);

            // Store result
            StoreSeekResult(seekType, result);

            // Capture post-seek SMART
            var postSmart = await CaptureSmartAsync(ct);
            StorePostSeekSmart(seekType, postSmart);

            // Update temperature
            var temp = postSmart?.Temperature ?? _smartBaseline?.Temperature ?? 30;
            UpdateTemperature(temp);

            var avgLatency = result.Samples.Count > 0
                ? result.Samples.Average(s => s.LatencyMs)
                : 0;

            SetPhaseLocalized(index, TestPhaseStatus.Completed, "DestructiveTest.Detail.SeekResult", avgLatency, result.P95LatencyMs, result.SeekCount);

            // Mark seek charts as available and force chart refresh.
            // LiveCharts2 SkiaSharp needs series reassignment to detect ObservableCollection changes.
            HasSeekCharts = true;
            RefreshSeekChart();
        }, ct);
    }

    private async Task CooldownAsync(TimeSpan duration, CancellationToken ct)
    {
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(500, ct);
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                var remaining = end - DateTime.UtcNow;
                SetLocalizedStatus("DestructiveTest.Status.TempStabilizing", remaining.TotalSeconds.ToString("F0"));
            });
        }
    }

    private readonly Dictionary<int, Func<string>> _phaseDetailRenderers = new();

    private void SetLivePhaseDetail(int index, Func<string> render)
    {
        _phaseDetailRenderers[index] = render;
        Phases[index].Detail = render();
    }

    private void SetPhaseLocalized(int index, TestPhaseStatus status, string key, params object[] args)
        => SetPhase(index, status, () => L.Get(key, args));

    private void SetPhase(int index, TestPhaseStatus status, string detail)
        => SetPhase(index, status, () => detail);

    private void SetPhase(int index, TestPhaseStatus status, Func<string> render)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            Phases[index].Status = status;
            SetLivePhaseDetail(index, render);
            if (status == TestPhaseStatus.Completed)
                Phases[index].ProgressPercent = 100;
        });
    }

    private void UpdateOverallProgress()
    {
        // 7 phases, each contributes ~14.3%
        var completed = Phases.Count(p => p.Status == TestPhaseStatus.Completed);
        var running = Phases.FirstOrDefault(p => p.Status == TestPhaseStatus.Running);
        var runningContribution = running != null ? running.ProgressPercent / 100.0 * (1.0 / Phases.Count) : 0;
        OverallProgress = (completed / (double)Phases.Count + runningContribution) * 100;

        var elapsed = DateTime.UtcNow - _testStartTime;
        ElapsedTime = $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";

        if (OverallProgress > 0 && OverallProgress < 100)
        {
            var totalEstimated = elapsed.TotalSeconds / (OverallProgress / 100.0);
            var remaining = totalEstimated - elapsed.TotalSeconds;
            if (remaining > 0)
                EstimatedRemaining = $"{(int)remaining / 3600:D2}:{(int)(remaining % 3600) / 60:D2}:{(int)remaining % 60:D2}";
        }
        else if (OverallProgress >= 100)
        {
            EstimatedRemaining = "00:00:00";
        }
    }

    // ──────────────────────────────────────────────
    //  SMART helpers
    // ──────────────────────────────────────────────

    private DiskChecker.Core.Models.SanitizationTargetIdentity? ConfirmedSanitizationTarget() =>
        _confirmedTarget is { } target
            ? new DiskChecker.Core.Models.SanitizationTargetIdentity(
                target.Path, target.Capacity, target.Serial, target.SerialFromSmart)
            : null;

    private async Task<SmartaData?> CaptureSmartAsync(CancellationToken ct)
    {
        // Skip SMART query if the drive doesn't support SMART
        if (SelectedDrive == null || !SelectedDrive.SupportsSmart)
            return null;

        try
        {
            return await _smartaProvider.GetSmartaDataAsync(SelectedDrive.Path, ct);
        }
        catch
        {
            return null;
        }
    }

    private async Task<int> ReadTemperatureAsync(CancellationToken ct)
    {
        // Skip SMART query if the drive doesn't support SMART
        if (SelectedDrive == null || !SelectedDrive.SupportsSmart)
            return 30;

        try
        {
            var smarta = await _smartaProvider.GetSmartaDataAsync(SelectedDrive.Path, ct);
            return smarta?.Temperature ?? 30;
        }
        catch
        {
            return 30;
        }
    }

    private static int? ResolveSmartTemperatureThreshold(SmartaData? smart)
    {
        if (smart == null) return null;
        // Prefer the temperature attribute threshold (ID 194 or 190) when present.
        foreach (var attr in smart.Attributes)
        {
            if ((attr.Id == 194 || attr.Id == 190) && attr.Threshold > 0)
                return attr.Threshold;
        }
        return null;
    }

    private void UpdateTemperature(int temp)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            CurrentTemperature = temp;
            if (temp < MinTemperature) MinTemperature = temp;
            if (temp > MaxTemperature) MaxTemperature = temp;
        });
    }

    private void OnMonitorTemperatureChanged(object? sender, int temperature)
    {
        UpdateTemperature(temperature);
    }

    private void OnMonitorThresholdExceeded(object? sender, int threshold)
    {
        // Fire-and-forget: show a warning and offer to stop the test.
        _ = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_disposed) return;
            var stop = await _dialogService.ShowConfirmationAsync(
                L.Get("DestructiveTest.TempWarningTitle"),
                string.Format(L.Get("DestructiveTest.TempWarningMessage"), CurrentTemperature, threshold));
            if (stop)
            {
                _testCancellation?.Cancel();
            }
        });
    }

    private void StorePreSeekSmart(SeekTestType type, SmartaData? smart)
    {
        switch (type)
        {
            case SeekTestType.FullStroke: _smartPreSeekFs = smart; break;
            case SeekTestType.Random: _smartPreSeekRandom = smart; break;
            case SeekTestType.Skip: _smartPreSeekSkip = smart; break;
        }
    }

    private void StorePostSeekSmart(SeekTestType type, SmartaData? smart)
    {
        switch (type)
        {
            case SeekTestType.FullStroke: _smartPostSeekFs = smart; break;
            case SeekTestType.Random: _smartPostSeekRandom = smart; break;
            case SeekTestType.Skip: _smartPostSeekSkip = smart; break;
        }
    }

    private async Task PersistSeekSamplesAsync(int sessionId)
    {
        if (_seekFullStrokeResult?.Samples.Count > 0)
            await _diskCardRepository.CreateSeekSamplesAsync(sessionId, SeekTestType.FullStroke, _seekFullStrokeResult.Samples);
        if (_seekRandomResult?.Samples.Count > 0)
            await _diskCardRepository.CreateSeekSamplesAsync(sessionId, SeekTestType.Random, _seekRandomResult.Samples);
        if (_seekSkipResult?.Samples.Count > 0)
            await _diskCardRepository.CreateSeekSamplesAsync(sessionId, SeekTestType.Skip, _seekSkipResult.Samples);
    }

    private void StoreSeekResult(SeekTestType type, SeekTestResult result)
    {
        switch (type)
        {
            case SeekTestType.FullStroke: _seekFullStrokeResult = result; break;
            case SeekTestType.Random: _seekRandomResult = result; break;
            case SeekTestType.Skip: _seekSkipResult = result; break;
        }
    }

    private int GetSeekCount() => SelectedManualProfile switch
    {
        ManualTestProfile.Conservative => 800,
        ManualTestProfile.Aggressive => 3000,
        _ => 1500
    };

    // ──────────────────────────────────────────────
    //  Results & Certificate
    // ──────────────────────────────────────────────

    private void BuildResultsSummary()
    {
        var sb = new System.Text.StringBuilder();

        // Sanitization comparison
        if (_sanitize1Result != null && _sanitize2Result != null)
        {
            var writeDelta = _sanitize2Result.WriteSpeedMBps - _sanitize1Result.WriteSpeedMBps;
            var readDelta = _sanitize2Result.ReadSpeedMBps - _sanitize1Result.ReadSpeedMBps;
            var writeDeltaPct = _sanitize1Result.WriteSpeedMBps > 0
                ? (writeDelta / _sanitize1Result.WriteSpeedMBps) * 100 : 0;
            var readDeltaPct = _sanitize1Result.ReadSpeedMBps > 0
                ? (readDelta / _sanitize1Result.ReadSpeedMBps) * 100 : 0;

            SanitizeComparisonSummary =
                $"Sanitizace 1: Write {_sanitize1Result.WriteSpeedMBps:F1} / Read {_sanitize1Result.ReadSpeedMBps:F1} MB/s | Chyby: {_sanitize1Result.ErrorsDetected}\n" +
                $"Sanitizace 2: Write {_sanitize2Result.WriteSpeedMBps:F1} / Read {_sanitize2Result.ReadSpeedMBps:F1} MB/s | Chyby: {_sanitize2Result.ErrorsDetected}\n" +
                $"Δ Write: {writeDelta:+0.0;-0.0} MB/s ({writeDeltaPct:+0.0;-0.0}%) | Δ Read: {readDelta:+0.0;-0.0} MB/s ({readDeltaPct:+0.0;-0.0}%)";
        }

        // Seek results
        var fsAvg = _seekFullStrokeResult?.AverageLatencyMs ?? 0;
        var rndAvg = _seekRandomResult?.AverageLatencyMs ?? 0;
        var skipAvg = _seekSkipResult?.AverageLatencyMs ?? 0;

        SeekResultsSummary =
            $"Full Stroke: avg {fsAvg:F2} ms, P95 {_seekFullStrokeResult?.P95LatencyMs ?? 0:F2} ms\n" +
            $"Náhodný:    avg {rndAvg:F2} ms, P95 {_seekRandomResult?.P95LatencyMs ?? 0:F2} ms\n" +
            $"Skip:       avg {skipAvg:F2} ms, P95 {_seekSkipResult?.P95LatencyMs ?? 0:F2} ms";

        // Overall
        sb.AppendLine("=== ABSOLUTNÍ DESTRUKTIVNÍ TEST — VÝSLEDKY ===");
        sb.AppendLine();
        sb.AppendLine(SanitizeComparisonSummary);
        sb.AppendLine();
        sb.AppendLine(SeekResultsSummary);
        sb.AppendLine();
        sb.AppendLine($"Teplota: {MinTemperature}–{MaxTemperature}°C");
        sb.AppendLine($"SMART delta: {SmartDeltaSummary}");
        sb.AppendLine($"Celková doba: {ElapsedTime}");

        ResultsSummary = sb.ToString();

        // ── Build post-test statistics (compact, for the stats panel) ──
        var statsSb = new System.Text.StringBuilder();
        statsSb.AppendLine("═══ STATISTIKA ═══");
        statsSb.AppendLine();

        // Sanitization averages
        if (_sanitize1Result != null)
        {
            statsSb.AppendLine($"🧹 Sanitizace 1:");
            statsSb.AppendLine($"   Zápis:  {_sanitize1Result.WriteSpeedMBps:F1} MB/s");
            statsSb.AppendLine($"   Čtení:  {_sanitize1Result.ReadSpeedMBps:F1} MB/s");
            statsSb.AppendLine($"   Chyby:  {_sanitize1Result.ErrorsDetected}");
        }
        if (_sanitize2Result != null)
        {
            statsSb.AppendLine($"🧹 Sanitizace 2:");
            statsSb.AppendLine($"   Zápis:  {_sanitize2Result.WriteSpeedMBps:F1} MB/s");
            statsSb.AppendLine($"   Čtení:  {_sanitize2Result.ReadSpeedMBps:F1} MB/s");
            statsSb.AppendLine($"   Chyby:  {_sanitize2Result.ErrorsDetected}");
        }

        // Seek averages
        statsSb.AppendLine();
        statsSb.AppendLine($"🎯 Seek testy:");
        statsSb.AppendLine($"   Full Stroke: avg {fsAvg:F2} ms, P95 {_seekFullStrokeResult?.P95LatencyMs ?? 0:F2} ms, P99 {_seekFullStrokeResult?.P99LatencyMs ?? 0:F2} ms");
        statsSb.AppendLine($"   Náhodný:    avg {rndAvg:F2} ms, P95 {_seekRandomResult?.P95LatencyMs ?? 0:F2} ms, P99 {_seekRandomResult?.P99LatencyMs ?? 0:F2} ms");
        statsSb.AppendLine($"   Skip:       avg {skipAvg:F2} ms, P95 {_seekSkipResult?.P95LatencyMs ?? 0:F2} ms, P99 {_seekSkipResult?.P99LatencyMs ?? 0:F2} ms");

        // Temperature
        statsSb.AppendLine();
        statsSb.AppendLine($"🌡 Teplota: {MinTemperature}–{MaxTemperature}°C (průměr {(MinTemperature + MaxTemperature) / 2:F0}°C)");

        // Disk disappearances
        if (DiskDisappearanceCount > 0)
        {
            statsSb.AppendLine();
            statsSb.AppendLine($"⚠️ Disk zmizel {DiskDisappearanceCount}x během testu");
        }

        PostTestStatistics = statsSb.ToString();

        // ── Build SMART change details ──
        SmartChangeDetails = BuildSmartChangeDetails();
    }

    private string BuildSmartChangeDetails()
    {
        if (_smartBaseline == null) return "SMART nedostupný – změny nelze sledovat.";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("═══ SMART ZMĚNY ═══");
        sb.AppendLine();

        // Temperature change
        var baselineTemp = _smartBaseline.Temperature;
        var finalTemp = _smartFinal?.Temperature ?? baselineTemp;
        var tempDelta = finalTemp - baselineTemp;
        sb.AppendLine($"🌡 Teplota: {baselineTemp}°C → {finalTemp}°C (Δ {tempDelta:+0;-0}°C)");

        // Reallocated sectors
        var baselineRealloc = _smartBaseline.ReallocatedSectorCount ?? 0;
        var finalRealloc = _smartFinal?.ReallocatedSectorCount ?? baselineRealloc;
        if (finalRealloc != baselineRealloc)
            sb.AppendLine($"⚠️ Reallocated sectors: {baselineRealloc} → {finalRealloc} (Δ {finalRealloc - baselineRealloc:+0;-0})");

        // Pending sectors
        var baselinePending = _smartBaseline.PendingSectorCount ?? 0;
        var finalPending = _smartFinal?.PendingSectorCount ?? baselinePending;
        if (finalPending != baselinePending)
            sb.AppendLine($"⚠️ Pending sectors: {baselinePending} → {finalPending} (Δ {finalPending - baselinePending:+0;-0})");

        // Uncorrectable sectors
        var baselineUncorr = _smartBaseline.UncorrectableErrorCount ?? 0;
        var finalUncorr = _smartFinal?.UncorrectableErrorCount ?? baselineUncorr;
        if (finalUncorr != baselineUncorr)
            sb.AppendLine($"⚠️ Uncorrectable: {baselineUncorr} → {finalUncorr} (Δ {finalUncorr - baselineUncorr:+0;-0})");

        // Power-on hours
        var baselineHours = _smartBaseline.PowerOnHours ?? 0;
        var finalHours = _smartFinal?.PowerOnHours ?? baselineHours;
        sb.AppendLine($"⏱ Power-on hours: {baselineHours} → {finalHours} (Δ {finalHours - baselineHours:+0;-0}h)");

        // Wear leveling (SSD)
        var baselineWear = _smartBaseline.WearLevelingCount ?? 0;
        var finalWear = _smartFinal?.WearLevelingCount ?? baselineWear;
        if (finalWear != baselineWear)
            sb.AppendLine($"🔋 Wear leveling: {baselineWear} → {finalWear} (Δ {finalWear - baselineWear:+0;-0})");

        if (sb.Length <= "═══ SMART ZMĚNY ═══\n\n🌡 Teplota:".Length + 20)
        {
            sb.AppendLine("✅ Žádné významné SMART změny detekovány.");
        }

        return sb.ToString();
    }

    private string BuildSmartDeltaSummary()
    {
        if (_smartBaseline == null && _smartFinal == null)
            return "SMART nedostupný — nelze porovnat";

        var before = _smartBaseline;
        var after = _smartFinal;

        var parts = new List<string>();

        if (before?.ReallocatedSectorCount != null || after?.ReallocatedSectorCount != null)
        {
            var b = before?.ReallocatedSectorCount ?? 0;
            var a = after?.ReallocatedSectorCount ?? 0;
            parts.Add($"Reallocated: {b}→{a} ({(a - b):+0;-0})");
        }

        if (before?.PendingSectorCount != null || after?.PendingSectorCount != null)
        {
            var b = before?.PendingSectorCount ?? 0;
            var a = after?.PendingSectorCount ?? 0;
            parts.Add($"Pending: {b}→{a} ({(a - b):+0;-0})");
        }

        if (before?.PowerOnHours != null || after?.PowerOnHours != null)
        {
            var b = before?.PowerOnHours ?? 0;
            var a = after?.PowerOnHours ?? 0;
            parts.Add($"POH: {b}→{a} (+{a - b}h)");
        }

        if (before?.Temperature != null || after?.Temperature != null)
        {
            var b = before?.Temperature ?? 0;
            var a = after?.Temperature ?? 0;
            parts.Add($"Teplota: {b}→{a}°C ({(a - b):+0;-0}°C)");
        }

        return parts.Count > 0 ? string.Join(" | ", parts) : "Beze změn";
    }

    private async Task BuildCertificateAsync()
    {
        IsGeneratingCertificate = true;
        CertificateProgressText = "Připravuji data certifikátu...";

        // No database access until the terminal measurement is frozen.
        // Foreign keys are assigned only after the actual session commit.
        var drive = _resultDrive ?? throw new InvalidOperationException("Missing result disk identity.");
        var capturedDriveName = drive.Name;
        var capturedInterface = drive.Interface;
        var capturedSerial = _smartBaseline?.SerialNumber ?? drive.SerialNumber ?? "-";
        var capturedCapacity = FormatBytes(drive.TotalSize);
        var capturedDiskType = _smartBaseline?.DeviceType ?? "HDD";
        var capturedTestDuration = DateTime.UtcNow - _testStartTime;
        var capturedSmartFinal = _smartFinal;
        var capturedSmartBaseline = _smartBaseline;
        var capturedSanitize1Result = _sanitize1Result;
        var capturedSanitize2Result = _sanitize2Result;
        var capturedSeekFullStrokeResult = _seekFullStrokeResult;
        var capturedSeekRandomResult = _seekRandomResult;
        var capturedSeekSkipResult = _seekSkipResult;
        var capturedMinTemperature = MinTemperature;
        var capturedMaxTemperature = MaxTemperature;
        var capturedSmartDeltaSummary = SmartDeltaSummary;

        // Capture chart data for background processing
        var capturedSanitizePass1Write = _sanitizePass1WritePoints.ToList();
        var capturedSanitizePass1Read = _sanitizePass1ReadPoints.ToList();
        var capturedSanitizePass2Write = _sanitizePass2WritePoints.ToList();
        var capturedSanitizePass2Read = _sanitizePass2ReadPoints.ToList();

        CertificateProgressText = "Počítám metriky a známky...";

        // Run heavy computations on background thread to keep UI responsive
        var cert = await Task.Run(() =>
        {
            var c = new DiskCertificate
            {
                CertificateNumber = $"DEST-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..24],
                GeneratedAt = DateTime.UtcNow,
                GeneratedBy = Environment.UserName,
                DiskModel = capturedDriveName,
                SerialNumber = capturedSerial,
                Capacity = capturedCapacity,
                DiskType = capturedDiskType,
                Interface = capturedInterface,
                TestType = "Absolutní destruktivní test",
                TestDuration = capturedTestDuration,
                Grade = CalculateGrade(),
                Score = CalculateScore(),
                HealthStatus = DetermineHealthStatus(),
                Status = CertificateStatus.Active,
                Recommended = DetermineRecommended(),
                RecommendationNotes = BuildRecommendationNotes(),
                Notes = BuildCertificateNotes(),
                SmartPassed = capturedSmartFinal?.IsHealthy == true && capturedSmartFinal.IsFailing == false,
                PowerOnHours = capturedSmartFinal?.PowerOnHours ?? capturedSmartBaseline?.PowerOnHours ?? 0,
                PowerCycles = capturedSmartFinal?.PowerCycleCount ?? capturedSmartBaseline?.PowerCycleCount ?? 0,
                ReallocatedSectors = capturedSmartFinal?.ReallocatedSectorCount ?? capturedSmartBaseline?.ReallocatedSectorCount ?? 0,
                PendingSectors = capturedSmartFinal?.PendingSectorCount ?? capturedSmartBaseline?.PendingSectorCount ?? 0,
                SanitizationPerformed = true,
                SanitizationMethod = "Zero-fill + verify (2×)",
                DataVerified = capturedSanitize1Result?.Success == true && capturedSanitize2Result?.Success == true &&
                    capturedSanitize1Result.ErrorsDetected == 0 && capturedSanitize2Result.ErrorsDetected == 0,
                ErrorCount = (capturedSanitize1Result?.ErrorsDetected ?? 0) + (capturedSanitize2Result?.ErrorsDetected ?? 0) +
                    (capturedSeekFullStrokeResult?.ErrorCount ?? 0) + (capturedSeekRandomResult?.ErrorCount ?? 0) + (capturedSeekSkipResult?.ErrorCount ?? 0),
                TemperatureRange = $"{capturedMinTemperature}-{capturedMaxTemperature}°C"
            };

            // Seek metrics
            var allSeekSamples = new List<SeekLatencySample>();
            if (capturedSeekFullStrokeResult?.Samples != null) allSeekSamples.AddRange(capturedSeekFullStrokeResult.Samples);
            if (capturedSeekRandomResult?.Samples != null) allSeekSamples.AddRange(capturedSeekRandomResult.Samples);
            if (capturedSeekSkipResult?.Samples != null) allSeekSamples.AddRange(capturedSeekSkipResult.Samples);

            if (allSeekSamples.Count > 0)
            {
                var latencies = allSeekSamples.Select(s => s.LatencyMs).OrderBy(l => l).ToList();
                c.SeekAvgLatencyMs = latencies.Average();
                c.SeekMinLatencyMs = latencies.Min();
                c.SeekMaxLatencyMs = latencies.Max();
                c.SeekStdDevLatencyMs = Math.Sqrt(latencies.Average(l => Math.Pow(l - c.SeekAvgLatencyMs.Value, 2)));
                c.SeekMedianLatencyMs = Percentile(latencies, 0.50);
                c.SeekP95LatencyMs = Percentile(latencies, 0.95);
                c.SeekP99LatencyMs = Percentile(latencies, 0.99);
                c.SeekTotalCount = allSeekSamples.Count;
                c.SeekErrorCount = allSeekSamples.Count(s => s.HasError);
                // PDF needs the measured latency series, not just sorted
                // percentiles. Preserve source order for the seek chart.
                const int maximumLatencyChartPoints = 32;
                var latencyPointCount = Math.Min(maximumLatencyChartPoints, allSeekSamples.Count);
                for (var point = 0; point < latencyPointCount; point++)
                {
                    var sourceIndex = (int)((long)point * allSeekSamples.Count / latencyPointCount);
                    c.SeekLatencyPoints.Add(allSeekSamples[sourceIndex].LatencyMs);
                }
                c.SeekTestSummary =
                    $"FS: {capturedSeekFullStrokeResult?.AverageLatencyMs:F2}ms | " +
                    $"RND: {capturedSeekRandomResult?.AverageLatencyMs:F2}ms | " +
                    $"SKIP: {capturedSeekSkipResult?.AverageLatencyMs:F2}ms";
            }

            // Before/after comparison
            if (capturedSanitize1Result != null)
            {
                c.Sanitize1AvgWriteMBps = capturedSanitize1Result.WriteSpeedMBps;
                c.Sanitize1AvgReadMBps = capturedSanitize1Result.ReadSpeedMBps;
                c.Sanitize1Errors = capturedSanitize1Result.ErrorsDetected;
            }

            if (capturedSanitize2Result != null)
            {
                c.Sanitize2AvgWriteMBps = capturedSanitize2Result.WriteSpeedMBps;
                c.Sanitize2AvgReadMBps = capturedSanitize2Result.ReadSpeedMBps;
                c.Sanitize2Errors = capturedSanitize2Result.ErrorsDetected;
            }

            // Populate generic speed fields used by CertificateView
            var finalSanitize = capturedSanitize2Result ?? capturedSanitize1Result;
            if (finalSanitize != null)
            {
                c.AvgWriteSpeed = finalSanitize.WriteSpeedMBps;
                c.MaxWriteSpeed = finalSanitize.WriteSpeedMBps;
                c.AvgReadSpeed = finalSanitize.ReadSpeedMBps;
                c.MaxReadSpeed = finalSanitize.ReadSpeedMBps;
            }

            // Populate all 4 sanitization series for certificate chart
            const int chartPoints = 512;
            c.Sanitize1WritePoints = DownsamplePoints(capturedSanitizePass1Write, chartPoints);
            c.Sanitize1ReadPoints = DownsamplePoints(capturedSanitizePass1Read, chartPoints);
            c.Sanitize2WritePoints = DownsamplePoints(capturedSanitizePass2Write, chartPoints);
            c.Sanitize2ReadPoints = DownsamplePoints(capturedSanitizePass2Read, chartPoints);

            // Keep backward-compatible generic profile points (use pass2 if available, else pass1)
            c.WriteProfilePoints = capturedSanitizePass2Write.Count > 0
                ? c.Sanitize2WritePoints
                : c.Sanitize1WritePoints;
            c.ReadProfilePoints = capturedSanitizePass2Read.Count > 0
                ? c.Sanitize2ReadPoints
                : c.Sanitize1ReadPoints;

            if (c.Sanitize1AvgWriteMBps > 0 && c.Sanitize2AvgWriteMBps > 0)
            {
                c.WriteSpeedChangePercent = ((c.Sanitize2AvgWriteMBps.Value - c.Sanitize1AvgWriteMBps.Value)
                    / c.Sanitize1AvgWriteMBps.Value) * 100;
            }

            if (c.Sanitize1AvgReadMBps > 0 && c.Sanitize2AvgReadMBps > 0)
            {
                c.ReadSpeedChangePercent = ((c.Sanitize2AvgReadMBps.Value - c.Sanitize1AvgReadMBps.Value)
                    / c.Sanitize1AvgReadMBps.Value) * 100;
            }

            c.SmartDeltaSummary = capturedSmartDeltaSummary;
            c.Firmware = capturedSmartFinal?.FirmwareVersion ?? capturedSmartBaseline?.FirmwareVersion ?? "";
            c.AbsoluteDetails = new AbsoluteCertificateDetails(
                new[] { capturedSeekFullStrokeResult, capturedSeekRandomResult, capturedSeekSkipResult },
                capturedSanitize1Result, capturedSanitize2Result, capturedSmartBaseline, capturedSmartFinal);
            if (capturedSanitize1Result != null)
            {
                capturedSanitize1Result.CertificateWritePoints = c.Sanitize1WritePoints;
                capturedSanitize1Result.CertificateReadPoints = c.Sanitize1ReadPoints;
            }
            if (capturedSanitize2Result != null)
            {
                capturedSanitize2Result.CertificateWritePoints = c.Sanitize2WritePoints;
                capturedSanitize2Result.CertificateReadPoints = c.Sanitize2ReadPoints;
            }

            return c;
        });

        Certificate = cert;
        IsGeneratingCertificate = false;
        CertificateProgressText = string.Empty;
    }

    /// <summary>
    /// Never allow a sidecar checkpoint I/O failure to disguise the physical
    /// disk operation's actual outcome. Last safely flushed version remains.
    /// </summary>
    private void TryRecoveryUpdate(Action<LongTestRecoveryJournal> update)
    {
        if (_recoveryJournal == null) return;
        try
        {
            update(_recoveryJournal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException)
        {
            System.Diagnostics.Trace.TraceWarning(
                "Absolute destructive recovery checkpoint retained: " + ex.Message);
        }
    }

    private TestSession BuildTestSession()
    {
        var complete = _sanitize1Result?.Success == true && _sanitize2Result?.Success == true &&
            _seekFullStrokeResult?.IsCompleted == true && _seekRandomResult?.IsCompleted == true && _seekSkipResult?.IsCompleted == true;
        var ended = DateTime.UtcNow;
        var finalPass = _sanitize2Result ?? _sanitize1Result;
        var session = new TestSession
        {
            SessionId = _recoveryJournal?.RunId ?? throw new InvalidOperationException("Missing recovery run identity."),
            TestType = TestType.AbsoluteDestructive,
            StartedAt = _testStartTime,
            CompletedAt = ended,
            Duration = ended - _testStartTime,
            Status = complete ? TestStatus.Completed : TestStatus.Failed,
            IsDestructive = true,
            WasLocked = true,
            SmartBefore = _smartBaseline,
            SmartAfter = _smartFinal,
            StartTemperature = _smartBaseline?.Temperature,
            MaxTemperature = MaxTemperature,
            AverageTemperature = (MinTemperature + MaxTemperature) / 2.0,
            TemperatureSamples = _temperatureMonitor.GetSamples().ToList(),
            BytesWritten = (_sanitize1Result?.BytesWritten ?? 0) + (_sanitize2Result?.BytesWritten ?? 0),
            BytesRead = (_sanitize1Result?.BytesRead ?? 0) + (_sanitize2Result?.BytesRead ?? 0),
            WriteDuration = (_sanitize1Result?.WriteDuration ?? TimeSpan.Zero) + (_sanitize2Result?.WriteDuration ?? TimeSpan.Zero),
            ReadDuration = (_sanitize1Result?.ReadDuration ?? TimeSpan.Zero) + (_sanitize2Result?.ReadDuration ?? TimeSpan.Zero),
            AverageWriteSpeedMBps = finalPass?.WriteSpeedMBps ?? 0,
            AverageReadSpeedMBps = finalPass?.ReadSpeedMBps ?? 0,
            Result = complete && Certificate?.ErrorCount == 0 ? TestResult.Pass : TestResult.Fail,
            Grade = Certificate?.Grade ?? "?",
            Score = Certificate?.Score ?? 0,
            HealthAssessment = MapHealthAssessment(Certificate?.HealthStatus),
            Notes = Certificate?.Notes,
            SeekResultsJson = JsonSerializer.Serialize(new
            {
                FullStroke = _seekFullStrokeResult,
                Random = _seekRandomResult,
                Skip = _seekSkipResult
            }),
            Sanitize1ResultJson = JsonSerializer.Serialize(_sanitize1Result),
            Sanitize2ResultJson = JsonSerializer.Serialize(_sanitize2Result),
            AnomaliesJson = JsonSerializer.Serialize(
                (_samplerPass1?.GetAnomalies() ?? new List<SpeedAnomaly>())
                .Concat(_samplerPass2?.GetAnomalies() ?? new List<SpeedAnomaly>()).ToList())
        };
        if (_smartBaseline != null && _smartFinal != null)
            session.SmartChanges = BuildSmartChanges(_smartBaseline, _smartFinal);
        return session;
    }

    private async Task<bool> SaveTestSessionAsync()
    {
        try
        {
            if (_cardTestService == null || _resultDrive == null || _pendingSessionJson == null || Certificate == null)
                throw new InvalidOperationException("No terminal absolute result is available for saving.");

            // Retry only the frozen result, never any physical disk operation.
            var session = JsonSerializer.Deserialize<TestSession>(_pendingSessionJson)
                ?? throw new InvalidDataException("Unable to read the terminal absolute result.");
            session = await _cardTestService.SaveAbsoluteDestructiveAsync(_resultDrive, session, CancellationToken.None);
            _sessionPersisted = true;
            TryRecoveryUpdate(j => j.MarkDatabaseSaved(session.SessionId));

            Certificate.TestSessionId = session.Id;
            Certificate.DiskCardId = session.DiskCardId;
            Certificate = await _diskCardRepository.CreateCertificateAsync(Certificate);
            var pdfPath = await _certificateGenerator.GeneratePdfAsync(Certificate);
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath) ||
                !await _cardTestService.IsRecoveryRunDurableAsync(session.SessionId, TestType.AbsoluteDestructive,
                    Certificate.Id, CancellationToken.None))
                throw new IOException("The certificate and its PDF could not be independently verified.");

            var recoveryDeleted = false;
            TryRecoveryUpdate(j =>
            {
                j.MarkArtifactsSaved(Certificate.Id, pdfPath);
                recoveryDeleted = j.DeleteAfterVerification(id => id == session.SessionId);
            });
            if (recoveryDeleted) _recoveryJournal = null;
            _certificatePersisted = true;
            _saveFailure = null;
            SetLocalizedStatus("DestructiveTest.Status.TestDoneCertSaved", Certificate.CertificateNumber);
            return true;
        }
        catch (Exception ex)
        {
            var storage = (_appearanceSettings as SettingsService)?.StartupDatabaseStorageSettings;
            var detail = SanitizationSaveDiagnostics.Describe(ex, storage);
            _saveFailure = L.Get(_sessionPersisted
                ? "DestructiveTest.Status.ArtifactsSaveFailed"
                : "DestructiveTest.Status.SessionSaveFailed", detail);
            if (_recoveryJournal != null)
                _saveFailure += Environment.NewLine + _recoveryJournal.FilePath;
            StatusMessage = _saveFailure;
            return false;
        }
    }

    // ──────────────────────────────────────────────
    //  Scoring & grading
    // ──────────────────────────────────────────────

    private string CalculateGrade()
    {
        var score = CalculateScore();
        return score switch
        {
            >= 90 => "A",
            >= 80 => "B",
            >= 70 => "C",
            >= 55 => "D",
            >= 40 => "E",
            _ => "F"
        };
    }

    private double CalculateScore()
    {
        double score = 100;

        // Errors
        var totalErrors = (_sanitize1Result?.ErrorsDetected ?? 0) + (_sanitize2Result?.ErrorsDetected ?? 0);
        score -= totalErrors * 5;

        // Write speed degradation
        if (_sanitize1Result != null && _sanitize2Result != null &&
            _sanitize1Result.WriteSpeedMBps > 0 && _sanitize2Result.WriteSpeedMBps > 0)
        {
            var writeDegradation = (1 - _sanitize2Result.WriteSpeedMBps / _sanitize1Result.WriteSpeedMBps) * 100;
            if (writeDegradation > 5) score -= (writeDegradation - 5) * 2;
        }

        // Seek consistency (reliability-focused, not absolute speed)
        var allSeekSamples = new List<SeekLatencySample>();
        if (_seekFullStrokeResult?.Samples != null) allSeekSamples.AddRange(_seekFullStrokeResult.Samples.Where(s => !s.HasError && s.LatencyMs > 0));
        if (_seekRandomResult?.Samples != null) allSeekSamples.AddRange(_seekRandomResult.Samples.Where(s => !s.HasError && s.LatencyMs > 0));
        if (_seekSkipResult?.Samples != null) allSeekSamples.AddRange(_seekSkipResult.Samples.Where(s => !s.HasError && s.LatencyMs > 0));

        if (allSeekSamples.Count > 0)
        {
            var latencies = allSeekSamples.Select(s => s.LatencyMs).ToList();
            var avgLatency = latencies.Average();
            var stdDev = Math.Sqrt(latencies.Average(l => Math.Pow(l - avgLatency, 2)));

            // 1. Error rate across all seek tests
            var totalSeekErrors = (_seekFullStrokeResult?.ErrorCount ?? 0) + (_seekRandomResult?.ErrorCount ?? 0) + (_seekSkipResult?.ErrorCount ?? 0);
            var totalSeekCount = (_seekFullStrokeResult?.SeekCount ?? 0) + (_seekRandomResult?.SeekCount ?? 0) + (_seekSkipResult?.SeekCount ?? 0);
            if (totalSeekCount > 0)
            {
                var errorRate = (double)totalSeekErrors / totalSeekCount;
                if (errorRate > 0.10) score -= 30;
                else if (errorRate > 0.05) score -= 20;
                else if (errorRate > 0.02) score -= 10;
                else if (errorRate > 0) score -= 3;
            }

            // 2. CV (coefficient of variation) - consistency metric
            if (avgLatency > 0 && stdDev > 0)
            {
                var cv = stdDev / avgLatency;
                if (cv > 0.50) score -= 25;
                else if (cv > 0.30) score -= 15;
                else if (cv > 0.20) score -= 8;
                else if (cv > 0.10) score -= 2;
            }

            // 3. Outlier rate (samples > avg + 2*stdDev)
            if (stdDev > 0)
            {
                var outlierThreshold = avgLatency + 2 * stdDev;
                var outlierCount = latencies.Count(l => l > outlierThreshold);
                var outlierRate = (double)outlierCount / latencies.Count;
                if (outlierRate > 0.10) score -= 15;
                else if (outlierRate > 0.05) score -= 8;
                else if (outlierRate > 0.02) score -= 3;
            }

            // 4. Absolute latency sanity check (only extreme cases)
            if (avgLatency > 100) score -= 10;
            else if (avgLatency > 60) score -= 3;
        }

        // SMART issues - existing critical counters must affect the certificate, not only deltas.
        var smart = _smartFinal ?? _smartBaseline;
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

            if (pending > 0 || uncorr > 0 || media > 0 || smart.IsFailing)
                score = Math.Min(score, 34);
            else if (realloc > 50)
                score = Math.Min(score, 49);
            else if (realloc > 0)
                score = Math.Min(score, 79);
        }

        // Anomaly-based penalty (adaptive sampling)
        var allAnomalies = (_samplerPass1?.GetAnomalies() ?? new List<SpeedAnomaly>())
            .Concat(_samplerPass2?.GetAnomalies() ?? new List<SpeedAnomaly>())
            .ToList();
        if (allAnomalies.Count > 0)
        {
            var anomalyService = new AnomalyAnalysisService();
            var anomalyPenalty = anomalyService.ComputeAnomalyPenalty(allAnomalies);
            score -= anomalyPenalty;

            // Add anomaly report to notes
            var anomalyReport = anomalyService.GenerateAnomalyReport(allAnomalies);
            if (!string.IsNullOrWhiteSpace(anomalyReport))
            {
                _anomalyReport = anomalyReport;
            }
        }

        return Math.Clamp(score, 0, 100);
    }

    private string DetermineHealthStatus()
    {
        var realloc = _smartFinal?.ReallocatedSectorCount ?? _smartBaseline?.ReallocatedSectorCount ?? 0;
        var pending = _smartFinal?.PendingSectorCount ?? _smartBaseline?.PendingSectorCount ?? 0;
        var errors = (_sanitize1Result?.ErrorsDetected ?? 0) + (_sanitize2Result?.ErrorsDetected ?? 0);

        if (realloc > 50 || pending > 10 || errors > 10) return "Kritický";
        if (realloc > 10 || pending > 0 || errors > 3) return "Varovný";
        if (realloc > 0 || errors > 0) return "Dobrý";
        return "Výborný";
    }

    private bool DetermineRecommended()
    {
        var score = CalculateScore();
        var realloc = _smartFinal?.ReallocatedSectorCount ?? _smartBaseline?.ReallocatedSectorCount ?? 0;
        var pending = _smartFinal?.PendingSectorCount ?? _smartBaseline?.PendingSectorCount ?? 0;
        var uncorr = _smartFinal?.UncorrectableErrorCount ?? _smartBaseline?.UncorrectableErrorCount ?? 0;
        var media = _smartFinal?.MediaErrors ?? _smartBaseline?.MediaErrors ?? 0;
        return score >= 70 && realloc == 0 && pending == 0 && uncorr == 0 && media == 0;
    }

    private string BuildRecommendationNotes()
    {
        if (DetermineRecommended())
            return "Disk prošel absolutním destruktivním testem bez významných problémů. Doporučen k použití.";
        return "Disk vykazuje známky opotřebení. Doporučena zvýšená opatrnost nebo výměna.";
    }

    private string BuildCertificateNotes()
    {
        var notes = new List<string>();
        var errors = (_sanitize1Result?.ErrorsDetected ?? 0) + (_sanitize2Result?.ErrorsDetected ?? 0);
        if (errors > 0) notes.Add($"Detekovány chyby během sanitizace: {errors}");
        if (_smartFinal?.ReallocatedSectorCount > 0) notes.Add($"Realokované sektory: {_smartFinal.ReallocatedSectorCount}");
        if (_smartFinal?.PendingSectorCount > 0) notes.Add($"Pending sektory: {_smartFinal.PendingSectorCount}");
        if (_smartFinal?.UncorrectableErrorCount > 0) notes.Add($"Neopravitelné chyby: {_smartFinal.UncorrectableErrorCount}");
        if (_smartFinal?.MediaErrors > 0) notes.Add($"NVMe media/data integrity chyby: {_smartFinal.MediaErrors}");

        // Include anomaly report if available
        if (!string.IsNullOrWhiteSpace(_anomalyReport))
            notes.Add(_anomalyReport);

        return string.Join("; ", notes);
    }

    private static HealthAssessment MapHealthAssessment(string? status) => status switch
    {
        "Výborný" => HealthAssessment.Excellent,
        "Dobrý" => HealthAssessment.Good,
        "Varovný" => HealthAssessment.Fair,
        "Kritický" => HealthAssessment.Critical,
        _ => HealthAssessment.Unknown
    };

    // ──────────────────────────────────────────────
    //  Disk recovery
    // ──────────────────────────────────────────────

    // The sanitizer owns all recovery I/O and identity checks. This view
    // displays the shared state without probing/reopening a disk itself.
    private void ApplyRecoveryProgress(int phase, SanitizationRecoveryState state, CancellationToken ct)
    {
        if (ct.IsCancellationRequested && state is not (SanitizationRecoveryState.Cancelling or SanitizationRecoveryState.CancelDisconnectUsb))
            return;

        if (_activeRecoveryState == SanitizationRecoveryState.None)
            _temperatureMonitor.StopMonitoring();

        if (state == SanitizationRecoveryState.ReconnectUsb && _activeRecoveryState != state)
        {
            DiskDisappearanceCount++;
            DiskDisappearanceLog += $"[{DateTime.UtcNow:HH:mm:ss}] {L.Get("DestructiveTest.Recovery.ReconnectUsb")}\n";
        }
        if (state == SanitizationRecoveryState.ResumingRead && _activeRecoveryState != state)
            DiskDisappearanceLog += $"[{DateTime.UtcNow:HH:mm:ss}] {L.Get("DestructiveTest.Recovery.ResumingRead")}\n";

        _activeRecoveryState = state;
        IsDiskRecoveryActive = true;
        var key = "DestructiveTest.Recovery." + state;
        DiskRecoveryStatus = L.Get(key);
        SetLocalizedStatus(key);
        SetLivePhaseDetail(phase, () => L.Get(key));
        UpdateOverallProgress();
        EstimatedRemaining = "—";
    }

    private void ResumeRecoveryDisplay(SanitizationProgress progress)
    {
        if (_activeRecoveryState == SanitizationRecoveryState.None || !progress.IsReadVerifyPhase || progress.IsStalled)
            return;
        _activeRecoveryState = SanitizationRecoveryState.None;
        IsDiskRecoveryActive = false;
        DiskRecoveryStatus = string.Empty;
        SetLocalizedStatus("DestructiveTest.Detail.Read");
        if (SelectedDrive is { } drive)
            _temperatureMonitor.Start(drive.Path, drive.SupportsSmart,
                _smartBaseline?.DeviceType, ResolveSmartTemperatureThreshold(_smartBaseline));
    }

    // ──────────────────────────────────────────────
    //  Utility
    // ──────────────────────────────────────────────

    private static string FormatSmartSummary(SmartaData smart, string label)
    {
        return $"{label}: POH={smart.PowerOnHours}h | Realloc={smart.ReallocatedSectorCount} | " +
               $"Pending={smart.PendingSectorCount} | Temp={smart.Temperature}°C | {smart.DeviceModel}";
    }

    private static string FormatBytes(long bytes)
    {
        var gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return gb >= 1024 ? $"{gb / 1024:F2} TB" : $"{gb:F0} GB";
    }

    private SanitizationPassCounters ResetSanitizationCounters(long capacity)
    {
        var counters = new SanitizationPassCounters(capacity);
        _sanitizeCounters = counters;
        _lastUiUpdate = DateTime.MinValue;
        SanitizeProgressPercent = 0;
        UpdateSanitizationCounters(counters);
        return counters;
    }

    private void UpdateSanitizationCounters(SanitizationPassCounters counters)
    {
        if (!ReferenceEquals(_sanitizeCounters, counters)) return;
        const double bytesPerGiB = 1024d * 1024d * 1024d;
        string Format(long bytes) =>
            $"{bytes / bytesPerGiB:F1} / {counters.Capacity / bytesPerGiB:F1} GiB ({(counters.Capacity > 0 ? 100d * bytes / counters.Capacity : 0):F0}%)";
        SanitizeDataWritten = $"{L.Get("DestructiveTest.Sanitize.Written")}: {Format(counters.Written)}";
        SanitizeDataRead = $"{L.Get("DestructiveTest.Sanitize.Read")}: {Format(counters.Read)}";
    }

    private string FormatSanitizationProgressDetail(SanitizationProgress progress)
    {
        var phase = progress.IsReadVerifyPhase ? L.Get("DestructiveTest.Detail.Read") : progress.IsWritePhase ? L.Get("DestructiveTest.Detail.Write") : progress.Phase;
        if (progress.IsStalled || progress.IsWaitingForDevice)
        {
            var stall = progress.StallDuration ?? TimeSpan.Zero;
            var effective = progress.EffectiveSpeedMBps ?? 0;
            return L.Get("DestructiveTest.Detail.Stall", phase, stall, effective)
                + (string.IsNullOrWhiteSpace(progress.StatusDetail) || progress.StatusDetail.StartsWith("Waiting for device response", StringComparison.Ordinal) ? "" : " — " + progress.StatusDetail);
        }

        var raw = progress.RawOperationSpeedMBps ?? progress.CurrentSpeedMBps;
        var effectiveSpeed = progress.EffectiveSpeedMBps ?? progress.CurrentSpeedMBps;
        var detail = L.Get("DestructiveTest.Detail.Speed", phase, progress.CurrentSpeedMBps);
        if (progress.RawOperationSpeedMBps.HasValue || progress.EffectiveSpeedMBps.HasValue)
        {
            detail += L.Get("DestructiveTest.Detail.SpeedExtra", raw, effectiveSpeed);
        }

        if (!string.IsNullOrWhiteSpace(progress.StatusDetail))
        {
            detail += $" — {progress.StatusDetail}";
        }

        return detail;
    }

    /// <summary>
    /// Downsamples a collection of ObservablePoint (X=progress%, Y=speed) to a list of
    /// Y-values suitable for certificate chart rendering.
    /// </summary>
    private static List<double> DownsamplePoints(
        IEnumerable<ObservablePoint> points, int targetCount)
    {
        var pointsList = points.ToList();
        if (pointsList.Count == 0) return new List<double>();
        if (pointsList.Count <= targetCount) return pointsList.Select(p => p.Y ?? 0).ToList();

        var result = new List<double>(targetCount);
        var step = (double)pointsList.Count / targetCount;
        for (int i = 0; i < targetCount; i++)
        {
            var idx = (int)(i * step);
            if (idx >= pointsList.Count) idx = pointsList.Count - 1;
            result.Add(pointsList[idx].Y ?? 0);
        }
        return result;
    }

    private static double Percentile(List<double> sorted, double percentile)
    {
        if (sorted.Count == 0) return 0;
        if (sorted.Count == 1) return sorted[0];

        var index = percentile * (sorted.Count - 1);
        var lower = (int)Math.Floor(index);
        var upper = (int)Math.Ceiling(index);
        if (lower == upper) return sorted[lower];

        var fraction = index - lower;
        return sorted[lower] + (sorted[upper] - sorted[lower]) * fraction;
    }

    private static List<SmartAttributeChange> BuildSmartChanges(SmartaData before, SmartaData after)
    {
        var changes = new List<SmartAttributeChange>();

        AddChange("Reallocated Sector Count", before.ReallocatedSectorCount, after.ReallocatedSectorCount);
        AddChange("Pending Sector Count", before.PendingSectorCount, after.PendingSectorCount);
        AddChange("Power-On Hours", before.PowerOnHours, after.PowerOnHours);
        AddChange("Power Cycle Count", before.PowerCycleCount, after.PowerCycleCount);
        AddChange("Temperature", before.Temperature, after.Temperature);

        return changes;

        void AddChange(string name, long? valBefore, long? valAfter)
        {
            var b = valBefore ?? 0;
            var a = valAfter ?? 0;
            if (b != a)
            {
                changes.Add(new SmartAttributeChange
                {
                    AttributeName = name,
                    ValueBefore = b,
                    ValueAfter = a,
                    Change = a - b
                });
            }
        }
    }

    private sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    // ──────────────────────────────────────────────
    //  Dispose
    // ──────────────────────────────────────────────

    private Task VerifyConfirmedTargetAsync(string path, CancellationToken ct)
    {
       if (_targetGuard == null || _confirmedTarget == null)
          throw new InvalidOperationException("Destructive target identity has not been verified.");
       return _targetGuard.VerifyAsync(_confirmedTarget, path, ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _testCancellation?.Cancel();
        _testCancellation?.Dispose();
        _temperatureMonitor.StopMonitoring();
        _powerSession?.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Manual profile option for UI selection.
/// </summary>
public partial class ManualProfileOption : ObservableObject
{
    public ManualTestProfile Profile { get; init; }
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    public int SeekCount { get; init; }
}
