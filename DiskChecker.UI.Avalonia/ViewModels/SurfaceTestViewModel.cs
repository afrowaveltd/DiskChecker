using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using DiskChecker.Infrastructure.Hardware;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.UI.Avalonia.ViewModels;

public partial class SurfaceTestViewModel : ViewModelBase, INavigableViewModel, IDisposable, INavigationActivity
{
    /// <inheritdoc />
    public bool IsNavigationBlocked => IsTesting;

   private const int MaxGraphPoints = 8000;

   private const double GbInBytes = 1024d * 1024d * 1024d;
   private const int PersistedProgressBuckets = 2000 / ProgressSpeedSampleBuffer.SamplesPerBucket; // 2,000 points per saved phase

   // Preserve the full 0–100% disk range with a fixed memory budget.
   private readonly ProgressSpeedSampleBuffer _writeRetainedSamples = new(MaxGraphPoints / ProgressSpeedSampleBuffer.SamplesPerBucket);
   private readonly ProgressSpeedSampleBuffer _readRetainedSamples = new(MaxGraphPoints / ProgressSpeedSampleBuffer.SamplesPerBucket);
   private DiskTelemetryArchive? _telemetryArchive;
   private LongTestRecoveryJournal? _recoveryJournal;
   private string? _telemetryArchiveWarning;

   private readonly INavigationService _navigationService;
   private readonly ISelectedDiskService _selectedDiskService;
   private readonly IDialogService _dialogService;
   private readonly ISettingsService _settingsService;
   private readonly IDiskCacheService _diskCacheService;
   private readonly IDiskSanitizationService _sanitizationService;
   private readonly DestructiveTargetGuard? _targetGuard;
   private DestructiveTargetIdentity? _confirmedTarget;
   private readonly SmartCheckService _smartCheckService;
   private readonly DiskCardTestService _cardTestService;
   private readonly TestCompletionNotificationService _notificationService;
   private readonly ICertificateGenerator _certificateGenerator;
   private readonly IDiskCardRepository _diskCardRepository;

   private double _writeProgress;
   private double _verifyProgress;
   private long _writeBytesProcessed;
   private long _writeTotalBytes;
   private long _readBytesProcessed;
   private long _readTotalBytes;

   // Combined stats (for backward compatibility / total view)
   private double _currentSpeed;

   private double _minSpeed = double.MaxValue;
   private double _maxSpeed;
   private double _avgSpeed;
   private double _combinedSpeedSum;
   private int _combinedSpeedSamples;

   // Write phase statistics
   private double _writeCurrentSpeed;

   private double _writeMinSpeed = double.MaxValue;
   private double _writeMaxSpeed;
   private double _writeAvgSpeed;
   private double _writeSpeedSum;
   private int _writeSpeedSamples;

   // Read phase statistics
   private double _readCurrentSpeed;

   private double _readMinSpeed = double.MaxValue;
   private double _readMaxSpeed;
   private double _readAvgSpeed;
   private double _readSpeedSum;
   private int _readSpeedSamples;

   // Leading-zero skip flags for min speed (ignore initial zeros, but capture later drops to zero)
   private bool _hasSeenNonZeroWrite;
   private bool _hasSeenNonZeroRead;
   private bool _hasSeenNonZeroCombined;

   private int _currentTemperature = 35;
   private int _minTemperature = int.MaxValue;
   private int _maxTemperature;
   private int _errorCount;
   private string _timeRemaining = "00:00:00";
   private string _statusMessage = string.Empty;
   private bool _isTesting;
   private CoreDriveInfo? _selectedDrive;
   private string? _borrowedSmartProvenance;
   private string _smartSourceInfo = "SMART: —";
   private bool _hasLiveSmartTemperature;
   public string SmartSourceInfo { get => _smartSourceInfo; private set => SetProperty(ref _smartSourceInfo, value); }
   public string SmartTemperatureText => _hasLiveSmartTemperature && CurrentTemperature > 0 ? $"{CurrentTemperature}°C" : "N/A";
   private bool _isLocked;
   private bool _isLoadingDrives;

   // Graph data
   private DateTime _testStartTime;

   private DateTime _phaseStartedAtUtc;
   private double _writePhaseMaxElapsedSeconds;
   private double _readPhaseMaxElapsedSeconds;
   private int _selectedZoomIndex = 1; // Default 5 min
   private int _currentPhase; // 0 = Write, 1 = Read (default is 0)
   private ChartAppearanceSettings _chartAppearance = ChartAppearanceSettings.Default;
   private ISeries[] _speedSeries = [];
   private CancellationTokenSource? _testCancellation;
   private int _sanitizationWritePauseSeconds;
   private bool _disposed;
   private bool _isDataWindowZoomEnabled;
   private int _zoomWindowModeIndex; // 0 = GB, 1 = %
   private double _zoomWindowGb = 10;
   private double _zoomWindowPercent = 10;
   private double _selectedZoomPresetGb = 10;
   private double _selectedZoomPresetPercent = 10;
   private double _currentDataPercent;
   private long _currentPhaseTotalBytes = 1;

   // Sample pulse indicators
   private long _samplePulseSequence;

   private bool _isWriteSamplePulseVisible;
   private bool _isReadSamplePulseVisible;
   private bool _hasStickyErrorStatus;

   public SurfaceTestViewModel(
       INavigationService navigationService,
       ISelectedDiskService selectedDiskService,
       IDialogService dialogService,
       ISettingsService settingsService,
       IDiskCacheService diskCacheService,
       IDiskSanitizationService sanitizationService,
       SmartCheckService smartCheckService,
       DiskCardTestService cardTestService,
       TestCompletionNotificationService notificationService,
       ICertificateGenerator certificateGenerator,
       IDiskCardRepository diskCardRepository,
        DestructiveTargetGuard? targetGuard = null)
   {
      _navigationService = navigationService;
      _selectedDiskService = selectedDiskService;
      _dialogService = dialogService;
      _settingsService = settingsService;
      _diskCacheService = diskCacheService;
      _sanitizationService = sanitizationService;
      _targetGuard = targetGuard;
      _smartCheckService = smartCheckService;
      _cardTestService = cardTestService;
      _notificationService = notificationService;
      _certificateGenerator = certificateGenerator;
      _diskCardRepository = diskCardRepository;
      StatusMessage = L.Get("SurfaceTest.Status.Ready");

      AvailableDrives = new ObservableCollection<CoreDriveInfo>();
      SpeedHistory = new ObservableCollection<SpeedDataPoint>();
      WriteSpeedHistory = new ObservableCollection<SurfaceTestDataPoint>();
      ReadSpeedHistory = new ObservableCollection<SurfaceTestDataPoint>();
      TemperatureHistory = new ObservableCollection<TemperatureDataPoint>();
      ZoomLevels = new ObservableCollection<GraphZoomLevel>
      {
         new(L.Get("SurfaceTest.Zoom.1min"), TimeSpan.FromMinutes(1)),
         new(L.Get("SurfaceTest.Zoom.5min"), TimeSpan.FromMinutes(5)),
         new(L.Get("SurfaceTest.Zoom.15min"), TimeSpan.FromMinutes(15)),
         new(L.Get("SurfaceTest.Zoom.30min"), TimeSpan.FromMinutes(30)),
         new(L.Get("SurfaceTest.Zoom.1hour"), TimeSpan.FromHours(1)),
         new(L.Get("SurfaceTest.Zoom.All"), TimeSpan.MaxValue)
      };
      WriteSeriesValues = new ObservableCollection<ObservablePoint>();
      ReadSeriesValues = new ObservableCollection<ObservablePoint>();

      RebuildSpeedSeries();

      SpeedXAxes =
      [
          new Axis
            {
                Name = L.Get("SurfaceTest.Chart.RecordedDataPercent"),
                MinLimit = 0,
                MaxLimit = 100,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                TextSize = 10,
                Labeler = value => FormatPercentWithCapacityLabel(value)
            }
      ];

      SpeedYAxes =
      [
          new Axis
            {
                Name = "MB/s",
                MinLimit = 0,
                MaxLimit = DisplayMaxSpeed,
                LabelsPaint = new SolidColorPaint(new SKColor(148, 163, 184)),
                SeparatorsPaint = new SolidColorPaint(new SKColor(100, 116, 139, 45)),
                TextSize = 10,
                Labeler = value => $"{value:F0}"
            }
      ];

      TestProfiles = new ObservableCollection<TestProfileItem>
        {
            new() { Key = "Quick100MB", Name = L.Get("SurfaceTest.Profile.Quick100MB"), Description = L.Get("SurfaceTest.QuickTestDesc"), IsSelected = true },
            new() { Key = "Full1GB", Name = L.Get("SurfaceTest.Profile.Full1GB"), Description = L.Get("SurfaceTest.FullTestDesc") },
            new() { Key = "FullRead", Name = L.Get("SurfaceTest.Profile.FullRead"), Description = L.Get("SurfaceTest.Profile.FullReadDesc") },
            new() { Key = "Sanitize", Name = L.Get("SurfaceTest.Profile.Sanitize"), Description = L.Get("SurfaceTest.Profile.SanitizeDesc"), IsDestructive = true }
        };

      ZoomWindowPresetsGb = new ObservableCollection<double> { 1, 5, 10, 20, 50, 100 };
      ZoomWindowPresetsPercent = new ObservableCollection<double> { 1, 2, 5, 10, 20, 50 };
   }
   /// <summary>
   /// Refreshes localized strings in TestProfiles and chart labels when the locale changes.
   /// </summary>
   protected override void OnLocaleChanged()
   {
      base.OnLocaleChanged();

      foreach (var profile in TestProfiles)
      {
         (profile.Name, profile.Description) = profile.Key switch
         {
            "Quick100MB" => (L.Get("SurfaceTest.Profile.Quick100MB"), L.Get("SurfaceTest.QuickTestDesc")),
            "Full1GB"    => (L.Get("SurfaceTest.Profile.Full1GB"),    L.Get("SurfaceTest.FullTestDesc")),
            "FullRead"   => (L.Get("SurfaceTest.Profile.FullRead"),   L.Get("SurfaceTest.Profile.FullReadDesc")),
            "Sanitize"   => (L.Get("SurfaceTest.Profile.Sanitize"),   L.Get("SurfaceTest.Profile.SanitizeDesc")),
            _ => (profile.Name, profile.Description)
         };
      }
      RebuildSpeedSeries();
   }

   public ObservableCollection<CoreDriveInfo> AvailableDrives { get; }
   public ObservableCollection<TestProfileItem> TestProfiles { get; }

   // Graph data collections (legacy)
   public ObservableCollection<SurfaceTestDataPoint> WriteSpeedHistory { get; }

   public ObservableCollection<SurfaceTestDataPoint> ReadSpeedHistory { get; }
   public ObservableCollection<TemperatureDataPoint> TemperatureHistory { get; }
   public ObservableCollection<GraphZoomLevel> ZoomLevels { get; }
   public ObservableCollection<ObservablePoint> WriteSeriesValues { get; }
   public ObservableCollection<ObservablePoint> ReadSeriesValues { get; }
   public ISeries[] SpeedSeries
   {
      get => _speedSeries;
      private set => SetProperty(ref _speedSeries, value);
   }

   private bool IsActiveChartPhase(bool write) => IsTesting && CurrentPhase == (write ? 0 : 1);
   private ChartLineStyle WriteChartStyle => _chartAppearance.ForSanitization(true, IsActiveChartPhase(true));
   private ChartLineStyle ReadChartStyle => _chartAppearance.ForSanitization(false, IsActiveChartPhase(false));

   /// <summary>Legend and sample indicator colors follow the actual chart paints.</summary>
   public global::Avalonia.Media.IBrush WriteChartBrush => new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(WriteChartStyle.Color));
   public global::Avalonia.Media.IBrush ReadChartBrush => new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(ReadChartStyle.Color));
   public double WriteChartWidth => WriteChartStyle.Width;
   public double ReadChartWidth => ReadChartStyle.Width;
   public global::Avalonia.Collections.AvaloniaList<double>? WriteChartDashes => ChartStrokeFactory.LegendDashes(WriteChartStyle);
   public global::Avalonia.Collections.AvaloniaList<double>? ReadChartDashes => ChartStrokeFactory.LegendDashes(ReadChartStyle);
   public bool ShowWriteChartLegend => WriteSeriesValues.Count > 0 || IsActiveChartPhase(true);
   public bool ShowReadChartLegend => ReadSeriesValues.Count > 0 || IsActiveChartPhase(false);

   private LineSeries<ObservablePoint> CreateSpeedLine(bool write)
   {
      var paint = ChartStrokeFactory.Create(write ? WriteChartStyle : ReadChartStyle);
      paint.ZIndex = IsActiveChartPhase(write) ? 10 : 1;
      return new LineSeries<ObservablePoint>
      {
         Name = L.Get(write ? "SurfaceTest.Chart.Write" : "SurfaceTest.Chart.Read"),
         Values = write ? WriteSeriesValues : ReadSeriesValues,
         Fill = null,
         GeometrySize = 0,
         Stroke = paint,
         LineSmoothness = 0,
         AnimationsSpeed = TimeSpan.Zero
      };
   }

   private void RebuildSpeedSeries()
   {
      var write = CreateSpeedLine(true);
      var read = CreateSpeedLine(false);
      // The active line is rendered last, above a coincident reference line.
      SpeedSeries = IsActiveChartPhase(true) ? [read, write] : [write, read];
      OnPropertyChanged(nameof(WriteChartBrush));
      OnPropertyChanged(nameof(ReadChartBrush));
      OnPropertyChanged(nameof(WriteChartWidth));
      OnPropertyChanged(nameof(ReadChartWidth));
      OnPropertyChanged(nameof(WriteChartDashes));
      OnPropertyChanged(nameof(ReadChartDashes));
      NotifyChartLegendVisibility();
   }

   private void NotifyChartLegendVisibility()
   {
      OnPropertyChanged(nameof(ShowWriteChartLegend));
      OnPropertyChanged(nameof(ShowReadChartLegend));
   }

   /// <summary>Reloads the shared presentation settings without changing measurement data.</summary>
   internal async Task ReloadChartAppearanceAsync()
   {
      _chartAppearance = ChartAppearanceSettings.Normalize(_settingsService == null
          ? null : await _settingsService.GetChartAppearanceAsync());
      RebuildSpeedSeries();
   }
   public Axis[] SpeedXAxes { get; }
   public Axis[] SpeedYAxes { get; }
   public int ChartPointCount => WriteSeriesValues.Count + ReadSeriesValues.Count;

   // Filtered collections for zoom display
   public IEnumerable<SurfaceTestDataPoint> VisibleWriteData => GetVisibleData(WriteSpeedHistory);

   public IEnumerable<SurfaceTestDataPoint> VisibleReadData => GetVisibleData(ReadSpeedHistory);
   public IEnumerable<TemperatureDataPoint> VisibleTemperatureData => GetVisibleTemperatureData();

   private IEnumerable<SurfaceTestDataPoint> GetVisibleData(ObservableCollection<SurfaceTestDataPoint> source)
   {
      if(source.Count == 0) return source;

      var zoomDuration = SelectedZoomDuration;
      if(zoomDuration == TimeSpan.MaxValue) return source;

      var elapsed = DateTime.UtcNow - _testStartTime;
      var cutoff = elapsed - zoomDuration;
      return source.Where(p => p.Elapsed >= cutoff);
   }

   private IEnumerable<TemperatureDataPoint> GetVisibleTemperatureData()
   {
      if(TemperatureHistory.Count == 0) return TemperatureHistory;

      var zoomDuration = SelectedZoomDuration;
      if(zoomDuration == TimeSpan.MaxValue) return TemperatureHistory;

      var elapsed = DateTime.UtcNow - _testStartTime;
      var cutoff = elapsed - zoomDuration;
      return TemperatureHistory.Where(p => p.Elapsed >= cutoff);
   }

   // Legacy collection for compatibility
   public ObservableCollection<SpeedDataPoint> SpeedHistory { get; }

   public double WriteProgress
   {
      get => _writeProgress;
      set
      {
         if(SetProperty(ref _writeProgress, value))
            NotifyGaugeChanged();
      }
   }

   public double VerifyProgress
   {
      get => _verifyProgress;
      set
      {
         if(SetProperty(ref _verifyProgress, value))
            NotifyGaugeChanged();
      }
   }
   public string WriteTransferredText => FormatTransferredData(L.Get("SurfaceTest.Transfer.Written"), _writeBytesProcessed, _writeTotalBytes);
   public string ReadTransferredText => FormatTransferredData(L.Get("SurfaceTest.Transfer.Read"), _readBytesProcessed, _readTotalBytes);

   // Combined statistics (current total speed)
   public double CurrentSpeed
   {
      get => _currentSpeed;
      set
      {
         if(SetProperty(ref _currentSpeed, value))
            NotifyGaugeChanged();
      }
   }

   public double MinSpeed => _minSpeed == double.MaxValue ? 0 : _minSpeed;
   public double MaxSpeed { get => _maxSpeed; set => SetProperty(ref _maxSpeed, value); }
   public double AvgSpeed { get => _avgSpeed; set => SetProperty(ref _avgSpeed, value); }

   // Write phase statistics
   public double WriteCurrentSpeed
   {
      get => _writeCurrentSpeed;
      set
      {
         if(SetProperty(ref _writeCurrentSpeed, value))
            NotifyGaugeChanged();
      }
   }

   public double WriteMinSpeed => _writeMinSpeed == double.MaxValue ? 0 : _writeMinSpeed;

   public double WriteMaxSpeed
   {
      get => _writeMaxSpeed;
      set
      {
         if(SetProperty(ref _writeMaxSpeed, value))
            NotifyGaugeChanged();
      }
   }

   public double WriteAvgSpeed
   {
      get => _writeAvgSpeed;
      set
      {
         if(SetProperty(ref _writeAvgSpeed, value))
            NotifyGaugeChanged();
      }
   }

   // Read phase statistics
   public double ReadCurrentSpeed
   {
      get => _readCurrentSpeed;
      set
      {
         if(SetProperty(ref _readCurrentSpeed, value))
            NotifyGaugeChanged();
      }
   }

   public double ReadMinSpeed => _readMinSpeed == double.MaxValue ? 0 : _readMinSpeed;

   public double ReadMaxSpeed
   {
      get => _readMaxSpeed;
      set
      {
         if(SetProperty(ref _readMaxSpeed, value))
            NotifyGaugeChanged();
      }
   }

   public double ReadAvgSpeed
   {
      get => _readAvgSpeed;
      set
      {
         if(SetProperty(ref _readAvgSpeed, value))
            NotifyGaugeChanged();
      }
   }

   // Y positions for reference lines in graph (in pixels from top)
   // Graph height is 160px for speed, bars are aligned to bottom
   public double MaxSpeedLineY => Math.Max(0, 160 - (MaxSpeed / Math.Max(DisplayMaxSpeed, 1)) * 160);

   public double MinSpeedLineY => Math.Max(0, 160 - (MinSpeed / Math.Max(DisplayMaxSpeed, 1)) * 160);
   public double AvgSpeedLineY => Math.Max(0, 160 - (AvgSpeed / Math.Max(DisplayMaxSpeed, 1)) * 160);
   public int CurrentTemperature
   {
      get => _currentTemperature;
      set
      {
         if(SetProperty(ref _currentTemperature, value))
         {
            NotifyGaugeChanged();
            OnPropertyChanged(nameof(SmartTemperatureText));
         }
      }
   }
   public int MinTemperature => _minTemperature == int.MaxValue ? 0 : _minTemperature;
   public int MaxTemperature => _maxTemperature;
   public double DisplayMaxSpeed { get; private set; } = 50; // Dynamic: max measured speed +10%
   public double DisplayMaxTemperature { get; private set; } = 80; // Fixed at 80°C for consistent graph scale
   public int ErrorCount
   {
      get => _errorCount;
      set
      {
         if(SetProperty(ref _errorCount, value))
            NotifyGaugeChanged();
      }
   }

   public string TimeRemaining
   {
      get => _timeRemaining;
      set
      {
         if(SetProperty(ref _timeRemaining, value))
            NotifyGaugeChanged();
      }
   }


   // Live dashboard/gauge values for the status card.  The graph keeps every useful
   // sample, while this panel intentionally exposes a compact, readable snapshot.
   public string GaugeTitle => _currentPhase == 0 ? L.Get("SurfaceTest.Gauge.WriteTitle") : L.Get("SurfaceTest.Gauge.VerifyTitle");
   public string GaugeSubtitle => SelectedDrive == null
      ? L.Get("SurfaceTest.Gauge.SelectDiskHint")
      : $"{SelectedDrive.Name ?? SelectedDrive.Path} • {L.Get("SurfaceTest.Gauge.LiveTelemetry")}";
   public double GaugeCurrentValue => _currentPhase == 0 ? WriteCurrentSpeed : ReadCurrentSpeed;
   public double GaugeMinValue => _currentPhase == 0 ? WriteMinSpeed : ReadMinSpeed;
   public double GaugeAverageValue => _currentPhase == 0 ? WriteAvgSpeed : ReadAvgSpeed;
   public double GaugeMaxValue => _currentPhase == 0 ? WriteMaxSpeed : ReadMaxSpeed;
   public double GaugeProgressPercent => _currentPhase == 0 ? WriteProgress : VerifyProgress;
   public double GaugeScaleMaxValue => Math.Max(50, Math.Max(DisplayMaxSpeed, GaugeMaxValue * 1.15));
   public string GaugeStatusText => IsTesting ? (_currentPhase == 0 ? L.Get("SurfaceTest.Gauge.Write") : L.Get("SurfaceTest.Gauge.Verify")) : L.Get("SurfaceTest.Gauge.Ready");
   public bool GaugeHasErrors => ErrorCount > 0 || IsStatusError;
   public bool GaugeIsOverheated => CurrentTemperature >= 60;
   public bool GaugeIsStalled => IsTesting
      && GaugeProgressPercent > 1
      && GaugeAverageValue > 0
      && GaugeCurrentValue < Math.Max(1, GaugeAverageValue * 0.12);

   // Zoom properties for graph
   public int SelectedZoomIndex
   {
      get => _selectedZoomIndex;
      set
      {
         if(SetProperty(ref _selectedZoomIndex, value))
         {
            OnPropertyChanged(nameof(SelectedZoomDuration));
            UpdateXAxisLimits(100);
         }
      }
   }

   public bool IsDataWindowZoomEnabled
   {
      get => _isDataWindowZoomEnabled;
      set
      {
         if(SetProperty(ref _isDataWindowZoomEnabled, value))
         {
            UpdateXAxisLimits(100);
         }
      }
   }

   public ObservableCollection<double> ZoomWindowPresetsGb { get; }
   public ObservableCollection<double> ZoomWindowPresetsPercent { get; }

   public int ZoomWindowModeIndex
   {
      get => _zoomWindowModeIndex;
      set
      {
         if(SetProperty(ref _zoomWindowModeIndex, value))
         {
            OnPropertyChanged(nameof(IsZoomByGb));
            OnPropertyChanged(nameof(IsZoomByPercent));
            UpdateXAxisLimits(100);
         }
      }
   }

   public bool IsZoomByGb => ZoomWindowModeIndex == 0;
   public bool IsZoomByPercent => ZoomWindowModeIndex == 1;

   public double SelectedZoomPresetGb
   {
      get => _selectedZoomPresetGb;
      set
      {
         if(SetProperty(ref _selectedZoomPresetGb, value) && value > 0)
         {
            ZoomWindowGb = value;
         }
      }
   }

   public double SelectedZoomPresetPercent
   {
      get => _selectedZoomPresetPercent;
      set
      {
         if(SetProperty(ref _selectedZoomPresetPercent, value) && value > 0)
         {
            ZoomWindowPercent = value;
         }
      }
   }

   public double ZoomWindowGb
   {
      get => _zoomWindowGb;
      set
      {
         var normalized = Math.Max(0.1, value);
         if(SetProperty(ref _zoomWindowGb, normalized))
         {
            UpdateXAxisLimits(100);
         }
      }
   }

   public double ZoomWindowPercent
   {
      get => _zoomWindowPercent;
      set
      {
         var normalized = Math.Clamp(value, 0.5, 100);
         if(SetProperty(ref _zoomWindowPercent, normalized))
         {
            UpdateXAxisLimits(100);
         }
      }
   }

   public double CurrentDataPercent
   {
      get => _currentDataPercent;
      private set => SetProperty(ref _currentDataPercent, Math.Clamp(value, 0, 100));
   }

   public bool IsWriteSamplePulseVisible
   {
      get => _isWriteSamplePulseVisible;
      private set => SetProperty(ref _isWriteSamplePulseVisible, value);
   }

   public bool IsReadSamplePulseVisible
   {
      get => _isReadSamplePulseVisible;
      private set => SetProperty(ref _isReadSamplePulseVisible, value);
   }

   public TimeSpan SelectedZoomDuration => ZoomLevels[_selectedZoomIndex].Duration;

   public int CurrentPhase
   {
      get => _currentPhase;
      set
      {
         if(_currentPhase == value)
         {
            return;
         }

         if(SetProperty(ref _currentPhase, value))
         {
            _phaseStartedAtUtc = DateTime.UtcNow;
            CurrentDataPercent = 0;
            UpdateXAxisLimits(0);
            RebuildSpeedSeries();
         }
      }
   }

   public string StatusMessage
   {
      get => _statusMessage;
      set
      {
         if(SetProperty(ref _statusMessage, value))
         {
            OnPropertyChanged(nameof(IsStatusError));
            OnPropertyChanged(nameof(IsStatusWarning));
         }
      }
   }

   public bool IsStatusError =>
       !string.IsNullOrWhiteSpace(StatusMessage) &&
       StatusMessage.Contains("chyba", StringComparison.OrdinalIgnoreCase);

   public bool IsStatusWarning =>
       !IsStatusError &&
       !string.IsNullOrWhiteSpace(StatusMessage) &&
       (StatusMessage.Contains('⚠') || StatusMessage.Contains("varování", StringComparison.OrdinalIgnoreCase) || StatusMessage.Contains("warning", StringComparison.OrdinalIgnoreCase));

   private void SetStatusMessage(string message)
   {
      if(_hasStickyErrorStatus)
      {
         return;
      }

      StatusMessage = message;
   }

   private void SetStickyErrorStatus(string message)
   {
      _hasStickyErrorStatus = true;
      StatusMessage = message;
   }

   private void ClearStickyErrorStatus()
   {
      _hasStickyErrorStatus = false;
   }

   public bool IsLoadingDrives
   {
      get => _isLoadingDrives;
      set
      {
         if(SetProperty(ref _isLoadingDrives, value))
         {
            OnPropertyChanged(nameof(CanStartTest));
            OnPropertyChanged(nameof(CanChangeDisk));
         }
      }
   }

   public bool IsTesting
   {
      get => _isTesting;
      set
      {
         if(SetProperty(ref _isTesting, value))
         {
            RebuildSpeedSeries();
            OnPropertyChanged(nameof(CanStartTest));
            OnPropertyChanged(nameof(CanChangeDisk));
            NotifyGaugeChanged();
         }
      }
   }

   public bool CanStartTest => !IsTesting && SelectedDrive != null && !IsLocked && !IsLoadingDrives;
   public bool CanChangeDisk => !IsTesting && !IsLoadingDrives;

   public CoreDriveInfo? SelectedDrive
   {
      get => _selectedDrive;
      set
      {
         if(SetProperty(ref _selectedDrive, value))
         {
            _borrowedSmartProvenance = null;
            _hasLiveSmartTemperature = false;
            SmartSourceInfo = L.Get("SurfaceTest.SmartSource.NotMeasured");
            OnPropertyChanged(nameof(SmartTemperatureText));
            // Update IsLocked when disk selection changes
            if(value != null)
            {
               _ = UpdateLockStatusAsync(value);
            }
            OnPropertyChanged(nameof(CanStartTest));
            OnPropertyChanged(nameof(SpeedXAxes));
         }
      }
   }

   private async Task UpdateLockStatusAsync(CoreDriveInfo drive)
   {
      try
      {
         var lockedDisks = await _settingsService.GetLockedDisksAsync();
         var isLocked = DiskChecker.Application.Services.DriveIdentityResolver.IsLockedByAny(lockedDisks, drive) || drive.IsSystemDisk;

         await Dispatcher.UIThread.InvokeAsync(() =>
         {
            IsLocked = isLocked;
            _selectedDiskService.SelectedDisk = drive;
            _selectedDiskService.SelectedDiskDisplayName = drive.Name;
            _selectedDiskService.IsSelectedDiskLocked = isLocked;

            if(!IsLoadingDrives)
            {
               var diskName = drive.Name ?? drive.Path;
               StatusMessage = isLocked
                      ? L.Get("SurfaceTest.Status.DiskSelected", diskName) + " (🔒)"
                      : L.Get("SurfaceTest.Status.DiskSelected", diskName);
            }
         });
      }
      catch(Exception ex)
      {
         await Dispatcher.UIThread.InvokeAsync(() =>
         {
            StatusMessage = L.Get("SurfaceTest.Status.Error", ex.Message);
         });
      }
   }

   public bool IsLocked
   {
      get => _isLocked;
      set
      {
         if(SetProperty(ref _isLocked, value))
         {
            OnPropertyChanged(nameof(CanStartTest));
            OnPropertyChanged(nameof(LockWarningText));
         }
      }
   }

   public string LockWarningText => IsLocked ? "⚠ Disk je zamknut" : "";


   private void NotifyGaugeChanged()
   {
      OnPropertyChanged(nameof(GaugeTitle));
      OnPropertyChanged(nameof(GaugeSubtitle));
      OnPropertyChanged(nameof(GaugeCurrentValue));
      OnPropertyChanged(nameof(GaugeMinValue));
      OnPropertyChanged(nameof(GaugeAverageValue));
      OnPropertyChanged(nameof(GaugeMaxValue));
      OnPropertyChanged(nameof(GaugeProgressPercent));
      OnPropertyChanged(nameof(GaugeScaleMaxValue));
      OnPropertyChanged(nameof(GaugeStatusText));
      OnPropertyChanged(nameof(GaugeHasErrors));
      OnPropertyChanged(nameof(GaugeIsOverheated));
      OnPropertyChanged(nameof(GaugeIsStalled));
   }

   public void OnNavigatedTo()
   {
      _ = ReloadChartAppearanceAsync();
      if(AvailableDrives.Count == 0)
      {
         _ = LoadDrivesAsync();
      }
      else if(SelectedDrive == null && AvailableDrives.Count > 0)
      {
         StatusMessage = L.Get("SurfaceTest.Status.DiskSelected", AvailableDrives[0].Name ?? AvailableDrives[0].Path);
      }
   }

   private async Task LoadDrivesAsync()
   {
      try
      {
         await Dispatcher.UIThread.InvokeAsync(() =>
         {
            IsLoadingDrives = true;
            StatusMessage = L.Get("SurfaceTest.Status.LoadingDisks");
            AvailableDrives.Clear();
         });

         var drives = await _diskCacheService.GetDrivesAsync().ConfigureAwait(false);
         var lockedDisks = await _settingsService.GetLockedDisksAsync().ConfigureAwait(false);

         await Dispatcher.UIThread.InvokeAsync(() =>
         {
            try
            {
               foreach(var d in drives)
                  AvailableDrives.Add(d);

               if(drives.Count == 0)
               {
                  StatusMessage = L.Get("SurfaceTest.Status.NoDisksFound");
                  IsLoadingDrives = false;
                  return;
               }

               // Prefer previously selected disk
               if(_selectedDiskService.SelectedDisk != null)
               {
                  var existing = drives.FirstOrDefault(d => d.Path == _selectedDiskService.SelectedDisk!.Path);
                  if(existing != null)
                  {
                     SelectedDrive = existing;
                     IsLocked = _selectedDiskService.IsSelectedDiskLocked;
                     StatusMessage = L.Get("SurfaceTest.Status.DiskSelected", SelectedDrive.Name ?? SelectedDrive.Path);
                     IsLoadingDrives = false;
                     return;
                  }
               }

               // Select first non-system disk
               var firstDisk = drives.FirstOrDefault(d => !d.IsSystemDisk) ?? drives[0];
               SelectedDrive = firstDisk;
               IsLocked = DiskChecker.Application.Services.DriveIdentityResolver.IsLockedByAny(lockedDisks, firstDisk) || firstDisk.IsSystemDisk;

               _selectedDiskService.SelectedDisk = firstDisk;
               _selectedDiskService.SelectedDiskDisplayName = firstDisk.Name;
               _selectedDiskService.IsSelectedDiskLocked = IsLocked;

               StatusMessage = L.Get("SurfaceTest.Status.DiskSelected", SelectedDrive?.Name ?? SelectedDrive?.Path ?? "?");
            }
            finally
            {
               IsLoadingDrives = false;
            }
         });
      }
      catch(Exception ex)
      {
         await Dispatcher.UIThread.InvokeAsync(() =>
         {
            StatusMessage = L.Get("SurfaceTest.Status.Error", ex.Message);
            IsLoadingDrives = false;
         });
      }
   }

   private DiskChecker.Core.Models.SanitizationTargetIdentity? ExpectedSanitizationTarget() =>
      _confirmedTarget is { } target
         ? new DiskChecker.Core.Models.SanitizationTargetIdentity(
            target.Path, target.Capacity, target.Serial, target.SerialFromSmart)
         : null;

   private void AddSpeedPoint(double speed, double dataPercent, TimeSpan? totalElapsed = null)
   {
      var phase = _currentPhase;

      if(Dispatcher.UIThread.CheckAccess())
      {
         AddSpeedPointCore(speed, dataPercent, phase, totalElapsed);
         return;
      }

      Dispatcher.UIThread.Post(() =>
      {
         if(_disposed) return;
         AddSpeedPointCore(speed, dataPercent, phase, totalElapsed);
      });
   }

   private void AddSpeedPointCore(double speed, double dataPercent, int phase, TimeSpan? totalElapsed = null)
   {
      var now = DateTime.UtcNow;
      var elapsed = totalElapsed ?? (now - _testStartTime);
      var xPosition = Math.Clamp(dataPercent, 0d, 100d);
      CurrentDataPercent = Math.Max(CurrentDataPercent, xPosition);

      // Legacy recent-speed indicator; not the source of the full-disk graph.
      SpeedHistory.Add(new SpeedDataPoint { Time = SpeedHistory.Count, Speed = speed });
      while(SpeedHistory.Count > 300)
         SpeedHistory.RemoveAt(0);

      var dataPoint = new SurfaceTestDataPoint(now, elapsed, speed, CurrentTemperature, phase, xPosition);
      var sample = new SpeedSample
      {
         Timestamp = now,
         SpeedMBps = speed,
         ProgressPercent = xPosition,
         BytesProcessed = (long)(xPosition / 100.0 * _currentPhaseTotalBytes),
         Elapsed = elapsed,
         Phase = phase == 0 ? "Write" : "Read",
         IsStalled = speed <= 0
      };

      if(phase == 0)
      {
         // A short recent window is still useful for time-based zoom.
         AppendCapped(WriteSpeedHistory, dataPoint);
         _writePhaseMaxElapsedSeconds = Math.Max(_writePhaseMaxElapsedSeconds, xPosition);
         var firstWriteSample = WriteSeriesValues.Count == 0;
         AppendRetainedPoint(_writeRetainedSamples, WriteSeriesValues, sample);
         if(firstWriteSample) NotifyChartLegendVisibility();
         TriggerSamplePulse(isWrite: true);
      }
      else
      {
         AppendCapped(ReadSpeedHistory, dataPoint);
         _readPhaseMaxElapsedSeconds = Math.Max(_readPhaseMaxElapsedSeconds, xPosition);
         var firstReadSample = ReadSeriesValues.Count == 0;
         AppendRetainedPoint(_readRetainedSamples, ReadSeriesValues, sample);
         if(firstReadSample) NotifyChartLegendVisibility();
         TriggerSamplePulse(isWrite: false);
      }

      if(CurrentTemperature > 0)
         AppendCapped(TemperatureHistory, new TemperatureDataPoint(now, elapsed, CurrentTemperature));

      // Statistics still process every measurement, not just retained extrema.
      UpdateStatisticsIncremental(speed, phase);
      UpdateXAxisLimits(100);
      OnPropertyChanged(nameof(ChartPointCount));
   }

   private static void AppendCapped<T>(ObservableCollection<T> collection, T item)
   {
      collection.Add(item);
      while(collection.Count > MaxGraphPoints)
         collection.RemoveAt(0);
   }

   private static void AppendRetainedPoint(
       ProgressSpeedSampleBuffer buffer,
       ObservableCollection<ObservablePoint> chart,
       SpeedSample sample)
   {
      buffer.Add(sample);
      // Only the newest progress bucket changes. Earlier buckets remain intact,
      // including the first point; no RemoveAt(0) or unbounded raw list.
      // Keep unchanged chart points alive instead of emitting remove/add
      // notifications for every sample in the active bucket.
      for(var i = buffer.ActiveStartIndex; i < buffer.Count; i++)
      {
         var retained = buffer.Samples[i];
         if(i >= chart.Count)
         {
            chart.Add(new ObservablePoint(retained.ProgressPercent, retained.SpeedMBps));
         }
         else if(chart[i].X != retained.ProgressPercent || chart[i].Y != retained.SpeedMBps)
         {
            chart[i] = new ObservablePoint(retained.ProgressPercent, retained.SpeedMBps);
         }
      }

      while(chart.Count > buffer.Count)
         chart.RemoveAt(chart.Count - 1);
   }

   private void TriggerSamplePulse(bool isWrite)
   {
      _samplePulseSequence++;
      IsWriteSamplePulseVisible = isWrite;
      IsReadSamplePulseVisible = !isWrite;
   }

   private void UpdateStatisticsIncremental(double speed, int phase)
   {
      CurrentSpeed = speed;
      _combinedSpeedSum += speed;
      _combinedSpeedSamples++;
      if (speed > 0 || _hasSeenNonZeroCombined)
      {
         _minSpeed = Math.Min(_minSpeed, speed);
         _hasSeenNonZeroCombined = true;
      }
      MaxSpeed = Math.Max(_maxSpeed, speed);
      AvgSpeed = _combinedSpeedSamples == 0 ? 0 : _combinedSpeedSum / _combinedSpeedSamples;

      if(phase == 0)
      {
         WriteCurrentSpeed = speed;
         _writeSpeedSum += speed;
         _writeSpeedSamples++;
         if (speed > 0 || _hasSeenNonZeroWrite)
         {
            _writeMinSpeed = Math.Min(_writeMinSpeed, speed);
            _hasSeenNonZeroWrite = true;
         }
         WriteMaxSpeed = Math.Max(_writeMaxSpeed, speed);
         WriteAvgSpeed = _writeSpeedSamples == 0 ? 0 : _writeSpeedSum / _writeSpeedSamples;
         OnPropertyChanged(nameof(WriteMinSpeed));
      }
      else
      {
         ReadCurrentSpeed = speed;
         _readSpeedSum += speed;
         _readSpeedSamples++;
         if (speed > 0 || _hasSeenNonZeroRead)
         {
            _readMinSpeed = Math.Min(_readMinSpeed, speed);
            _hasSeenNonZeroRead = true;
         }
         ReadMaxSpeed = Math.Max(_readMaxSpeed, speed);
         ReadAvgSpeed = _readSpeedSamples == 0 ? 0 : _readSpeedSum / _readSpeedSamples;
         OnPropertyChanged(nameof(ReadMinSpeed));
      }

      if(CurrentTemperature > 0)
      {
         _minTemperature = Math.Min(_minTemperature, CurrentTemperature);
         _maxTemperature = Math.Max(_maxTemperature, CurrentTemperature);
         OnPropertyChanged(nameof(MinTemperature));
         OnPropertyChanged(nameof(MaxTemperature));
      }

      var measuredMax = Math.Max(speed, Math.Max(_writeMaxSpeed, _readMaxSpeed));
      var displayMax = Math.Max(50d, Math.Ceiling(measuredMax * 1.1d / 10d) * 10d);
      if(Math.Abs(DisplayMaxSpeed - displayMax) > double.Epsilon)
      {
         DisplayMaxSpeed = displayMax;
         if(SpeedYAxes.Length > 0)
         {
            SpeedYAxes[0].MaxLimit = displayMax;
         }

         OnPropertyChanged(nameof(DisplayMaxSpeed));
      }

      OnPropertyChanged(nameof(MinSpeed));
      OnPropertyChanged(nameof(MaxSpeedLineY));
      OnPropertyChanged(nameof(MinSpeedLineY));
      OnPropertyChanged(nameof(AvgSpeedLineY));
   }

   private void UpdateXAxisLimits(double fallbackMaxPercent)
   {
      if(SpeedXAxes.Length == 0)
      {
         return;
      }

      var axis = SpeedXAxes[0];
      var maxObservedPercent = Math.Clamp(Math.Max(fallbackMaxPercent, CurrentDataPercent), 0d, 100d);
      double minLimit = 0d;
      double maxLimit = Math.Max(100d, maxObservedPercent);

      if(IsDataWindowZoomEnabled)
      {
         var windowPercent = ZoomWindowModeIndex == 0
             ? Math.Clamp((ZoomWindowGb * GbInBytes / Math.Max(_currentPhaseTotalBytes, 1L)) * 100d, 0.5d, 100d)
             : Math.Clamp(ZoomWindowPercent, 0.5d, 100d);

         minLimit = Math.Max(0d, CurrentDataPercent - windowPercent);
         maxLimit = Math.Min(100d, minLimit + windowPercent);

         if(maxLimit - minLimit < windowPercent)
         {
            minLimit = Math.Max(0d, maxLimit - windowPercent);
         }
      }

      axis.MinLimit = minLimit;
      axis.MaxLimit = maxLimit;
      OnPropertyChanged(nameof(SpeedXAxes));
   }

   private void ResetTestState()
   {
      CloseTelemetryArchive(discardReference: true);
      // Never delete an unconfirmed recovery snapshot. A new physical
      // attempt always receives a fresh RunId and separate journal file.
      _recoveryJournal = null;
      _telemetryArchiveWarning = null;
      ClearStickyErrorStatus();
      SpeedHistory.Clear();
      WriteSpeedHistory.Clear();
      ReadSpeedHistory.Clear();
      TemperatureHistory.Clear();
      WriteSeriesValues.Clear();
      ReadSeriesValues.Clear();

      WriteProgress = 0;
      VerifyProgress = 0;
      SetWriteTransferredData(0, SelectedDrive?.TotalSize ?? 0);
      SetReadTransferredData(0, SelectedDrive?.TotalSize ?? 0);
      CurrentSpeed = 0;
      _minSpeed = double.MaxValue;
      _maxSpeed = 0;
      _avgSpeed = 0;
      _combinedSpeedSum = 0;
      _combinedSpeedSamples = 0;

      WriteCurrentSpeed = 0;
      _writeMinSpeed = double.MaxValue;
      _writeMaxSpeed = 0;
      _writeAvgSpeed = 0;
      _writeSpeedSum = 0;
      _writeSpeedSamples = 0;

      ReadCurrentSpeed = 0;
      _readMinSpeed = double.MaxValue;
      _readMaxSpeed = 0;
      _readAvgSpeed = 0;
      _readSpeedSum = 0;
      _readSpeedSamples = 0;

      _hasSeenNonZeroWrite = false;
      _hasSeenNonZeroRead = false;
      _hasSeenNonZeroCombined = false;

      // Temperature will be set from SMART data when test starts (see StartTestAsync)
      CurrentTemperature = 35;
      _minTemperature = int.MaxValue;
      _maxTemperature = 0;
      ErrorCount = 0;
      TimeRemaining = "00:00:00";
      CurrentDataPercent = 0;
      DisplayMaxSpeed = 50;
      _currentPhase = 0;
      RebuildSpeedSeries();
      NotifyGaugeChanged();
      _currentPhaseTotalBytes = Math.Max(SelectedDrive?.TotalSize ?? 0L, 1L);
      _testStartTime = DateTime.UtcNow;
      _phaseStartedAtUtc = _testStartTime;
      _writePhaseMaxElapsedSeconds = 0;
      _readPhaseMaxElapsedSeconds = 0;

      _writeRetainedSamples.Clear();
      _readRetainedSamples.Clear();
      _samplePulseSequence = 0;
      IsWriteSamplePulseVisible = false;
      IsReadSamplePulseVisible = false;

      if(SpeedYAxes.Length > 0)
      {
         SpeedYAxes[0].MaxLimit = DisplayMaxSpeed;
      }

      UpdateXAxisLimits(100);
      OnPropertyChanged(nameof(MinSpeed));
      OnPropertyChanged(nameof(MaxTemperature));
      OnPropertyChanged(nameof(MinTemperature));
      OnPropertyChanged(nameof(WriteMinSpeed));
      OnPropertyChanged(nameof(ReadMinSpeed));
      OnPropertyChanged(nameof(DisplayMaxSpeed));
      OnPropertyChanged(nameof(ChartPointCount));
      OnPropertyChanged(nameof(MaxSpeedLineY));
      OnPropertyChanged(nameof(MinSpeedLineY));
      OnPropertyChanged(nameof(AvgSpeedLineY));
   }

   [RelayCommand]
   private async Task StartTestAsync()
   {
      if(SelectedDrive == null || IsTesting || IsLoadingDrives || IsLocked)
      {
         return;
      }

      var profile = TestProfiles.FirstOrDefault(p => p.IsSelected);
      if(profile == null)
      {
         SetStatusMessage(L.Get("SurfaceTest.Status.NoProfile"));
         return;
      }

      if(profile.IsDestructive)
      {
         _confirmedTarget = DestructiveTargetIdentity.Capture(SelectedDrive);
         var confirmed = await _dialogService.ShowDangerConfirmationAsync(
            L.Get("SurfaceTest.Dialog.SanitizeConfirm"),
            string.Format(L.Get("SurfaceTest.Dialog.SanitizeConfirmMessage"), profile.Name, SelectedDrive.Name ?? SelectedDrive.Path));
         if(!confirmed)
         {
            SetStatusMessage(L.Get("SurfaceTest.Status.SanitizeCancelled"));
            return;
         }

         var pauseInput = await _dialogService.ShowPromptAsync(
            L.Get("SurfaceTest.Pacing.Title"),
            L.Get("SurfaceTest.Pacing.Question"), "0");
         if(pauseInput is null)
         {
            SetStatusMessage(L.Get("SurfaceTest.Status.SanitizeCancelled"));
            return;
         }
         if(!int.TryParse(pauseInput, out _sanitizationWritePauseSeconds) ||
            _sanitizationWritePauseSeconds is < 0 or > 60)
         {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("SurfaceTest.Pacing.Invalid"));
            return;
         }

         // Persistence must be proven before writing hundreds of gigabytes.
         // The SQL probe only writes inside a rolled-back transaction.
         var databaseReady = await _cardTestService.CheckDatabaseWriteReadyAsync();
         if(!databaseReady.IsReady)
         {
            var message = L.Get("SurfaceTest.Preflight.DatabaseFailed", databaseReady.Detail);
            SetStickyErrorStatus(message);
            await _dialogService.ShowErrorAsync(L.Get("SurfaceTest.Preflight.Title"), message);
            return;
         }

         // Inspect the same directory that DiskTelemetryArchive will use.
         // Pending data may be from another active instance: never auto-delete.
         var telemetryReady = DiskTelemetryArchive.InspectStorage();
         if(!telemetryReady.IsWritable)
         {
            var message = L.Get("SurfaceTest.Preflight.TelemetryFailed",
                telemetryReady.DirectoryPath, telemetryReady.Failure ?? "unknown error");
            SetStickyErrorStatus(message);
            await _dialogService.ShowErrorAsync(L.Get("SurfaceTest.Preflight.Title"), message);
            return;
         }
         if(telemetryReady.PendingCount > 0)
         {
            await _dialogService.ShowWarningAsync(
                L.Get("SurfaceTest.Preflight.Title"),
                L.Get("SurfaceTest.Preflight.Pending",
                    telemetryReady.PendingCount,
                    telemetryReady.OlderThanOneDayCount,
                    telemetryReady.DirectoryPath));
         }
      }

      _testCancellation?.Dispose();
      _testCancellation = new CancellationTokenSource();
      var cancellationToken = _testCancellation.Token;

      ResetTestState();
      CurrentPhase = profile.IsDestructive ? 0 : 1;
      await ReloadChartAppearanceAsync();
      _borrowedSmartProvenance = null;
      _hasLiveSmartTemperature = false;
      SmartSourceInfo = L.Get("SurfaceTest.SmartSource.NotMeasured");
      OnPropertyChanged(nameof(SmartTemperatureText));
      IsTesting = true;
      SetStatusMessage(profile.IsDestructive ? L.Get("Sanitize.Starting") : L.Get("SurfaceTest.Starting"));

      try
      {
         var smartSnapshot = await CaptureSmartSnapshotAsync(cancellationToken);
         if(smartSnapshot != null)
         {
            SmartSourceInfo = L.Get("SurfaceTest.SmartSource.Live");
            _hasLiveSmartTemperature = smartSnapshot.Temperature is > 0;
         }
         else if(SelectedDrive != null)
         {
            SmartSourceInfo = L.Get("SurfaceTest.SmartSource.Unavailable");
            // Explicit opt-in: capacity alone DOES NOT prove device identity.
            var recent = await _cardTestService.FindLatestReusableSmartAsync(SelectedDrive, cancellationToken);
            if(recent != null)
            {
               var prompt = string.Format(L.Get("SurfaceTest.SmartSource.Confirm"),
                   recent.SourceModel, recent.SourceSerial ?? "?",
                   recent.MeasuredAtUtc.ToLocalTime().ToString("g"),
                   recent.CapacityBytes, SelectedDrive.Name ?? SelectedDrive.Path) +
                   (recent.ConflictingSerial
                       ? "\n\n" + string.Format(L.Get("SurfaceTest.SmartSource.SerialConflict"),
                           SelectedDrive.SerialNumber ?? "?")
                       : "");
               var accepted = await _dialogService.ShowConfirmationAsync(
                   L.Get("SurfaceTest.SmartSource.ConfirmTitle"), prompt);
               cancellationToken.ThrowIfCancellationRequested();
               if(accepted)
               {
                  smartSnapshot = recent.Data;
                  _borrowedSmartProvenance = $"SMART PREVZATO (rucne potvrzeno): source-session={recent.SourceSessionId}, source-card={recent.SourceDiskCardId}, measured-utc={recent.MeasuredAtUtc:O}, source-model={recent.SourceModel}, source-serial={recent.SourceSerial ?? "?"}, capacity={recent.CapacityBytes} B; nejde o aktualni SMART mereni";
                  SmartSourceInfo = string.Format(L.Get("SurfaceTest.SmartSource.Borrowed"),
                      recent.MeasuredAtUtc.ToLocalTime().ToString("g"), recent.SourceModel);
               }
            }
         }

         // Never present an old SMART temperature as current telemetry.
         if(_hasLiveSmartTemperature && smartSnapshot?.Temperature > 0)
         {
            CurrentTemperature = smartSnapshot.Temperature.Value;
            _minTemperature = smartSnapshot.Temperature.Value;
            _maxTemperature = smartSnapshot.Temperature.Value;
            NotifyGaugeChanged();
         }
         OnPropertyChanged(nameof(SmartTemperatureText));

         if(profile.IsDestructive)
         {
            var sanitizationOutcome = await RunSanitizationAsync(smartSnapshot, cancellationToken);
            var result = sanitizationOutcome.result;
            var successMessage = sanitizationOutcome.successMessage;
            var errorContext = sanitizationOutcome.errorContext;
            // The saved session and certificate are separate durability stages.
            var sessionPersisted = sanitizationOutcome.sessionPersisted;
            // Capture final temperature after sanitization
            await RefreshTemperatureAsync();

            // A finished disk operation is NOT proof that its test card was saved.
            if(result?.Success == true && !string.IsNullOrWhiteSpace(errorContext))
            {
               var issue = L.Get(
                  SanitizationSaveDiagnostics.FailureStatusKey(sessionPersisted),
                  errorContext);
               // A completed SQLite session must never be misrepresented
               // as lost merely because its certificate or PDF failed.
               if(sessionPersisted)
                  await _dialogService.ShowWarningAsync(L.Get("SurfaceTest.Status.SanitizeCompleted"), issue);
               else
                  await _dialogService.ShowErrorAsync(L.Get("SurfaceTest.Status.SanitizeCompleted"), issue);
            }
            else if(result?.Success == true && !string.IsNullOrWhiteSpace(successMessage))
            {
               await _dialogService.ShowSuccessAsync(L.Get("SurfaceTest.Status.SanitizeCompleted"), successMessage);

               // The verified, persisted test remains complete whether the user
               // elects to prepare a new filesystem or leaves the disk blank.
               var prepared = await PostTestPartitionPreparation.OfferAsync(
                   _dialogService, _sanitizationService,
                   SelectedDrive!.Path, SelectedDrive.Name ?? SelectedDrive.Path, cancellationToken,
                   VerifyConfirmedTargetAsync, ExpectedSanitizationTarget());
               if(prepared?.Success == true)
                  SetStatusMessage($"GPT / {prepared.FileSystem} (SCCM) byl vytvořen.");
               else if(prepared is { Success: false })
                  await _dialogService.ShowWarningAsync("Příprava disku",
                      prepared.ErrorMessage ?? "Formátování se nezdařilo.");
            }
            else if(result?.Success == false)
            {
               await _dialogService.ShowErrorAsync(L.Get("SurfaceTest.Status.SanitizeError"), errorContext ?? result.ErrorMessage ?? L.Get("SurfaceTest.Status.SanitizeFailed"));
            }
         }
         else
         {
            await RunTestAsync(smartSnapshot, cancellationToken);
            // Capture final temperature after test
            await RefreshTemperatureAsync();
         }
      }
      catch(OperationCanceledException)
      {
         SetStatusMessage(L.Get("SurfaceTest.Status.TestCancelled"));
      }
      catch(InvalidOperationException ex)
      {
         SetStickyErrorStatus($"Chyba testu: {ex.Message}");
         await _dialogService.ShowErrorAsync(L.Get("Common.Error"), ex.Message);
      }
      catch(IOException ex)
      {
         SetStickyErrorStatus($"Chyba testu: {ex.Message}");
         await _dialogService.ShowErrorAsync(L.Get("Common.Error"), ex.Message);
      }
      finally
      {
         CloseTelemetryArchive(discardReference: true);
         IsTesting = false;
         CurrentSpeed = 0;
         IsWriteSamplePulseVisible = false;
         IsReadSamplePulseVisible = false;
         _testCancellation?.Dispose();
         _testCancellation = null;
         UpdateXAxisLimits(Math.Max(CurrentDataPercent, 100));
         OnPropertyChanged(nameof(CanStartTest));
      }
   }

   private async Task<(SanitizationResult? result, string? successMessage, string? errorContext, bool sessionPersisted)> RunSanitizationAsync(SmartaData? smartSnapshot, CancellationToken cancellationToken)
   {
      if(SelectedDrive == null) return (null, null, null, false);

      // A durable recovery header MUST exist before destructive raw I/O.
      // Failure here prevents the drive being overwritten without a
      // companion recovery record.
      _recoveryJournal = new LongTestRecoveryJournal(SelectedDrive);

      // Record every sample on local storage independently of the UI sampling
      // budget. The 20-record blocks keep RAM constant and support later zoom.
      try
      {
         _telemetryArchive = new DiskTelemetryArchive();
         _recoveryJournal.AttachTelemetryPath(_telemetryArchive.PendingFilePath);
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
      {
         _telemetryArchiveWarning = ex.Message;
         CloseTelemetryArchive(discardReference: true);
      }

      var progress = new CallbackProgress<SanitizationProgress>(p =>
      {
         if (p.RecoveryState != SanitizationRecoveryState.None)
         {
            Dispatcher.UIThread.Post(() =>
            {
               if (_disposed || !IsTesting) return;
               StatusMessage = L.Get("DestructiveTest.Recovery." + p.RecoveryState);
               TimeRemaining = "—";
            });
            return;
         }
         if(cancellationToken.IsCancellationRequested)
         {
            return;
         }

         if (_recoveryJournal != null && (p.IsWritePhase || p.IsReadVerifyPhase))
         {
            try
            {
               _recoveryJournal.Checkpoint(
                   p.IsWritePhase ? "Write" : "ReadVerify",
                   p.BytesProcessed, p.TotalBytes, p.ProgressPercent, p.Errors);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
               // The last successfully replaced checkpoint remains on disk.
               // Never let telemetry filesystem errors change raw I/O behavior.
               _telemetryArchiveWarning = "Recovery checkpoint: " + ex.Message;
            }
         }

         if(_telemetryArchive != null && (p.IsWritePhase || p.IsReadVerifyPhase))
         {
            try
            {
               _telemetryArchive.Append(new SpeedSample
               {
                  Timestamp = DateTime.UtcNow,
                  Elapsed = p.TotalElapsed,
                  ProgressPercent = p.ProgressPercent,
                  BytesProcessed = p.BytesProcessed,
                  SpeedMBps = p.CurrentSpeedMBps,
                  IsStalled = p.IsStalled,
                  Phase = p.IsWritePhase ? "Write" : "Read"
               });
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
               _telemetryArchiveWarning = ex.Message;
               CloseTelemetryArchive(discardReference: true);
            }
         }

         void ApplyProgress()
         {
            var isWritePhase = p.IsWritePhase;
            var isReadVerifyPhase = p.IsReadVerifyPhase;

            // Only measured I/O samples may move the recorded-data cursor.
            CurrentPhase = isWritePhase ? 0 : isReadVerifyPhase ? 1 : CurrentPhase;

            // Update phase-specific progress bars
            if(isWritePhase)
            {
               WriteProgress = p.ProgressPercent; // 0-100% of write phase
               VerifyProgress = 0;
               SetWriteTransferredData(p.BytesProcessed, p.TotalBytes);
            }
            else if(isReadVerifyPhase)
            {
               WriteProgress = 100; // Write is complete
               VerifyProgress = p.ProgressPercent; // 0-100% of verify phase
               SetReadTransferredData(p.BytesProcessed, p.TotalBytes);
            }

            if(!string.IsNullOrWhiteSpace(p.StatusDetail))
            {
               StatusMessage = p.StatusDetail;
            }

            if(isWritePhase || isReadVerifyPhase)
            {
               var phaseProgress = p.ProgressPercent;
               CurrentSpeed = p.CurrentSpeedMBps;
               ErrorCount = p.Errors;
               AddSpeedPoint(p.CurrentSpeedMBps, phaseProgress, p.TotalElapsed);
               if(p.EstimatedTimeRemaining.HasValue)
               {
                  TimeRemaining = p.EstimatedTimeRemaining.Value.ToString(@"hh\:mm\:ss");
               }
            }
            else
            {
               ErrorCount = p.Errors;
            }
         }

         if(Dispatcher.UIThread.CheckAccess())
         {
            ApplyProgress();
            return;
         }

         Dispatcher.UIThread.Post(() =>
         {
            if(_disposed) return;
            ApplyProgress();
         });
      });

      // Note: Sanitization cannot be safely cancelled once started
      // We check cancellation before starting but the operation itself runs to completion
      cancellationToken.ThrowIfCancellationRequested();

      var drivePath = SelectedDrive.Path;
      await VerifyConfirmedTargetAsync(drivePath, cancellationToken);
      var driveSize = _confirmedTarget!.Capacity;
      var pacing = SanitizationWritePacing.FromSeconds(_sanitizationWritePauseSeconds);
      SanitizationResult result;
      try
      {
         result = await Task.Run(() => pacing is null
             ? _sanitizationService.SanitizeDiskAsync(
                 drivePath, driveSize, false, false, "SCCM", progress, cancellationToken, ExpectedSanitizationTarget())
             : _sanitizationService.SanitizeDiskPacedAsync(
                 drivePath, driveSize, false, false, "SCCM", pacing, progress, cancellationToken, ExpectedSanitizationTarget()),
             cancellationToken);
      }
      catch(Exception ex)
      {
         try
         {
            _recoveryJournal?.RecordFailure(ex.Message, ex is OperationCanceledException);
         }
         catch(Exception recoveryError) when(recoveryError is IOException or UnauthorizedAccessException)
         {
            _telemetryArchiveWarning = recoveryError.Message;
         }
         throw;
      }
      CloseTelemetryArchive(discardReference: false); // Flush the last partial block, without losing the physical result.

      SmartaData? smartAfterSnapshot = null;
      if(result.Success)
      {
         try
         {
            smartAfterSnapshot = await _smartCheckService.GetSmartaDataWithRetryAsync(SelectedDrive, cancellationToken: cancellationToken);
            result.SmartAfter = smartAfterSnapshot;
         }
         catch(InvalidOperationException)
         {
            // SMART po testu je nepovinný doplněk hodnocení.
         }
      }

      // Check if user cancelled during operation
      if(cancellationToken.IsCancellationRequested)
      {
         try { _recoveryJournal?.RecordFailure("Cancelled after raw disk operation", cancelled: true); }
         catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
         { _telemetryArchiveWarning = ex.Message; }
         SetStatusMessage(L.Get("SurfaceTest.Status.SanitizeCancelledPartial"));
         cancellationToken.ThrowIfCancellationRequested();
      }

      // Save an ACTUAL terminal result, SMART and bounded graph data before
      // trying the database. This makes completed-but-unsaved tests distinct
      // from interrupted ones. The existing binary archive remains intact.
      try
      {
         var writeRecovery = await CaptureSanitizationSamplesAsync(_writeRetainedSamples);
         var readRecovery = await CaptureSanitizationSamplesAsync(_readRetainedSamples);
         _recoveryJournal?.FinishSanitization(result, writeRecovery, readRecovery,
             smartSnapshot, smartAfterSnapshot, _borrowedSmartProvenance);
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
      {
         _telemetryArchiveWarning = "Recovery finalization: " + ex.Message;
      }

      if(result.Success)
      {
         // Calculate test duration
         var duration = result.Duration;
         
           var completedMsg = L.Get("SurfaceTest.Status.Completed", result.WriteSpeedMBps.ToString("F1"), result.ReadSpeedMBps.ToString("F1"));
           StatusMessage = completedMsg;
           SetStatusMessage(completedMsg);

            var usbWarning = GetUsbBottleneckWarning(result);

            // Save to disk card
            string? errorContext = null;
            string? emailWarning = null;
            var sessionPersisted = false;
            try
            {
               var card = await _cardTestService.GetOrCreateCardAsync(SelectedDrive!, _borrowedSmartProvenance == null ? smartSnapshot : null, cancellationToken);

               // A bounded progress-bucket snapshot (<= 2,000 points per phase)
               // retains the entire disk and the worst speed dips.
               var writeSamples = await CaptureSanitizationSamplesAsync(_writeRetainedSamples);
               var readSamples = await CaptureSanitizationSamplesAsync(_readRetainedSamples);

               var savedSession = await _cardTestService.SaveSanitizationAsync(card, result, writeSamples, readSamples, smartSnapshot, smartAfterSnapshot, _borrowedSmartProvenance, _recoveryJournal?.RunId, cancellationToken);
               // SaveSanitizationAsync commits the session *before* optional
               // certificate/PDF creation. Retain this truth if a later step fails.
               sessionPersisted = true;
               RecordRecoveryDatabaseSaved(savedSession.SessionId);
               CommitTelemetryArchive(savedSession.SessionId);

               // Persist a real certificate and its PDF using the same renderer
               // as the other DiskChecker tests, before offering any reformat.
               var certificate = await _certificateGenerator.GenerateCertificateAsync(savedSession, card);
               certificate.TestSessionId = savedSession.Id;
               certificate = await _diskCardRepository.CreateCertificateAsync(certificate);
               var pdfPath = await _certificateGenerator.GeneratePdfAsync(certificate);

               // A recovery checkpoint is removed only after an independent
               // query proves BOTH the session and certificate are in the DB,
               // and after its PDF exists on disk.
               if (!string.IsNullOrWhiteSpace(pdfPath) && System.IO.File.Exists(pdfPath) &&
                   await _cardTestService.IsRecoveryRunDurableAsync(
                       savedSession.SessionId, certificate.Id, cancellationToken))
                  CompleteAndCleanupRecovery(savedSession.SessionId,
                      certificate.Id, pdfPath);

               // Send the saved PDF exactly once, independently of disk persistence.
               // A failed SMTP transaction must not mark sanitization as unsaved.
               try
               {
                  await _notificationService.SendStoredCertificateIfConfiguredAsync(
                     certificate, pdfPath, CancellationToken.None);
               }
               catch (OperationCanceledException)
               {
                  emailWarning = L.Get("Notification.CertificateSendCancelled");
               }
               catch (Exception ex)
               {
                  emailWarning = L.Get("SurfaceTest.Status.EmailDeliveryFailed") + ": " + ex.Message;
               }

               StatusMessage = L.Get("SurfaceTest.Status.SanitizeSaved", card.ModelName, (writeSamples.Count + readSamples.Count).ToString());
               SetStatusMessage(L.Get("SurfaceTest.Status.SanitizeSavedSimple", card.ModelName));
             }
             catch (Exception ex)
             {
               // Error 13 can affect the configured SQLite DB volume, a
               // journal/temp volume, or a SQLite quota; the sanitized HDD
               // need not be involved. Never expose connection credentials.
               var storage = (_settingsService as SettingsService)?
                  .StartupDatabaseStorageSettings;
               errorContext = SanitizationSaveDiagnostics.Describe(ex, storage);
               var errorStatus = L.Get(
                  SanitizationSaveDiagnostics.FailureStatusKey(sessionPersisted),
                  errorContext);
               StatusMessage = errorStatus;
               SetStickyErrorStatus(errorStatus);
             }

         // Build success message but don't show dialog yet
         var successMessage =
             L.Get("SurfaceTest.Status.SanitizeSuccess");
         if (!string.IsNullOrWhiteSpace(emailWarning))
            successMessage += Environment.NewLine + emailWarning;
         if (!string.IsNullOrWhiteSpace(_telemetryArchiveWarning))
         {
            var warning = $"⚠ Detailní telemetrie nebyla kompletně uložena: {_telemetryArchiveWarning}";
            successMessage += Environment.NewLine + warning;
            StatusMessage = warning;
         }













         return (result, successMessage, errorContext, sessionPersisted);
      }
      else
      {
         var errorMsg = result.ErrorMessage ?? "Unknown error";
         StatusMessage = L.Get("SurfaceTest.Status.TestError", errorMsg);
         var detail = result.ErrorDetails.FirstOrDefault();
         var message = detail != null
             ? $"Chyba ({detail.Phase}/{detail.ErrorCode}): {detail.Message}"
             : L.Get("SurfaceTest.Status.TestError", errorMsg);

         if (detail != null && !string.IsNullOrWhiteSpace(detail.Details))
         {
             message = $"{message} | Detail: {detail.Details}";
         }

         string? errorContext = null;
         try
         {
            var card = await _cardTestService.GetOrCreateCardAsync(SelectedDrive!, _borrowedSmartProvenance == null ? smartSnapshot : null, cancellationToken);
            var writeSamples = await CaptureSanitizationSamplesAsync(_writeRetainedSamples);
            var readSamples = await CaptureSanitizationSamplesAsync(_readRetainedSamples);
            var session = await _cardTestService.SaveSanitizationAsync(card, result, writeSamples, readSamples, smartSnapshot, null, _borrowedSmartProvenance, _recoveryJournal?.RunId, cancellationToken);
            RecordRecoveryDatabaseSaved(session.SessionId);
            CommitTelemetryArchive(session.SessionId);
            // Failed/cancelled sanitizations do not need success certificates;
            // retain the recovery file unless the exact failure record is DB durable.
            if(await _cardTestService.IsRecoveryRunDurableAsync(session.SessionId, null, cancellationToken))
               CompleteAndCleanupRecovery(session.SessionId);
            _selectedDiskService.SelectedDisk = SelectedDrive;
            _selectedDiskService.SelectedDiskDisplayName = SelectedDrive.Name;
            _selectedDiskService.SelectedTestSessionId = session.Id;
         }
         catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or IOException)
         {
            errorContext = ex is DbUpdateException db ? db.InnerException?.Message ?? db.Message : ex.Message;
            SetStickyErrorStatus($"{message} | Výsledek selhání se nepodařilo uložit: {errorContext}");
            return (result, null, errorContext, false);
         }

         SetStickyErrorStatus(message);
         return (result, null, errorContext, false);
      }
   }

   private void RecordRecoveryDatabaseSaved(Guid sessionGuid)
   {
      if (_recoveryJournal == null) return;
      try
      {
         _recoveryJournal.MarkDatabaseSaved(sessionGuid);
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException)
      {
         _telemetryArchiveWarning = "Recovery database receipt: " + ex.Message;
      }
   }

   private void CompleteAndCleanupRecovery(Guid sessionGuid,
       int? certificateId = null, string? pdfPath = null)
   {
      if (_recoveryJournal == null) return;
      try
      {
         // Keep the recovery record if high-resolution binary telemetry is
         // still pending; DB samples alone cannot replace its zoom data.
         if (_recoveryJournal.RequiresTelemetryConfirmation &&
             !DiskTelemetryArchive.Exists(sessionGuid))
         {
            _telemetryArchiveWarning = "Pending telemetry needs reconciliation.";
            return;
         }
         _recoveryJournal.MarkArtifactsSaved(certificateId, pdfPath);
         // Caller already independently queried the authoritative DB.
         _recoveryJournal.DeleteAfterVerification(id => id == sessionGuid);
         _recoveryJournal = null;
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException)
      {
         _telemetryArchiveWarning = "Recovery retention: " + ex.Message;
      }
   }

   private void CommitTelemetryArchive(Guid sessionGuid)
   {
      if (_telemetryArchive == null) return;
      try
      {
         _telemetryArchive.Complete(sessionGuid);
         _telemetryArchive = null;
      }
      catch (Exception ex) when(ex is IOException or UnauthorizedAccessException)
      {
         _telemetryArchiveWarning = ex.Message;
      }
   }

   private void CloseTelemetryArchive(bool discardReference)
   {
      var archive = _telemetryArchive;
      if (archive == null) return;
      try { archive.Dispose(); }
      catch (Exception ex) when(ex is IOException or UnauthorizedAccessException)
      {
         _telemetryArchiveWarning = ex.Message;
         discardReference = true;
      }
      finally
      {
         if (discardReference)
            _telemetryArchive = null;
      }
   }

   private async Task<List<SpeedSample>> CaptureSanitizationSamplesAsync(ProgressSpeedSampleBuffer source)
   {
      return await Dispatcher.UIThread.InvokeAsync(() =>
      {
         var persisted = new ProgressSpeedSampleBuffer(PersistedProgressBuckets);
         foreach(var sample in source.Samples)
            persisted.Add(sample);
         return persisted.Samples.ToList();
      });
   }

   /// <summary>Real read-only I/O, never a simulated or destructive test.</summary>
   private async Task RunTestAsync(SmartaData? smartSnapshot, CancellationToken cancellationToken)
   {
      var drive = SelectedDrive ?? throw new InvalidOperationException(L.Get("SurfaceTest.Error.NoDiskSelected"));
      var profile = TestProfiles.FirstOrDefault(p => p.IsSelected);
      long requestedBytes = profile?.Key switch
      {
         "Quick100MB" => Math.Min(drive.TotalSize, 100L * 1024 * 1024),
         "Full1GB" => Math.Min(drive.TotalSize, 1024L * 1024 * 1024),
         "FullRead" => drive.TotalSize,
         _ => throw new InvalidOperationException("Unsupported surface test profile.")
      };
      if(requestedBytes <= 0)
         throw new InvalidOperationException("Disk size must be positive.");

      CurrentPhase = 1;
      _currentPhaseTotalBytes = requestedBytes;
      WriteProgress = 0;
      VerifyProgress = 0;
      SetWriteTransferredData(0, 0);
      SetReadTransferredData(0, requestedBytes);
      StatusMessage = L.Get("SurfaceTest.Status.Reading");

      var scanProgress = new CallbackProgress<SurfaceTestProgress>(p =>
      {
         if(cancellationToken.IsCancellationRequested) return;
         void Apply()
         {
            if(_disposed || !IsTesting) return;
            CurrentPhase = 1;
            VerifyProgress = p.PercentComplete;
            SetReadTransferredData(p.BytesProcessed, requestedBytes);
            CurrentSpeed = p.CurrentThroughputMbps;
            AddSpeedPoint(p.CurrentThroughputMbps, p.PercentComplete, p.TotalElapsed);
            if(p.TotalElapsed is { } elapsed && p.PercentComplete > 0)
            {
               double remainingSeconds = elapsed.TotalSeconds * (100d - p.PercentComplete) / p.PercentComplete;
               TimeRemaining = TimeSpan.FromSeconds(Math.Max(0, remainingSeconds)).ToString(@"hh\:mm\:ss");
            }
         }
         if(Dispatcher.UIThread.CheckAccess()) Apply();
         else Dispatcher.UIThread.Post(Apply);
      });

      var result = await SurfaceReadScanner.ScanAsync(
          drive.Path, drive.TotalSize, requestedBytes, scanProgress, cancellationToken);
      result.DriveModel = drive.Name ?? drive.Model;
      result.DriveSerialNumber = drive.SerialNumber;
      result.DriveInterface = drive.BusType.ToString();
      result.CurrentTemperatureCelsius = _hasLiveSmartTemperature ? CurrentTemperature : null;
      result.PowerOnHours = smartSnapshot?.PowerOnHours;
      result.ReallocatedSectors = smartSnapshot?.ReallocatedSectorCount;

      CurrentPhase = 1;
      VerifyProgress = result.TotalBytesTested * 100d / requestedBytes;
      SetReadTransferredData(result.TotalBytesTested, requestedBytes);
      ErrorCount = result.ErrorCount;

      try
      {
         var card = await _cardTestService.GetOrCreateCardAsync(drive,
             _borrowedSmartProvenance == null ? smartSnapshot : null, cancellationToken);
         var session = await _cardTestService.SaveSurfaceTestAsync(
             card, result, smartSnapshot, _borrowedSmartProvenance, cancellationToken);
         // A completed scan with errors still deserves a real certificate
         // describing that result. Incomplete scans are not completed tests.
         var emailWarning = result.TotalBytesTested == requestedBytes
             ? await TrySendCompletionEmailAsync(result, card, session, cancellationToken)
             : null;
         if(result.ErrorCount == 0 && result.TotalBytesTested == requestedBytes)
         {
            StatusMessage = L.Get("SurfaceTest.Status.TestCompletedAvg", result.AverageSpeedMbps.ToString("F1"));
            await _dialogService.ShowSuccessAsync(L.Get("SurfaceTest.Status.TestCompleted"),
                L.Get("SurfaceTest.Status.TestSuccess") +
                (emailWarning is null ? "" : "\n\n" + emailWarning));
         }
         else
         {
            SetStickyErrorStatus(result.Notes ?? "Incomplete read-only scan.");
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), StatusMessage +
                (emailWarning is null ? "" : "\n\n" + emailWarning));
         }
      }
      catch(OperationCanceledException) { throw; }
      catch(Exception ex) when(ex is IOException or InvalidOperationException or Microsoft.EntityFrameworkCore.DbUpdateException)
      {
         SetStickyErrorStatus("Test proběhl, ale výsledek se nepodařilo uložit: " + ex.Message);
         await _dialogService.ShowErrorAsync(L.Get("Common.Error"), StatusMessage);
      }
   }

   /// <summary>
   /// Sends the real PDF certificate of a completed, persisted disk test.
   /// Mail failures are reported separately from disk-test persistence errors.
   /// </summary>
   private async Task<string?> TrySendCompletionEmailAsync(
       SurfaceTestResult result, DiskCard card, TestSession session,
       CancellationToken cancellationToken)
   {
      try
      {
         var recipient = await _settingsService.GetReportRecipientEmailAsync();
         if(string.IsNullOrWhiteSpace(recipient))
            return null; // No explicit recipient: no unsolicited email.

         var certificate = await _certificateGenerator.GenerateCertificateAsync(session, card);
         string? persistWarning = null;
         try
         {
            await _diskCardRepository.CreateCertificateAsync(certificate);
         }
         catch(Exception ex) when(ex is not OperationCanceledException)
         {
            persistWarning = L.Get("SurfaceTest.Status.CertificateSaveFailed") + ": " + ex.Message;
         }

         var pdfPath = await _certificateGenerator.GeneratePdfAsync(certificate);
         if(!File.Exists(pdfPath))
            return L.Get("SurfaceTest.Status.CertificateNotFound");
         var bytes = await File.ReadAllBytesAsync(pdfPath, cancellationToken);
         await _notificationService.SendTestCompletionWithReportAsync(
             result, recipient, bytes, card.ModelName, certificate,
             Path.GetFileName(pdfPath), cancellationToken);
         return persistWarning;
      }
      catch(OperationCanceledException)
      {
         return L.Get("Notification.CertificateSendCancelled");
      }
      catch(Exception ex)
      {
         // A failed SMTP request must never be called a failed disk test.
         return L.Get("SurfaceTest.Status.EmailDeliveryFailed") + ": " + ex.Message;
      }
   }

   /// <summary>
   /// Načte SMART snapshot před spuštěním testu pro správnou identitu disku a hodnocení.
   /// </summary>
   private async Task<SmartaData?> CaptureSmartSnapshotAsync(CancellationToken cancellationToken)
   {
      if(SelectedDrive == null)
      {
         return null;
      }

      if(!SelectedDrive.SupportsSmart) return null;

      try
      {
         var snapshot = await _smartCheckService.GetSmartaDataWithRetryAsync(SelectedDrive, cancellationToken: cancellationToken);
         if(snapshot == null)
         {
            return null;
         }

         if(DriveIdentityResolver.IsReliableSerialNumber(snapshot.SerialNumber))
         {
            if(string.IsNullOrWhiteSpace(SelectedDrive.OsSerialNumber))
               SelectedDrive.OsSerialNumber = SelectedDrive.SerialNumber;
            SelectedDrive.SerialNumber = snapshot.SerialNumber;
            SelectedDrive.SerialNumberFromSmart = true;
         }

         if(!string.IsNullOrWhiteSpace(snapshot.FirmwareVersion))
         {
            SelectedDrive.FirmwareVersion = snapshot.FirmwareVersion;
         }

         if(!string.IsNullOrWhiteSpace(snapshot.DeviceModel) && string.IsNullOrWhiteSpace(SelectedDrive.Model))
         {
            SelectedDrive.Model = snapshot.DeviceModel;
         }

         return snapshot;
      }
      catch(OperationCanceledException)
      {
         throw;
      }
      catch(Exception ex)
      {
         StatusMessage = string.Format(L.Get("SurfaceTest.Status.SmartSnapshotFailed"), ex.Message);
         return null;
      }
   }

   /// <summary>
   /// Updates CurrentTemperature from SMART data when available.
   /// Safe to call during test — returns immediately if reading fails.
   /// </summary>
   private async Task RefreshTemperatureAsync()
   {
      if (SelectedDrive == null) return;
      try
      {
         var data = await _smartCheckService.GetSmartaDataSnapshotAsync(SelectedDrive, CancellationToken.None);
         if(data?.Temperature > 0)
         {
            _hasLiveSmartTemperature = true;
            OnPropertyChanged(nameof(SmartTemperatureText));
         }
         if (data?.Temperature > 0 && data.Temperature.Value != CurrentTemperature)
         {
            CurrentTemperature = data.Temperature.Value;
            // Track min/max across the test
            if (CurrentTemperature < _minTemperature) _minTemperature = CurrentTemperature;
            if (CurrentTemperature > _maxTemperature) _maxTemperature = CurrentTemperature;
            NotifyGaugeChanged();
         }
      }
      catch
      {
         // SMART read failure during test is non-critical — keep last known temperature
      }
   }

   private double GetCurrentPhaseElapsedSeconds()
   {
      if(!IsTesting)
      {
         return Math.Max(1, Math.Max(_writePhaseMaxElapsedSeconds, _readPhaseMaxElapsedSeconds));
      }

      return Math.Max(0, (DateTime.UtcNow - _phaseStartedAtUtc).TotalSeconds);
   }

   private static string FormatDataSize(long bytes)
   {
      if(bytes <= 0)
      {
         return "0 MB";
      }

      const double mb = 1024d * 1024d;
      const double gb = mb * 1024d;
      const double tb = gb * 1024d;

      if(bytes >= tb)
      {
         return $"{bytes / tb:F2} TB";
      }

      if(bytes >= gb)
      {
         return $"{bytes / gb:F2} GB";
      }

      return $"{bytes / mb:F0} MB";
   }

   private void SetWriteTransferredData(long bytesProcessed, long totalBytes)
   {
      _writeBytesProcessed = Math.Max(0, bytesProcessed);
      _writeTotalBytes = Math.Max(0, totalBytes);
      OnPropertyChanged(nameof(WriteTransferredText));
   }

   private void SetReadTransferredData(long bytesProcessed, long totalBytes)
   {
      _readBytesProcessed = Math.Max(0, bytesProcessed);
      _readTotalBytes = Math.Max(0, totalBytes);
      OnPropertyChanged(nameof(ReadTransferredText));
   }

   private static string FormatTransferredData(string label, long bytesProcessed, long totalBytes)
   {
      return totalBytes > 0
          ? string.Format(App.GetService<DiskChecker.UI.Avalonia.Services.LocaleService>()?.Get("SurfaceTest.Transfer.FormatWithTotal") ?? "{0}: {1} of {2}", label, FormatDataSize(bytesProcessed), FormatDataSize(totalBytes))
          : string.Format(App.GetService<DiskChecker.UI.Avalonia.Services.LocaleService>()?.Get("SurfaceTest.Transfer.Format") ?? "{0}: {1}", label, FormatDataSize(bytesProcessed));
   }

   private string? GetUsbBottleneckWarning(SanitizationResult result)
   {
      if(SelectedDrive == null)
      {
         return null;
      }

      var isUsb = SelectedDrive.BusType == CoreBusType.Usb ||
                  SelectedDrive.IsRemovable ||
                  SelectedDrive.Interface.Contains("USB", StringComparison.OrdinalIgnoreCase) ||
                  SelectedDrive.Path.Contains("USB", StringComparison.OrdinalIgnoreCase);

      if(!isUsb)
      {
         return null;
      }

      var avgSpeed = (result.WriteSpeedMBps + result.ReadSpeedMBps) / 2d;

      if(avgSpeed < 55)
      {
         return string.Format(L.Get("SurfaceTest.Warning.Usb2Bottleneck"), avgSpeed);
      }

      if(avgSpeed < 120)
      {
         return string.Format(L.Get("SurfaceTest.Warning.UsbBottleneck"), avgSpeed);
      }

      return null;
   }

   [RelayCommand]
   private void CancelTest()
   {
      _testCancellation?.Cancel();
      StatusMessage = L.Get("SurfaceTest.Status.Cancelled");
   }

   [RelayCommand]
   private void GoBack() => _navigationService.NavigateTo<DiskSelectionViewModel>();

   [RelayCommand]
   private async Task ToggleLockDiskAsync()
   {
      if(SelectedDrive == null)
      {
         return;
      }

      if(SelectedDrive.IsSystemDisk)
      {
         StatusMessage = L.Get("SurfaceTest.Status.SystemDiskProtected");
         return;
      }

      if(IsLocked)
      {
         var lockIdentifier = DiskChecker.Application.Services.DriveIdentityResolver.BuildLockIdentifier(SelectedDrive);
         await _settingsService.UnlockDiskAsync(SelectedDrive.Path);
         if(!string.Equals(lockIdentifier, SelectedDrive.Path, StringComparison.OrdinalIgnoreCase))
         {
            await _settingsService.UnlockDiskAsync(lockIdentifier);
         }
         StatusMessage = string.Format(L.Get("SurfaceTest.Status.DiskUnlocked"), SelectedDrive.Name ?? SelectedDrive.Path);
      }
      else
      {
         var lockIdentifier = DiskChecker.Application.Services.DriveIdentityResolver.BuildLockIdentifier(SelectedDrive);
         if(await _settingsService.IsDiskLockedAsync(SelectedDrive.Path))
         {
            await _settingsService.UnlockDiskAsync(SelectedDrive.Path);
         }
         await _settingsService.LockDiskAsync(lockIdentifier);
         StatusMessage = string.Format(L.Get("SurfaceTest.Status.DiskLocked"), SelectedDrive.Name ?? SelectedDrive.Path);
      }

      await UpdateLockStatusAsync(SelectedDrive);
   }

   [RelayCommand]
   private void SelectProfile(TestProfileItem? p)
   {
      if(p == null) return;
      foreach(var x in TestProfiles) x.IsSelected = false;
      p.IsSelected = true;
      StatusMessage = string.Format(L.Get("SurfaceTest.Status.ProfileSelected"), p.Name);
   }

   private Task VerifyConfirmedTargetAsync(string path, CancellationToken ct)
   {
      if (_targetGuard == null || _confirmedTarget == null)
         throw new InvalidOperationException("Destructive target identity has not been verified.");
      return _targetGuard.VerifyAsync(_confirmedTarget, path, ct);
   }

   public void Dispose()
   {
      if(_disposed) return;
      _disposed = true;
      _testCancellation?.Dispose();
      GC.SuppressFinalize(this);
   }

   private string FormatPercentWithCapacityLabel(double value)
   {
      var percent = Math.Clamp(value, 0d, 100d);
      var totalBytes = SelectedDrive?.TotalSize > 0 ? SelectedDrive.TotalSize : _currentPhaseTotalBytes;

      if(totalBytes <= 0)
      {
         return $"{percent:F0}%";
      }

      var bytesAtPoint = (long)(totalBytes * (percent / 100d));
      const double tbInBytes = GbInBytes * 1024d;

      string capacityText;
      if(bytesAtPoint >= tbInBytes)
      {
         var tbAtPoint = bytesAtPoint / tbInBytes;
         capacityText = $"{tbAtPoint:F2} TB";
      }
      else
      {
         var gbAtPoint = bytesAtPoint / GbInBytes;
         capacityText = gbAtPoint > 100d ? $"{gbAtPoint:F0} GB" : $"{gbAtPoint:F1} GB";
      }

      return $"{percent:F0}% - {capacityText}";
   }

   /// <summary>
   /// Downsample raw samples into a fixed number of buckets, preserving stall markers
   /// and ensuring first/last samples are always included.
   /// No extreme value or error is lost due to point limits.
   /// </summary>
   internal static List<SpeedSample> DownsampleWithBuckets(List<SpeedSample> rawSamples, int targetCount)
   {
      if (rawSamples.Count <= targetCount)
      {
         return new List<SpeedSample>(rawSamples);
      }

      var result = new List<SpeedSample>(targetCount);
      var bucketSize = (double)rawSamples.Count / targetCount;

      for (var i = 0; i < targetCount; i++)
      {
         var start = (int)Math.Floor(i * bucketSize);
         var end = (int)Math.Floor((i + 1) * bucketSize);
         end = Math.Clamp(end, start + 1, rawSamples.Count);

         var bucketSamples = rawSamples.GetRange(start, end - start);
         var avgSpeed = bucketSamples.Average(s => s.SpeedMBps);
         var minSpeed = bucketSamples.Min(s => s.SpeedMBps);
         var maxSpeed = bucketSamples.Max(s => s.SpeedMBps);
         var hasStall = bucketSamples.Any(s => s.IsStalled);
         var stallSample = bucketSamples.FirstOrDefault(s => s.IsStalled);

         // Use the sample closest to the bucket center as the representative,
         // but preserve stall markers and extrema.
         SpeedSample representative;
         if (hasStall && stallSample != null)
         {
            representative = stallSample;
         }
         else
         {
            // Pick the sample closest to the bucket midpoint
            var midIdx = start + (end - start) / 2;
            representative = rawSamples[midIdx];
         }

         result.Add(new SpeedSample
         {
            Timestamp = representative.Timestamp,
            SpeedMBps = avgSpeed,
            ProgressPercent = representative.ProgressPercent,
            BytesProcessed = representative.BytesProcessed,
            Elapsed = representative.Elapsed,
            Phase = representative.Phase,
            IsStalled = hasStall
         });
      }

      // Ensure first and last raw samples are always included
      if (rawSamples.Count > 0)
      {
         result[0] = rawSamples[0];
         result[^1] = rawSamples[^1];
      }

      return result;
   }

   private sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T>
   {
      private readonly Action<T> _callback = callback ?? throw new ArgumentNullException(nameof(callback));

      public void Report(T value)
      {
         _callback(value);
      }
   }
}

