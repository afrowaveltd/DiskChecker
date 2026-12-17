using Avalonia.Threading;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Hardware;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiskChecker.UI.Avalonia.ViewModels;

public enum SafeDestructivePhase
{
   /// <summary>Initial state — disk selected, ready to start.</summary>
   Ready,
   /// <summary>Creating raw sector image of the disk.</summary>
   Backup,
   /// <summary>Running destructive test phases.</summary>
   Test,
   /// <summary>Restoring raw image back to disk.</summary>
   Restore,
   /// <summary>Creating partition after test.</summary>
   Partition,
   /// <summary>All phases complete.</summary>
   Completed,
   /// <summary>Cancelled by user or error.</summary>
   Failed
}

public enum SafeDestructiveMode
{
   /// <summary>Full backup → test → restore (original behavior).</summary>
   BackupAndRestore,
   /// <summary>VHDx backup → verify → test → restore from VHDx.</summary>
   VhdxOnly,
   /// <summary>Gentle RAW image → verify → restore → verify round-trip without extra destructive overwrite passes.</summary>
   ImageRoundTrip
}

public partial class SafeDestructiveTestViewModel : ViewModelBase, INavigableViewModel, IDisposable, INavigationActivity
{
    /// <inheritdoc />
    public bool IsNavigationBlocked => _cts != null || Phase is SafeDestructivePhase.Backup or SafeDestructivePhase.Test or SafeDestructivePhase.Restore or SafeDestructivePhase.Partition;

   // ──────────────────────────────────────────────
   //  Dependencies
   // ──────────────────────────────────────────────

   private readonly INavigationService _navigationService;
   private readonly ISelectedDiskService _selectedDiskService;
   private readonly IDialogService _dialogService;
   private readonly IDiskSanitizationService _sanitizationService;
   private readonly DestructiveTargetGuard? _targetGuard;
   private readonly IBackupDestinationSafety _backupDestinationSafety;
   private DestructiveTargetIdentity? _confirmedTarget;
   private readonly SeekTestService _seekTestService;
   private readonly ISmartaProvider _smartaProvider;
   private readonly SmartCheckService _smartCheckService;
   private readonly IDiskCardRepository _diskCardRepository;
   private readonly ICertificateGenerator _certificateGenerator;
   private readonly TestCompletionNotificationService _notificationService;
   private readonly IPowerManagementService _powerManagementService;
   private NonBlockingUiActionDispatcher? _uiActions;
   private readonly IDiskTemperatureMonitor _temperatureMonitor;

   // ──────────────────────────────────────────────
   //  Cancellation
   // ──────────────────────────────────────────────

   private CancellationTokenSource? _cts;
   private LongTestRecoveryJournal? _recoveryJournal;
   private IPowerManagementSession? _powerSession;
   private bool _disposed;

   // ──────────────────────────────────────────────
   //  Observable properties — workflow
   // ──────────────────────────────────────────────

   [ObservableProperty] private SafeDestructivePhase _phase = SafeDestructivePhase.Ready;
   [ObservableProperty] private string _statusMessage = string.Empty;
   [ObservableProperty] private double _overallProgress;
   [ObservableProperty] private string _overallProgressText = "0%";
   [ObservableProperty] private string _currentPhaseName = string.Empty;
   [ObservableProperty] private string _currentPhaseIcon = string.Empty;

   // ──────────────────────────────────────────────
   //  Disk info
   // ──────────────────────────────────────────────

   [ObservableProperty] private CoreDriveInfo? _selectedDrive;
   [ObservableProperty] private string _diskDisplayName = string.Empty;
   [ObservableProperty] private string _diskPath = string.Empty;
   [ObservableProperty] private long _diskTotalBytes;
   [ObservableProperty] private string _diskTotalSizeText = string.Empty;

   // ──────────────────────────────────────────────
   //  Backup phase properties
   // ──────────────────────────────────────────────

   [ObservableProperty] private string _backupTargetPath = string.Empty;
   [ObservableProperty] private long _backupTargetFreeBytes;
   [ObservableProperty] private string _backupTargetFreeText = string.Empty;
   [ObservableProperty] private bool _hasEnoughBackupSpace;
   [ObservableProperty] private string _backupSpaceSummary = string.Empty;
   [ObservableProperty] private long _backupBytesWritten;
   [ObservableProperty] private string _backupBytesWrittenText = string.Empty;
   [ObservableProperty] private string _backupSpeedText = string.Empty;
   [ObservableProperty] private string _backupElapsedText = string.Empty;
   [ObservableProperty] private string _backupEtaText = string.Empty;
   [ObservableProperty] private string _backupCurrentSectorText = string.Empty;
   [ObservableProperty] private double _backupProgress;
   [ObservableProperty] private string _backupProgressText = "0%";
   [ObservableProperty] private string _backupVerificationText = string.Empty;

   // ── Backup target selection ──
   [ObservableProperty] private ObservableCollection<BackupTargetItem> _backupTargetDrives = new();
   [ObservableProperty] private BackupTargetItem? _selectedBackupTarget;

   // ── Mode selection ──
   [ObservableProperty] private SafeDestructiveMode _selectedMode = SafeDestructiveMode.BackupAndRestore;
   [ObservableProperty] private string _vhdxBackupPath = string.Empty;
   [ObservableProperty] private string _vhdxBackupPathText = string.Empty;
   [ObservableProperty] private bool _vhdxBackupVerified;

   // ──────────────────────────────────────────────
   //  Test phase properties (mirrors AbsoluteDestructiveTest)
   // ──────────────────────────────────────────────

   [ObservableProperty] private ObservableCollection<TestPhaseViewModel> _testPhases = new();
   [ObservableProperty] private double _testPhaseProgress;
   [ObservableProperty] private string _testPhaseDetail = string.Empty;
   [ObservableProperty] private string _testCurrentSpeedText = string.Empty;
   [ObservableProperty] private string _testCurrentTemperatureText = string.Empty;
   [ObservableProperty] private int _currentTemperature;
   [ObservableProperty] private int _minTemperature = int.MaxValue;
   [ObservableProperty] private int _maxTemperature;
   [ObservableProperty] private string _testElapsedText = string.Empty;
   [ObservableProperty] private string _testEtaText = string.Empty;

   // ──────────────────────────────────────────────
   //  Restore phase properties
   // ──────────────────────────────────────────────

   [ObservableProperty] private string _restoreImagePath = string.Empty;
   [ObservableProperty] private long _restoreBytesWritten;
   [ObservableProperty] private string _restoreBytesWrittenText = string.Empty;
   [ObservableProperty] private string _restoreSpeedText = string.Empty;
   [ObservableProperty] private string _restoreElapsedText = string.Empty;
   [ObservableProperty] private string _restoreEtaText = string.Empty;
   [ObservableProperty] private string _restoreCurrentSectorText = string.Empty;
   [ObservableProperty] private double _restoreProgress;
   [ObservableProperty] private string _restoreProgressText = "0%";

   // ──────────────────────────────────────────────
   [ObservableProperty] private string _resultsSummary = string.Empty;
   [ObservableProperty] private string _smartDeltaSummary = string.Empty;
   [ObservableProperty] private bool _hasResults;

   // ──────────────────────────────────────────────
   //  Charts (sanitize + seek)
   // ──────────────────────────────────────────────

   [ObservableProperty] private ObservableCollection<ObservablePoint> _sanitizePass1WritePoints = new();
   [ObservableProperty] private ObservableCollection<ObservablePoint> _sanitizePass1ReadPoints = new();
   [ObservableProperty] private ObservableCollection<ObservablePoint> _sanitizePass2WritePoints = new();
   [ObservableProperty] private ObservableCollection<ObservablePoint> _sanitizePass2ReadPoints = new();

   [ObservableProperty] private ObservableCollection<ObservablePoint> _seekFullStrokePoints = new();
   [ObservableProperty] private ObservableCollection<ObservablePoint> _seekRandomPoints = new();
   [ObservableProperty] private ObservableCollection<ObservablePoint> _seekSkipPoints = new();

   [ObservableProperty]
   private ISeries[] _sanitizeChartSeries = new ISeries[]
   {
        new LineSeries<ObservablePoint>
        {
            Values = new ObservableCollection<ObservablePoint>(),
            Fill = null, Stroke = null, GeometrySize = 0, LineSmoothness = 0
        }
   };
   [ObservableProperty]
   private Axis[] _sanitizeChartXAxes = new Axis[]
   {
        new Axis { Name = "Progress (%)", NameTextSize = 10, TextSize = 9, MinLimit = 0, MaxLimit = 100, Labeler = v => v.ToString("F0") }
   };
   [ObservableProperty]
   private Axis[] _sanitizeChartYAxes = new Axis[]
   {
        new Axis { Name = "MB/s", NameTextSize = 10, TextSize = 9, MinLimit = 0, Labeler = v => $"{v:F0}" }
   };

   [ObservableProperty]
   private ISeries[] _seekChartSeries = new ISeries[]
   {
        new LineSeries<ObservablePoint>
        {
            Values = new ObservableCollection<ObservablePoint>(),
            Fill = null, Stroke = null, GeometrySize = 0, LineSmoothness = 0
        }
   };
   [ObservableProperty]
   private Axis[] _seekChartXAxes = new Axis[]
   {
        new Axis { Name = "Seek #", NameTextSize = 10, TextSize = 9, MinLimit = 0, Labeler = v => v.ToString("F0") }
   };
   [ObservableProperty]
   private Axis[] _seekChartYAxes = new Axis[]
   {
        new Axis { Name = "Latence (ms)", NameTextSize = 10, TextSize = 9, MinLimit = 0, Labeler = v => $"{v:F1}" }
   };

   [ObservableProperty] private int _activeSeekChartIndex;
   [ObservableProperty] private bool _hasSeekCharts;

   // ──────────────────────────────────────────────
   //  Sanitize data counters
   // ──────────────────────────────────────────────

   [ObservableProperty] private long _sanitizeBytesWritten;
   [ObservableProperty] private string _sanitizeBytesWrittenText = string.Empty;
   [ObservableProperty] private long _sanitizeBytesRead;
   [ObservableProperty] private string _sanitizeBytesReadText = string.Empty;
   [ObservableProperty] private long _sanitizeTotalBytes;
   [ObservableProperty] private string _sanitizeTotalBytesText = string.Empty;

   // ──────────────────────────────────────────────
   //  Sanitize series toggles
   // ──────────────────────────────────────────────

   [ObservableProperty] private bool _showPass1Write = true;
   [ObservableProperty] private bool _showPass1Read = true;
   [ObservableProperty] private bool _showPass2Write = true;
   [ObservableProperty] private bool _showPass2Read = true;

   // ──────────────────────────────────────────────
   //  Log
   // ──────────────────────────────────────────────

   [ObservableProperty] private string _logText = string.Empty;
   [ObservableProperty] private bool _isGeneratingCertificate;
   [ObservableProperty] private string _certificateProgressText = string.Empty;
   private readonly List<string> _logEntries = new();

   // ──────────────────────────────────────────────
   //  SMART snapshots
   // ──────────────────────────────────────────────

   private SmartaData? _smartBefore;
   private SmartaData? _smartAfter;

   // ──────────────────────────────────────────────
   //  Backup manifest path (for restore)
   // ──────────────────────────────────────────────

   private string? _backupManifestPath;
   private string? _backupImagePath;
   private long _backupTotalBytes;
   private long _backupDataStartOffset;
   private string _backupSha256 = string.Empty;
   private bool _backupVerified;
   private bool _destructivePhaseStarted;
   private string? _verifiedBackupRoot;
   private bool _restoreCompleted;

   // ──────────────────────────────────────────────
   //  Timing
   // ──────────────────────────────────────────────

   private DateTime _phaseStartTime;
   private DateTime _workflowStartedAtUtc; // complete backup -> test -> restore duration
   private long _phaseBytesProcessed;

   // ──────────────────────────────────────────────
   //  Commands
   // ──────────────────────────────────────────────

   public IAsyncRelayCommand StartWorkflowCommand { get; }
   public IRelayCommand CancelCommand { get; }
   public IRelayCommand GoBackCommand { get; }
   public IRelayCommand SwitchSeekChartCommand { get; }
   public IRelayCommand<string> ToggleSanitizeSeriesCommand { get; }
   public IRelayCommand SwitchToBackupAndRestoreCommand { get; }
   public IRelayCommand SwitchToVhdxOnlyCommand { get; }
   public IRelayCommand SwitchToImageRoundTripCommand { get; }

   private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

   private const double BackupAndRestoreBackupWeight = 30d;
   private const double BackupAndRestoreTestWeight = 40d;
   private const double BackupAndRestoreRestoreWeight = 30d;
   private const double VhdxBackupWeight = 40d;
   private const double VhdxTestWeight = 30d;
   private const double VhdxRestoreWeight = 30d;

   private string T(string key, string fallback) => L.GetString(key, fallback);
   private string Tf(string key, string fallback, params object?[] args) =>
      string.Format(System.Globalization.CultureInfo.CurrentCulture, T(key, fallback), args);

   // ──────────────────────────────────────────────
   //  Constructor
   // ──────────────────────────────────────────────

   public SafeDestructiveTestViewModel(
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
       IBackupDestinationSafety? backupDestinationSafety = null)
   {
      _navigationService = navigationService;
      _selectedDiskService = selectedDiskService;
      _dialogService = dialogService;
      _sanitizationService = sanitizationService;
      _targetGuard = targetGuard;
      _backupDestinationSafety = backupDestinationSafety ?? new BackupDestinationSafety();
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
      StatusMessage = L.Get("SafeDestructive.Status.ReadySelectBackupTarget");

      StartWorkflowCommand = new AsyncRelayCommand(StartWorkflowAsync, () => Phase == SafeDestructivePhase.Ready && SelectedDrive != null && HasEnoughBackupSpace);
      SelectedMode = SafeDestructiveMode.BackupAndRestore; // default
      CancelCommand = new RelayCommand(Cancel);
      GoBackCommand = new RelayCommand(GoBack);
      SwitchSeekChartCommand = new RelayCommand(SwitchSeekChart);
      ToggleSanitizeSeriesCommand = new RelayCommand<string>(ToggleSanitizeSeries);
      SwitchToBackupAndRestoreCommand = new RelayCommand(() => SelectedMode = SafeDestructiveMode.BackupAndRestore);
      SwitchToVhdxOnlyCommand = new RelayCommand(() => SelectedMode = SafeDestructiveMode.VhdxOnly);
      SwitchToImageRoundTripCommand = new RelayCommand(() => SelectedMode = SafeDestructiveMode.ImageRoundTrip);

      InitializeChartDefaults();
   }

   // ──────────────────────────────────────────────
   //  Initialization
   // ──────────────────────────────────────────────

   public async Task InitializeAsync()
   {
      var disk = _selectedDiskService.SelectedDisk;
      if(disk == null)
      {
         StatusMessage = L.Get("SafeDestructive.Status.NoDisk");
         return;
      }

      SelectedDrive = disk;
      DiskDisplayName = disk.Name ?? disk.Path;
      DiskPath = disk.Path;
      DiskTotalBytes = disk.TotalSize;
      DiskTotalSizeText = FormatBytesLong(disk.TotalSize);

      // Find a suitable backup target (largest available non-source drive)
      await FindBackupTargetAsync();

      // Capture pre-test SMART (only if drive supports SMART)
      if(disk.SupportsSmart)
      {
         try
         {
            _smartBefore = await _smartaProvider.GetSmartaDataAsync(disk.Path);
         }
         catch
         {
            _smartBefore = null;
         }
      }
      else
      {
         _smartBefore = null;
      }

      Log(Tf("SafeDestructive.Results.Disk", "Disk: {0}", $"{DiskDisplayName} ({DiskTotalSizeText})"));
      Log(Tf("SafeDestructive.Log.Mode", "Režim: {0}", SelectedMode));
      Log(Tf("SafeDestructive.Log.Path", "Cesta: {0}", DiskPath));
      Log(Tf("SafeDestructive.Log.SmartBefore", "SMART před testem: {0}", _smartBefore != null ? T("SafeDestructive.Smart.Available", "dostupný") : T("SafeDestructive.Smart.Unavailable", "nedostupný")));

      if(HasEnoughBackupSpace)
         StatusMessage = L.Get("SafeDestructive.Status.Ready");
      else
         StatusMessage = L.Get("SafeDestructive.Status.NoSpace");
   }

   private async Task FindBackupTargetAsync()
   {
      BackupTargetDrives.Clear();

      if(RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
      {
         await FindBackupTargetsLinuxAsync();
      }
      else
      {
         FindBackupTargetsWindows();
      }

      // Auto-select the best target (must have enough space)
      var best = BackupTargetDrives
          .Where(t => t.TotalFreeSpace >= DiskTotalBytes)
          .OrderByDescending(t => t.TotalFreeSpace)
          .FirstOrDefault();
      if(best != null)
      {
         best.IsSelected = true;
         SelectedBackupTarget = best;
      }
      else if(BackupTargetDrives.Count > 0)
      {
         // No target has enough space — still show them but don't auto-select
         BackupTargetPath = L.Get("SafeDestructive.BackupTarget.NoneNoSpace");
         HasEnoughBackupSpace = false;
         BackupSpaceSummary = string.Format(L.Get("SafeDestructive.BackupSpace.NoDiskEnough"), BackupTargetDrives.Count, DiskTotalSizeText);
         StartWorkflowCommand.NotifyCanExecuteChanged();
         return;
      }

      RecalculateBackupSpace();
   }

   // ── Linux: use lsblk to find mounted partitions with free space ──

   private async Task FindBackupTargetsLinuxAsync()
   {
      try
      {
         var lsblkOutput = await ExecuteCommandAsync("lsblk", "--json --paths --output NAME,KNAME,PATH,TYPE,FSTYPE,RO,MOUNTPOINTS,MAJ:MIN");
         if(string.IsNullOrEmpty(lsblkOutput)) return;

         foreach(var mountPoint in LinuxBackupTargetDiscovery.GetMountPoints(lsblkOutput, SelectedDrive?.Path))
         {
            try
            {
               var drive = new System.IO.DriveInfo(mountPoint);
               if(!drive.IsReady || drive.AvailableFreeSpace <= 0) continue;
               BackupTargetDrives.Add(new BackupTargetItem
               {
                  DrivePath = mountPoint,
                  DisplayName = $"{mountPoint} ({drive.VolumeLabel}) — {drive.DriveFormat}",
                  TotalFreeSpace = drive.AvailableFreeSpace,
                  FreeSpaceText = FormatBytesLong(drive.AvailableFreeSpace),
                  IsSelected = false,
                  AllocatedBytes = 0
               });
            }
            catch(IOException) { /* The target may have been unmounted. */ }
            catch(UnauthorizedAccessException) { /* Skip inaccessible filesystems. */ }
         }
      }
      catch { /* non-critical — fall through to empty list */ }
   }

   // ── Windows: use DriveInfo ──

   private void FindBackupTargetsWindows()
   {
      var drives = System.IO.DriveInfo.GetDrives()
          .Where(d => d.IsReady && d.DriveType == System.IO.DriveType.Fixed)
          .OrderByDescending(d => d.AvailableFreeSpace)
          .ToList();

      // A drive letter is not a physical disk number. Reject all volumes whose
      // backing extents cannot be resolved, or include the source disk.
      drives = drives.Where(d => WindowsBackupVolumeSafety.IsIndependentVolume(
          SelectedDrive?.Path, WindowsBackupVolumeSafety.GetDiskNumbers(d.RootDirectory.FullName))).ToList();

      foreach(var d in drives)
      {
         BackupTargetDrives.Add(new BackupTargetItem
         {
            DrivePath = d.RootDirectory.FullName,
            DisplayName = $"{d.Name} ({d.VolumeLabel}) — {d.DriveFormat}",
            TotalFreeSpace = d.AvailableFreeSpace,
            FreeSpaceText = FormatBytesLong(d.AvailableFreeSpace),
            IsSelected = false,
            AllocatedBytes = 0
         });
      }
   }

   /// <summary>
   /// Called when the user changes the selected backup target.
   /// </summary>
   partial void OnSelectedBackupTargetChanged(BackupTargetItem? value)
   {
      // Deselect all others
      foreach(var t in BackupTargetDrives)
         t.IsSelected = t == value;

      RecalculateBackupSpace();
   }

   private void RecalculateBackupSpace()
   {
      if(SelectedBackupTarget == null)
      {
         BackupTargetPath = L.Get("SafeDestructive.BackupTarget.None");
         BackupTargetFreeBytes = 0;
         BackupTargetFreeText = "0 B";
         HasEnoughBackupSpace = false;
         BackupSpaceSummary = L.Get("SafeDestructive.BackupSpace.NoTarget");
         StartWorkflowCommand.NotifyCanExecuteChanged();
         return;
      }

      BackupTargetPath = SelectedBackupTarget.DrivePath;
      BackupTargetFreeBytes = SelectedBackupTarget.TotalFreeSpace;
      BackupTargetFreeText = FormatBytesLong(SelectedBackupTarget.TotalFreeSpace);

      // Reserve: RAM size (min 4GB, max 32GB for safety)
      long systemReserve = Math.Min(Math.Max(4L * 1024 * 1024 * 1024, GetRamBytes() / 2), 32L * 1024 * 1024 * 1024);
      long usableBytes = Math.Max(0, SelectedBackupTarget.TotalFreeSpace - systemReserve);

      HasEnoughBackupSpace = usableBytes >= DiskTotalBytes;
      BackupSpaceSummary = HasEnoughBackupSpace
          ? string.Format(L.Get("SafeDestructive.BackupSpace.Enough"), FormatBytesLong(usableBytes), DiskTotalSizeText)
          : string.Format(L.Get("SafeDestructive.BackupSpace.NotEnough"), FormatBytesLong(usableBytes), DiskTotalSizeText);

      StartWorkflowCommand.NotifyCanExecuteChanged();
   }

   /// <summary>
   /// Runs a shell command and returns stdout, or null on failure.
   /// </summary>
   private static async Task<string?> ExecuteCommandAsync(string command, string arguments)
   {
      try
      {
         var psi = new System.Diagnostics.ProcessStartInfo
         {
            FileName = command,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
         };

         using var process = System.Diagnostics.Process.Start(psi);
         if(process == null) return null;

         var stdout = process.StandardOutput.ReadToEndAsync();
         var stderr = process.StandardError.ReadToEndAsync();
         await process.WaitForExitAsync();
         await stderr;
         return process.ExitCode == 0 ? await stdout : null;
      }
      catch
      {
         return null;
      }
   }

   private static long GetRamBytes()
   {
      // Real OS physical memory (Windows GlobalMemoryStatusEx / Linux /proc/meminfo).
      // Only if the OS query is unavailable, fall back to a clearly documented 4 GB floor.
      var total = DiskChecker.Core.Services.SystemMemory.GetTotalPhysicalBytes();
      return total > 0 ? total : 4L * 1024 * 1024 * 1024;
   }

   // ──────────────────────────────────────────────
   //  Chart defaults
   // ──────────────────────────────────────────────

   private void InitializeChartDefaults()
   {
      var xAxis = new Axis
      {
         Name = L.Get("SafeDestructive.Chart.ProgressPercent"),
         MinLimit = 0,
         MaxLimit = 100,
         Labeler = v => $"{v:F0}%"
      };
      var yAxis = new Axis
      {
         Name = "MB/s",
         MinLimit = 0
      };

      SanitizeChartXAxes = new[] { xAxis };
      SanitizeChartYAxes = new[] { yAxis };

      SeekChartXAxes = new[] { new Axis { Name = "Seek #", MinLimit = 0 } };
      SeekChartYAxes = new[] { new Axis { Name = L.Get("SafeDestructive.Chart.LatencyMs"), MinLimit = 0 } };

      RebuildSanitizeChart();
   }

   private void RebuildSanitizeChart()
   {
      var series = new List<ISeries>();

      if(ShowPass1Write && SanitizePass1WritePoints.Count > 0)
         series.Add(CreateLineSeries(SanitizePass1WritePoints, L.Get("SafeDestructive.Chart.WritePass1"), new SKColor(0xEF, 0x44, 0x44), 2));
      if(ShowPass1Read && SanitizePass1ReadPoints.Count > 0)
         series.Add(CreateLineSeries(SanitizePass1ReadPoints, L.Get("SafeDestructive.Chart.ReadPass1"), new SKColor(0x22, 0xC5, 0x5E), 2));
      if(ShowPass2Write && SanitizePass2WritePoints.Count > 0)
         series.Add(CreateLineSeries(SanitizePass2WritePoints, L.Get("SafeDestructive.Chart.WritePass2"), new SKColor(0xB9, 0x1C, 0x1C), 2));
      if(ShowPass2Read && SanitizePass2ReadPoints.Count > 0)
         series.Add(CreateLineSeries(SanitizePass2ReadPoints, L.Get("SafeDestructive.Chart.ReadPass2"), new SKColor(0x15, 0x80, 0x3D), 2));

      // Two-step assignment forces LiveCharts2 SkiaSharp to detect the change and redraw
      SanitizeChartSeries = Array.Empty<ISeries>();
      SanitizeChartSeries = series.ToArray();
   }

   private static ISeries CreateLineSeries(ObservableCollection<ObservablePoint> points, string name, SKColor color, float strokeWidth)
   {
      return new LineSeries<ObservablePoint>
      {
         Values = points,
         Name = name,
         Stroke = new SolidColorPaint(color, strokeWidth),
         GeometrySize = 0,
         Fill = null,
         LineSmoothness = 0
      };
   }

   // ──────────────────────────────────────────────
   //  Workflow orchestration
   // ──────────────────────────────────────────────

   private async Task StartWorkflowAsync()
   {
      if(SelectedDrive == null) return;

      _confirmedTarget = DestructiveTargetIdentity.Capture(SelectedDrive);
      _cts = new CancellationTokenSource();
      OnPropertyChanged(nameof(IsNavigationBlocked));
      var ct = _cts.Token;
      _workflowStartedAtUtc = DateTime.UtcNow;
      _backupVerified = false;
      _verifiedBackupRoot = null;
      _destructivePhaseStarted = false;
      _restoreCompleted = false;
      _backupSha256 = string.Empty;
      _backupDataStartOffset = 0;

      try
      {
         if (SelectedMode != SafeDestructiveMode.ImageRoundTrip)
            await VerifyConfirmedTargetAsync(DiskPath, ct);

         // Always establish the durable phase journal before opening the raw
         // source or creating an image. If this fails, no destructive I/O starts.
         _recoveryJournal = new LongTestRecoveryJournal(SelectedDrive, "SafeDestructive");
         _recoveryJournal.SetPhaseMetadata("Mode", SelectedMode.ToString());
         TryRecoveryUpdate(j => j.Checkpoint("BackupStarting", 0, DiskTotalBytes, 0));

         // Protect the complete operation, including backup and emergency restore.
         // Suspending in any of these phases can leave the source or image incomplete.
         // Power management is non-fatal: an unavailable OS inhibitor must not abort the test,
         // but the user must receive a clear, actionable warning before destructive work starts.
         var powerStart = await DiskChecker.Core.Services.PowerSessionGuard.TryStartAsync(_powerManagementService, ct);
         _powerSession = powerStart.Session;
         if (!string.IsNullOrWhiteSpace(powerStart.WarningMessage))
         {
            var powerWarning = string.Format(L.Get("DestructiveTest.PowerManagementFailed"), powerStart.WarningMessage);
            Log("⚠ " + powerWarning);
            await _dialogService.ShowWarningAsync(L.Get("DestructiveTest.PowerManagementWarning"), powerWarning);
         }

         // ── Phase 1: Backup + verification ──
         if(SelectedMode == SafeDestructiveMode.VhdxOnly)
         {
            await RunVhdxBackupPhaseAsync(ct);
         }
         else
         {
            await RunBackupPhaseAsync(ct);
         }
         ct.ThrowIfCancellationRequested();

         if(!_backupVerified)
            throw new InvalidOperationException(L.Get("SafeDestructive.Error.BackupNotVerified"));

         // An image path, immutable SHA-256 and explicit full-image verification
         // are recorded as evidence for possible future MANUAL recovery.
         // None of these fields authorize unattended raw-device restoration.
         if(!string.IsNullOrWhiteSpace(_backupImagePath))
            TryRecoveryUpdate(j => j.SetPhaseMetadata("BackupImage", _backupImagePath));
         if(!string.IsNullOrWhiteSpace(_backupManifestPath))
            TryRecoveryUpdate(j => j.SetPhaseMetadata("BackupManifest", _backupManifestPath));
         if(!string.IsNullOrWhiteSpace(_backupSha256))
            TryRecoveryUpdate(j => j.SetPhaseMetadata("BackupSha256", _backupSha256));
         TryRecoveryUpdate(j => j.SetPhaseMetadata("BackupVerified", "true"));
         TryRecoveryUpdate(j => j.Checkpoint("BackupVerified", DiskTotalBytes, DiskTotalBytes, 100));

         // A rescue/round-trip image mode must NEVER execute the destructive
         // sanitization workflow or write back onto an at-risk source disk.
         // Image verification has already compared the full SHA-256 hash.
         if(SelectedMode == SafeDestructiveMode.ImageRoundTrip)
         {
            Phase = SafeDestructivePhase.Completed;
            CurrentPhaseName = T("SafeDestructive.Phase.VerifiedRescueBackup", "Ověřená záchranná záloha");
            CurrentPhaseIcon = "✅";
            OverallProgress = 100;
            OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", 100);
            StatusMessage = T("SafeDestructive.Status.BackupVerifiedSourceUntouched", "Záloha vytvořena a ověřena. Zdrojový disk nebyl přepsán.");
            Log(T("SafeDestructive.Log.BackupOnlyVerified", "Ověřen obraz disku; destruktivní test ani obnova na zdroj nebyly spuštěny."));
            TryRecoveryUpdate(j => j.FinishWorkflow(
               "Image backup and full SHA-256 verification completed; original disk was not overwritten."));
            // Intentionally retained: there is no DB test session in this mode
            // to independently confirm; user can inspect the backup manifest.
            return;
         }

         // The mount/letter may have been reassigned during the long backup.
         // Recheck its backing disk and confirm the verified image is present.
         await VerifyBackupDestinationAsync(_verifiedBackupRoot!, ct);
         if (string.IsNullOrWhiteSpace(_backupImagePath) || !File.Exists(_backupImagePath))
            throw new IOException("Verified backup image is no longer available.");
         await VerifyConfirmedTargetAsync(DiskPath, ct);
         _destructivePhaseStarted = true;
         await RunTestPhaseAsync(ct);
         ct.ThrowIfCancellationRequested();

         // ── Phase 3: Restore (raw i VHDx režim obnovují původní data) ──
         await RunRestorePhaseAsync(ct);
         ct.ThrowIfCancellationRequested();

         // ── Complete ──
         Phase = SafeDestructivePhase.Completed;
         CurrentPhaseName = L.Get("SafeDestructive.Phase.Done");
         CurrentPhaseIcon = "✅";
         OverallProgress = 100;
         OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", 100);
         StatusMessage = L.Get("SafeDestructive.Status.Done");
         HasResults = true;

         // A terminal outcome is recorded only after Restore completed and
         // readback verification confirmed original data. 100% alone is not proof.
         if(!_restoreCompleted || !_backupVerified)
            throw new InvalidOperationException(
               "Recovery journal cannot mark safe destructive test complete without verified backup and restoration.");
         TryRecoveryUpdate(j => j.SetPhaseMetadata("RestorationVerified", "true"));
         TryRecoveryUpdate(j => j.FinishWorkflow(
            "Backup SHA-256 verified, destructive phases returned, and original source restored and verified."));

         await BuildResultsAsync();
         await BuildCertificateAsync();
         var certificateStored = await SaveTestSessionAsync();
         if(!certificateStored)
            StatusMessage = L.Get("Notification.CertificateNotSaved");
         if(certificateStored && Certificate != null)
         {
            try
            {
               // Disk restoration is complete. Navigating away disposes
               // _cts, but independent SMTP delivery must not be cancelled.
               if(await _notificationService.SendStoredCertificateIfConfiguredAsync(
                  Certificate, CancellationToken.None))
                  Log(L.Get("Notification.CertificateAccepted"));
            }
            catch(OperationCanceledException)
            {
               Log(L.Get("Notification.CertificateSendCancelled"));
            }
            catch(Exception ex)
            {
               // SMTP errors cannot invalidate a successfully restored disk.
               var warning = L.Get("SurfaceTest.Status.EmailDeliveryFailed") + ": " + ex.Message;
               Log(warning);
               StatusMessage = L.Get("SafeDestructive.Status.Done") + ". " + warning;
            }
         }
         Log(L.Get("SafeDestructive.Log.WorkflowCompleted"));
      }
      catch(OperationCanceledException)
      {
         if(_destructivePhaseStarted && !_restoreCompleted)
            await TryEmergencyRestoreAsync(L.Get("SafeDestructive.Emergency.CancelledAfterDestructive"));

         TryRecoveryUpdate(j =>
         {
            j.SetPhaseMetadata("EmergencyRestoreVerified", _restoreCompleted.ToString());
            j.RecordFailure("Safe destructive test cancelled; inspect backup/restore before any re-run.", cancelled: true);
         });
         Phase = SafeDestructivePhase.Failed;
         StatusMessage = L.Get("SafeDestructive.Status.Cancelled");
         Log(L.Get("SafeDestructive.Log.OperationCancelled"));
      }
      catch(Exception ex)
      {
         if(_destructivePhaseStarted && !_restoreCompleted)
            await TryEmergencyRestoreAsync(string.Format(L.Get("SafeDestructive.Emergency.ErrorAfterDestructive"), ex.Message));

         TryRecoveryUpdate(j =>
         {
            j.SetPhaseMetadata("EmergencyRestoreVerified", _restoreCompleted.ToString());
            j.RecordFailure(ex.Message);
         });
         Phase = SafeDestructivePhase.Failed;
         var errorDetail = DiskChecker.Core.Services.PowerSessionGuard.Describe(ex);
         StatusMessage = L.Get("SafeDestructive.Status.Error", errorDetail);
         Log($"❌ FATAL: {errorDetail}");
      }
      finally
      {
         try
         {
            if(_powerSession != null)
            {
               var powerRestoreWarning = await DiskChecker.Core.Services.PowerSessionGuard.TryStopAsync(_powerSession);
               _powerSession = null;
               if (!string.IsNullOrWhiteSpace(powerRestoreWarning))
               {
                  Log("⚠ " + powerRestoreWarning);
                  StatusMessage = string.IsNullOrWhiteSpace(StatusMessage)
                     ? powerRestoreWarning
                     : StatusMessage + " " + powerRestoreWarning;
               }
            }
         }
         finally
         {
            _cts?.Dispose();
            _cts = null;
            OnPropertyChanged(nameof(IsNavigationBlocked));
         }
      }
   }

   // ──────────────────────────────────────────────
   //  Phase 1: Raw Backup
   // ──────────────────────────────────────────────

   private async Task VerifyBackupDestinationAsync(string root, CancellationToken ct)
   {
      ct.ThrowIfCancellationRequested();
      if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
         throw new IOException("Backup destination is no longer mounted or accessible.");

      bool independent = await _backupDestinationSafety.IsIndependentAsync(DiskPath, root, ct);

      ct.ThrowIfCancellationRequested();
      if (!independent)
         throw new IOException("Backup destination cannot be verified as independent of the source disk.");
   }

   private async Task RunBackupPhaseAsync(CancellationToken ct)
   {
      _verifiedBackupRoot = BackupTargetPath;
      await VerifyBackupDestinationAsync(_verifiedBackupRoot, ct);
      TryRecoveryUpdate(j => j.Checkpoint("BackupRaw", 0, DiskTotalBytes, 0));
      Phase = SafeDestructivePhase.Backup;
      CurrentPhaseName = L.Get("SafeDestructive.Phase.BackupRaw");
      CurrentPhaseIcon = "💾";
      StatusMessage = L.Get("SafeDestructive.Status.CreatingImage");
      OverallProgress = 0;
      OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", 0);

      var destinationRoot = _verifiedBackupRoot ?? throw new IOException("Backup destination has not been verified.");
      var backupRoot = Path.Combine(destinationRoot, $"DiskChecker_SafeBackup_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}");
      Directory.CreateDirectory(backupRoot);
      _backupImagePath = Path.Combine(backupRoot, "disk_image.raw");
      _backupManifestPath = Path.Combine(backupRoot, "backup_manifest.json");

      Log(string.Format(L.Get("SafeDestructive.Log.BackupPath"), _backupImagePath));

      // Use 1 MiB blocks for speed (was 4 KiB)
      const int blockSize = 1024 * 1024;
      var buffer = new byte[blockSize];
      long totalSize = DiskTotalBytes;
      long bytesRead = 0;
      long unreadableBytes = 0;
      int consecutiveErrors = 0;
      const int maxConsecutiveErrors = 64;
      _phaseStartTime = DateTime.UtcNow;
      _phaseBytesProcessed = 0;
      _backupDataStartOffset = 0;
      _backupVerified = false;
      BackupVerificationText = "";
      BackupProgress = 0;
      BackupProgressText = "0%";
      using var backupHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

      using var sourceStream = new FileStream(DiskPath, FileMode.Open, FileAccess.Read,
          FileShare.Read, blockSize, FileOptions.SequentialScan);
      using var targetStream = new FileStream(_backupImagePath, FileMode.Create, FileAccess.Write,
          FileShare.Read, blockSize, FileOptions.SequentialScan);

      try
      {
         while(bytesRead < totalSize)
         {
            ct.ThrowIfCancellationRequested();

            int bytesToRead = (int)Math.Min(blockSize, totalSize - bytesRead);
            int bytesReadNow = 0;
            bool blockReadable = true;

            try
            {
               bytesReadNow = await sourceStream.ReadAsync(buffer.AsMemory(0, bytesToRead), ct);
            }
            catch(IOException ex) when(IsDeviceDisappearedError(ex))
            {
               throw new InvalidOperationException(
                   Tf("SafeDestructive.Error.SourceDisappearedDuringBackup",
                      "❌ Zdrojové zařízení zmizelo během zálohování (pozice {0}). Zkontrolujte připojení disku a opakujte operaci.",
                      FormatBytesLong(bytesRead)), ex);
            }
            catch(IOException)
            {
               blockReadable = false;
            }
            catch(UnauthorizedAccessException)
            {
               blockReadable = false;
            }

            if(!blockReadable || bytesReadNow == 0)
            {
               // Unreadable sector — write zeros and log
               Array.Clear(buffer, 0, bytesToRead);
               bytesReadNow = bytesToRead;
               unreadableBytes += bytesToRead;
               consecutiveErrors++;

               if(consecutiveErrors == 1)
                  Log(string.Format(L.Get("SafeDestructive.Log.UnreadableSectorReplaced"), FormatBytesLong(bytesRead)));

               if(consecutiveErrors >= maxConsecutiveErrors)
                  throw new IOException(string.Format(L.Get("SafeDestructive.Error.TooManyUnreadableSectors"), consecutiveErrors));
            }
            else
            {
               consecutiveErrors = 0;
            }

            await targetStream.WriteAsync(buffer.AsMemory(0, bytesReadNow), ct);
            backupHash.AppendData(buffer, 0, bytesReadNow);
            bytesRead += bytesReadNow;
            _phaseBytesProcessed += bytesReadNow;

            BackupBytesWritten = bytesRead;
            BackupBytesWrittenText = FormatBytesLong(bytesRead);
            BackupCurrentSectorText = Tf("SafeDestructive.Progress.Block", "Blok {0:N0} / {1:N0}", bytesRead / blockSize, totalSize / blockSize);

            double backupProgress = totalSize > 0 ? (double)bytesRead / totalSize * 100 : 0;
            BackupProgress = backupProgress;
            BackupProgressText = $"{backupProgress:F0}%";
            OverallProgress = ScaleWorkflowProgress(0, GetBackupWeight(), backupProgress);
            OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", $"{OverallProgress:F0}");

            UpdatePhaseSpeedAndEta(ref _phaseStartTime, ref _phaseBytesProcessed,
                out var speed, out var elapsed, out var eta);
            BackupSpeedText = speed;
            BackupElapsedText = elapsed;
            BackupEtaText = eta;

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct);
         }
      }
      catch(InvalidOperationException)
      {
         // Device disappeared - rethrow to be caught by StartWorkflowAsync
         throw;
      }
      catch(IOException ex) when(IsDeviceDisappearedError(ex))
      {
         throw new InvalidOperationException(
             L.Get("SafeDestructive.Error.SourceDisappearedDuringBackup"), ex);
      }

      _backupTotalBytes = bytesRead;
      _backupSha256 = Convert.ToHexString(backupHash.GetHashAndReset());

      if(unreadableBytes > 0)
         Log(string.Format(L.Get("SafeDestructive.Log.UnreadableBytesReplaced"), FormatBytesLong(unreadableBytes)));

      // Write manifest
      var manifest = new
      {
         SourceDrive = DiskPath,
         SourceModel = DiskDisplayName,
         BackupDate = DateTime.Now.ToString("O"),
         Mode = "RawImage",
         TotalBytes = bytesRead,
         BlockSize = blockSize,
         UnreadableBytes = unreadableBytes,
         Sha256 = _backupSha256
      };
      using var manifestStream = File.OpenWrite(_backupManifestPath);
      await JsonSerializer.SerializeAsync(manifestStream, manifest, _jsonOptions, ct);

      // A readable image with zero-filled source failures is NOT a lossless backup.
      // Never start an automatic destructive test when any source bytes were unreadable.
      if (unreadableBytes > 0)
         throw new InvalidOperationException(Tf("SafeDestructive.Error.BackupContainsPadding",
            "Záloha obsahuje {0} náhradních nul za nečitelné bloky. Obraz byl zachován pro záchranu dat, ale destruktivní test je zakázán: původní data nelze bezpečně obnovit.",
            FormatBytesLong(unreadableBytes)));


      await VerifyBackupImageAsync(_backupImagePath, _backupDataStartOffset, _backupTotalBytes, _backupSha256, ct);

      Log(string.Format(L.Get("SafeDestructive.Log.BackupCompletedVerified"), FormatBytesLong(bytesRead)));
      StatusMessage = L.Get("SafeDestructive.Status.BackupDone");
   }

   // ──────────────────────────────────────────────
   //  Phase 2: Destructive Test
   // ──────────────────────────────────────────────

   private async Task RunTestPhaseAsync(CancellationToken ct)
   {
      TryRecoveryUpdate(j => j.Checkpoint("DestructiveTest", 0, DiskTotalBytes, 0));
      Phase = SafeDestructivePhase.Test;
      CurrentPhaseName = L.Get("SafeDestructive.Phase.DestructiveTest");
      CurrentPhaseIcon = "🧪";
      StatusMessage = L.Get("SafeDestructive.Status.RunningTest");

      if(SelectedDrive == null) return;

      // Start live temperature monitoring (non-blocking SMART polling)
      _temperatureMonitor.Start(
         SelectedDrive.Path,
         SelectedDrive.SupportsSmart,
         _smartBefore?.DeviceType,
         ResolveSmartTemperatureThreshold(_smartBefore));

      // Build test phases
      TestPhases.Clear();
      var phases = new[]
      {
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Sanitize.Write1"), Icon = "🧹", PhaseIndex = 0 },
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Sanitize.Read1"), Icon = "🧹", PhaseIndex = 1 },
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.SeekFS"), Icon = "↔️", PhaseIndex = 2 },
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.SeekRND"), Icon = "🎲", PhaseIndex = 3 },
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Phase.SeekSKIP"), Icon = "⏭️", PhaseIndex = 4 },
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Sanitize.Write2"), Icon = "🧹", PhaseIndex = 5 },
            new TestPhaseViewModel { Name = L.Get("DestructiveTest.Sanitize.Read2"), Icon = "🧹", PhaseIndex = 6 }
        };
      foreach(var p in phases) TestPhases.Add(p);

      int totalPhases = phases.Length;
      double testStart = GetBackupWeight() / 100d;
      double testWeight = GetTestWeight() / 100d;
      double phaseWeight = testWeight / totalPhases;

      // Keep write and verification together on the platform sanitizer's original handle.
      await RunSanitizePassAsync(0, SanitizePass1WritePoints, SanitizePass1ReadPoints, phaseWeight, testStart, ct);
      ct.ThrowIfCancellationRequested();

      // ── Seek Full Stroke ──
      await RunSeekPhaseAsync(2, SeekTestType.FullStroke, SeekFullStrokePoints, phaseWeight, testStart + phaseWeight * 2, ct);
      if(ct.IsCancellationRequested) return;

      // ── Seek Random ──
      await RunSeekPhaseAsync(3, SeekTestType.Random, SeekRandomPoints, phaseWeight, testStart + phaseWeight * 3, ct);
      if(ct.IsCancellationRequested) return;

      // ── Seek Skip ──
      await RunSeekPhaseAsync(4, SeekTestType.Skip, SeekSkipPoints, phaseWeight, testStart + phaseWeight * 4, ct);
      if(ct.IsCancellationRequested) return;

      HasSeekCharts = true;
      RebuildSeekChart();

      await RunSanitizePassAsync(5, SanitizePass2WritePoints, SanitizePass2ReadPoints, phaseWeight, testStart + phaseWeight * 5, ct);
      ct.ThrowIfCancellationRequested();

      // Capture post-test SMART (only if drive supports SMART)
      if(SelectedDrive.SupportsSmart)
      {
         try
         {
            _smartAfter = await _smartaProvider.GetSmartaDataAsync(SelectedDrive.Path, ct);
         }
         catch
         {
            _smartAfter = null;
         }
      }
      else
      {
         _smartAfter = null;
      }

      _temperatureMonitor.StopMonitoring();
      StatusMessage = L.Get("SafeDestructive.Status.TestDoneRestoring");
   }

   private async Task RunSanitizePassAsync(int writeIndex,
       ObservableCollection<ObservablePoint> writePoints, ObservableCollection<ObservablePoint> readPoints,
       double phaseWeight, double baseProgress, CancellationToken ct)
   {
      await VerifyConfirmedTargetAsync(DiskPath, ct);
      var path = DiskPath;
      var capacity = _confirmedTarget!.Capacity;
      var writePhase = TestPhases[writeIndex];
      var readPhase = TestPhases[writeIndex + 1];
      writePhase.Status = TestPhaseStatus.Running;
      TestPhaseProgress = 0;
      TestPhaseDetail = L.Get("SafeDestructive.Phase.Write");
      SanitizeTotalBytes = capacity;
      SanitizeTotalBytesText = FormatBytesLong(capacity);
      SanitizeBytesWritten = SanitizeBytesRead = 0;
      SanitizeBytesWrittenText = SanitizeBytesReadText = FormatBytesLong(0);
      writePoints.Clear();
      readPoints.Clear();
      RebuildSanitizeChart();

      var counters = new SanitizationPassCounters(capacity);
      var writeSamples = new ProgressSpeedSampleBuffer(200);
      var readSamples = new ProgressSpeedSampleBuffer(200);
      var phaseStarted = DateTime.UtcNow;
      var reading = false;
      var active = true;
      var recoveryVisible = false;
      TryRecoveryUpdate(j => j.Checkpoint("Sanitize_" + writeIndex + "_write", 0, capacity, 0));

      // The service runs on a worker. Progress callbacks must never block the measurement
      // thread waiting for the UI: enqueue actions for ordered draining on the UI thread.
      var uiActions = _uiActions ??= new NonBlockingUiActionDispatcher(action => Dispatcher.UIThread.Post(action));
      var reporter = new SafePassProgress(p =>
      {
         uiActions.Post(() =>
         {
            if (_disposed || !active) return;
            if (p.RecoveryState != SanitizationRecoveryState.None)
            {
               if (!recoveryVisible) _temperatureMonitor.StopMonitoring();
               recoveryVisible = true;
               TestPhaseDetail = StatusMessage = L.Get("DestructiveTest.Recovery." + p.RecoveryState);
               TestEtaText = "—";
               return; // Recovery status is not a measurement.
            }
            if (ct.IsCancellationRequested) return;
            if (recoveryVisible && p.IsReadVerifyPhase && !p.IsStalled)
            {
               recoveryVisible = false;
               StatusMessage = L.Get("SafeDestructive.Status.RunningTest");
               if (SelectedDrive is { } drive)
                  _temperatureMonitor.Start(drive.Path, drive.SupportsSmart,
                     _smartBefore?.DeviceType, ResolveSmartTemperatureThreshold(_smartBefore));
            }
            if (!p.IsWritePhase && !p.IsReadVerifyPhase)
            {
               if (!string.IsNullOrWhiteSpace(p.StatusDetail)) TestPhaseDetail = p.StatusDetail;
               return;
            }
            if (reading && !p.IsReadVerifyPhase) return;
            if (p.IsReadVerifyPhase && !reading)
            {
               reading = true;
               phaseStarted = DateTime.UtcNow;
               writePhase.Status = counters.Written == capacity
                  ? TestPhaseStatus.Completed : TestPhaseStatus.Failed;
               readPhase.Status = TestPhaseStatus.Running;
            }

            counters.Observe(p);
            var phase = reading ? readPhase : writePhase;
            var bytes = reading ? counters.Read : counters.Written;
            var percent = bytes * 100d / capacity;
            var phaseIndex = writeIndex + (reading ? 1 : 0);
            phase.ProgressPercent = percent;
            TestPhaseProgress = percent;
            TestPhaseDetail = p.StatusDetail ?? (reading ? L.Get("SafeDestructive.Phase.Read") : L.Get("SafeDestructive.Phase.Write"));
            TestCurrentSpeedText = p.IsStalled ? "0 MiB/s" : $"{p.CurrentSpeedMBps:F1} MiB/s";
            TestElapsedText = (DateTime.UtcNow - phaseStarted).ToString(@"hh\:mm\:ss");
            TestEtaText = p.EstimatedTimeRemaining?.ToString(@"hh\:mm\:ss") ?? "—";
            SanitizeBytesWritten = counters.Written;
            SanitizeBytesRead = counters.Read;
            SanitizeBytesWrittenText = FormatBytesLong(counters.Written);
            SanitizeBytesReadText = FormatBytesLong(counters.Read);
            OverallProgress = (baseProgress + phaseWeight * ((reading ? 1 : 0) + percent / 100)) * 100;
            OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", $"{OverallProgress:F0}");
            TryRecoveryUpdate(j => j.Checkpoint("Sanitize_" + phaseIndex + (reading ? "_read" : "_write"),
                bytes, capacity, percent, p.Errors));

            if (p.CurrentSpeedMBps > 0 || p.IsStalled)
            {
               var samples = reading ? readSamples : writeSamples;
               var points = reading ? readPoints : writePoints;
               samples.Add(new SpeedSample
               {
                  Timestamp = DateTime.UtcNow, ProgressPercent = percent, BytesProcessed = bytes,
                  SpeedMBps = p.CurrentSpeedMBps, IsStalled = p.IsStalled,
                  Phase = reading ? "Read" : "Write"
               });
               var hadPoints = points.Count > 0;
               while (points.Count > samples.ActiveStartIndex) points.RemoveAt(points.Count - 1);
               for (var i = samples.ActiveStartIndex; i < samples.Count; i++)
               {
                  var sample = samples.Samples[i];
                  points.Add(new ObservablePoint(sample.ProgressPercent, sample.SpeedMBps));
               }
               if (!hadPoints) RebuildSanitizeChart();
            }
         });
      });

      try
      {
         var result = await Task.Run(() => SafeSanitizationPass.RunAsync(
             _sanitizationService, path, capacity, reporter, ct, CurrentSanitizationTarget()), ct);
         counters.ObserveResult(result);
         SanitizeBytesWritten = counters.Written;
         SanitizeBytesRead = counters.Read;
         SanitizeBytesWrittenText = FormatBytesLong(counters.Written);
         SanitizeBytesReadText = FormatBytesLong(counters.Read);
         writePhase.Status = readPhase.Status = TestPhaseStatus.Completed;
         writePhase.ProgressPercent = readPhase.ProgressPercent = TestPhaseProgress = 100;
         OverallProgress = (baseProgress + 2 * phaseWeight) * 100;
         OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", $"{OverallProgress:F0}");
         TryRecoveryUpdate(j => j.Checkpoint("Sanitize_" + (writeIndex + 1) + "_read", capacity, capacity, 100));
         RebuildSanitizeChart();
         Log(string.Format(L.Get("SafeDestructive.Log.SanitizeCompleted"), writeIndex + 1, "write / verify", FormatBytesLong(capacity)));
      }
      catch
      {
         // The shared service has returned (including drainage of pending I/O).
         // Only then may the outer workflow attempt verified emergency restoration.
         if (reading) readPhase.Status = TestPhaseStatus.Failed;
         else writePhase.Status = TestPhaseStatus.Failed;
         throw;
      }
      finally { active = false; }
   }

   private DiskChecker.Core.Models.SanitizationTargetIdentity? CurrentSanitizationTarget() =>
      _confirmedTarget is { } target
         ? new DiskChecker.Core.Models.SanitizationTargetIdentity(
            target.Path, target.Capacity, target.Serial, target.SerialFromSmart, target.OsSerial,
            target.UseEliminationIdentity)
         : null;

   private sealed class SafePassProgress(Action<SanitizationProgress> report) : IProgress<SanitizationProgress>
   {
      public void Report(SanitizationProgress value) => report(value);
   }

   private async Task RunSeekPhaseAsync(int phaseIndex, SeekTestType seekType,
       ObservableCollection<ObservablePoint> points, double phaseWeight, double baseProgress,
       CancellationToken ct)
   {
      var phase = TestPhases[phaseIndex];
      phase.Status = TestPhaseStatus.Running;
      TestPhaseProgress = 0;
      TestPhaseDetail = $"Seek test: {seekType}...";

      _phaseStartTime = DateTime.UtcNow;
      _phaseBytesProcessed = 0;

      if(SelectedDrive == null) return;

      var result = await _seekTestService.RunWithRecommendationAsync(
          SelectedDrive,
          preferredType: seekType,
          progressCallback: progress =>
          {
             double phaseProgress = progress.PercentComplete;
             TestPhaseProgress = phaseProgress;
             phase.ProgressPercent = phaseProgress;

             if(progress.LatestSample != null)
             {
                points.Add(new ObservablePoint(progress.SeeksCompleted, progress.LatestSample.LatencyMs));
             }

             TestCurrentSpeedText = $"{progress.CurrentAverageLatencyMs:F2} ms";
             TestElapsedText = $"{(int)(DateTime.UtcNow - _phaseStartTime).TotalHours:D2}:{(DateTime.UtcNow - _phaseStartTime).Minutes:D2}:{(DateTime.UtcNow - _phaseStartTime).Seconds:D2}";

             OverallProgress = baseProgress * 100 + (phaseProgress / 100 * phaseWeight) * 100;
             OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", $"{OverallProgress:F0}");
          },
          cancellationToken: ct);

      phase.Status = result.IsCompleted ? TestPhaseStatus.Completed : TestPhaseStatus.Failed;
      phase.ProgressPercent = 100;
      Log(string.Format(L.Get("SafeDestructive.Log.SeekCompleted"), seekType, result.AverageLatencyMs, result.P95LatencyMs, result.ErrorCount));
   }

   // ──────────────────────────────────────────────
   //  Phase 1b: VHDx Backup (VhdxOnly mode)
   // ──────────────────────────────────────────────

   private async Task RunVhdxBackupPhaseAsync(CancellationToken ct)
   {
      _verifiedBackupRoot = BackupTargetPath;
      await VerifyBackupDestinationAsync(_verifiedBackupRoot, ct);
      TryRecoveryUpdate(j => j.Checkpoint("BackupVhdx", 0, DiskTotalBytes, 0));
      Phase = SafeDestructivePhase.Backup;
      CurrentPhaseName = L.Get("SafeDestructive.Phase.VhdxBackup");
      CurrentPhaseIcon = "💾";
      StatusMessage = L.Get("SafeDestructive.Status.CreatingVhdx");
      OverallProgress = 0;
      OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", 0);

      if(SelectedDrive == null) return;

      var destinationRoot = _verifiedBackupRoot ?? throw new IOException("Backup destination has not been verified.");
      var backupRoot = Path.Combine(destinationRoot, $"DiskChecker_VhdxBackup_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}");
      Directory.CreateDirectory(backupRoot);
      _backupImagePath = Path.Combine(backupRoot, "disk_image.vhdx");
      _backupManifestPath = Path.Combine(backupRoot, "backup_manifest.json");
      VhdxBackupPath = _backupImagePath;
      VhdxBackupPathText = _backupImagePath;
      VhdxBackupVerified = false;

      Log(string.Format(L.Get("SafeDestructive.Log.VhdxBackupPath"), _backupImagePath));

      // Use 1 MiB blocks for speed
      const int blockSize = 1024 * 1024;
      var buffer = new byte[blockSize];
      long totalSize = DiskTotalBytes;
      long bytesRead = 0;
      long unreadableBytes = 0;
      int consecutiveErrors = 0;
      const int maxConsecutiveErrors = 64;
      _phaseStartTime = DateTime.UtcNow;
      _phaseBytesProcessed = 0;
      _backupVerified = false;
      BackupVerificationText = "";
      BackupProgress = 0;
      BackupProgressText = "0%";
      using var backupHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

      var dataStartOffset = VhdxImageUtility.CalculateDataStartOffset(totalSize);
      _backupDataStartOffset = dataStartOffset;
      var requiredBytes = VhdxImageUtility.CalculateRequiredFileBytes(totalSize);
      if(BackupTargetFreeBytes < requiredBytes)
         throw new IOException(string.Format(L.Get("SafeDestructive.Error.VhdxNotEnoughSpace"), FormatBytesLong(requiredBytes), FormatBytesLong(BackupTargetFreeBytes)));

      // Write VHDx header + BAT — fixed VHDx, all blocks pre-allocated
      await VhdxImageUtility.WriteFixedHeaderAsync(_backupImagePath, totalSize, ct);

      using var sourceStream = new FileStream(DiskPath, FileMode.Open, FileAccess.Read,
          FileShare.Read, blockSize, FileOptions.SequentialScan);
      using var targetStream = new FileStream(_backupImagePath, FileMode.Open, FileAccess.Write,
          FileShare.Read, blockSize, FileOptions.SequentialScan);

      try
      {
         while(bytesRead < totalSize)
         {
            ct.ThrowIfCancellationRequested();

            int bytesToRead = (int)Math.Min(blockSize, totalSize - bytesRead);
            int bytesReadNow = 0;
            bool blockReadable = true;

            try
            {
               sourceStream.Position = bytesRead;
               bytesReadNow = await sourceStream.ReadAsync(buffer.AsMemory(0, bytesToRead), ct);
            }
            catch(IOException ex) when(IsDeviceDisappearedError(ex))
            {
               throw new InvalidOperationException(
                   Tf("SafeDestructive.Error.SourceDisappearedDuringVhdxBackup",
                      "❌ Zdrojové zařízení zmizelo během VHDx zálohování (pozice {0}). Zkontrolujte připojení disku a opakujte operaci.",
                      FormatBytesLong(bytesRead)), ex);
            }
            catch(IOException)
            {
               blockReadable = false;
            }
            catch(UnauthorizedAccessException)
            {
               blockReadable = false;
            }

            if(!blockReadable || bytesReadNow == 0)
            {
               // Unreadable sector — write zeros and log
               Array.Clear(buffer, 0, bytesToRead);
               bytesReadNow = bytesToRead;
               unreadableBytes += bytesToRead;
               consecutiveErrors++;

               if(consecutiveErrors == 1)
                  Log(string.Format(L.Get("SafeDestructive.Log.UnreadableSectorReplaced"), FormatBytesLong(bytesRead)));

               if(consecutiveErrors >= maxConsecutiveErrors)
                  throw new IOException(string.Format(L.Get("SafeDestructive.Error.TooManyUnreadableSectors"), consecutiveErrors));
            }
            else
            {
               consecutiveErrors = 0;
            }

            // Write data at the correct offset in the fixed VHDx
            targetStream.Position = dataStartOffset + bytesRead;
            await targetStream.WriteAsync(buffer.AsMemory(0, bytesReadNow), ct);
            backupHash.AppendData(buffer, 0, bytesReadNow);
            bytesRead += bytesReadNow;
            _phaseBytesProcessed += bytesReadNow;

            BackupBytesWritten = bytesRead;
            BackupBytesWrittenText = FormatBytesLong(bytesRead);
            BackupCurrentSectorText = Tf("SafeDestructive.Progress.Block", "Blok {0:N0} / {1:N0}", bytesRead / blockSize, totalSize / blockSize);

            double backupProgress = totalSize > 0 ? (double)bytesRead / totalSize * 100 : 0;
            BackupProgress = backupProgress;
            BackupProgressText = $"{backupProgress:F0}%";
            OverallProgress = ScaleWorkflowProgress(0, GetBackupWeight(), backupProgress);
            OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", $"{OverallProgress:F0}");

            UpdatePhaseSpeedAndEta(ref _phaseStartTime, ref _phaseBytesProcessed,
                out var speed, out var elapsed, out var eta);
            BackupSpeedText = speed;
            BackupElapsedText = elapsed;
            BackupEtaText = eta;

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct);
         }
      }
      catch(InvalidOperationException)
      {
         throw;
      }
      catch(IOException ex) when(IsDeviceDisappearedError(ex))
      {
         throw new InvalidOperationException(
             L.Get("SafeDestructive.Error.SourceDisappearedDuringVhdxBackup"), ex);
      }

      _backupTotalBytes = bytesRead;
      _backupSha256 = Convert.ToHexString(backupHash.GetHashAndReset());

      if(unreadableBytes > 0)
         Log(string.Format(L.Get("SafeDestructive.Log.UnreadableBytesReplaced"), FormatBytesLong(unreadableBytes)));

      await targetStream.FlushAsync(ct);
      targetStream.Dispose();
      VhdxImageUtility.ValidateFixedImageLength(_backupImagePath, totalSize);

      // Write manifest
      var manifest = new
      {
         SourceDrive = DiskPath,
         SourceModel = DiskDisplayName,
         BackupDate = DateTime.Now.ToString("O"),
         Mode = "VhdxImage",
         ImageFormat = "VHDx Fixed (mountable)",
         MountableImage = _backupImagePath,
         TotalBytes = bytesRead,
         BlockSize = blockSize,
         ImageFileBytes = new FileInfo(_backupImagePath).Length,
         VirtualDiskBytes = totalSize,
         UnreadableBytes = unreadableBytes,
         DataStartOffset = dataStartOffset,
         Sha256 = _backupSha256,
         Note = L.Get("SafeDestructive.VhdxNote")
      };
      using var manifestStream = File.OpenWrite(_backupManifestPath);
      await JsonSerializer.SerializeAsync(manifestStream, manifest, _jsonOptions, ct);

      // A readable image with zero-filled source failures is NOT a lossless backup.
      // Never start an automatic destructive test when any source bytes were unreadable.
      if (unreadableBytes > 0)
         throw new InvalidOperationException(Tf("SafeDestructive.Error.BackupContainsPadding",
            "Záloha obsahuje {0} náhradních nul za nečitelné bloky. Obraz byl zachován pro záchranu dat, ale destruktivní test je zakázán: původní data nelze bezpečně obnovit.",
            FormatBytesLong(unreadableBytes)));


      await VerifyBackupImageAsync(_backupImagePath, _backupDataStartOffset, _backupTotalBytes, _backupSha256, ct);
      VhdxBackupVerified = true;

      Log(string.Format(L.Get("SafeDestructive.Log.VhdxBackupCompletedVerified"), FormatBytesLong(bytesRead)));
      StatusMessage = L.Get("SafeDestructive.Status.VhdxBackupCompletedVerified");
   }

   // ──────────────────────────────────────────────
   //  Phase 3: Raw Restore
   // ──────────────────────────────────────────────

   private async Task RunRestorePhaseAsync(CancellationToken ct)
   {
      TryRecoveryUpdate(j => j.Checkpoint("RestoreSource", 0, _backupTotalBytes, 0));
      Phase = SafeDestructivePhase.Restore;
      CurrentPhaseName = L.Get("SafeDestructive.Phase.RestoreRaw");
      CurrentPhaseIcon = "🔄";
      StatusMessage = L.Get("SafeDestructive.Status.Restoring");

      if(_backupImagePath == null || !File.Exists(_backupImagePath))
         throw new InvalidOperationException(T("SafeDestructive.Error.BackupNotFound", "Záloha nebyla nalezena."));

      // Never write an image back onto the target unless the verified checksum
      // still matches right now (also protects emergency restore after long runs).
      await VerifyBackupImageBeforeRestoreAsync(ct);

      RestoreImagePath = _backupImagePath;
      Log(Tf("SafeDestructive.Log.RestoreSource", "Obnova ← {0}", _backupImagePath));

      // Use 1 MiB blocks for speed (was 4 KiB)
      const int blockSize = 1024 * 1024;
      var buffer = new byte[blockSize];
      long totalSize = _backupTotalBytes;
      long bytesWritten = 0;
      RestoreProgress = 0;
      RestoreProgressText = "0%";
      _phaseStartTime = DateTime.UtcNow;
      _phaseBytesProcessed = 0;

      using var sourceStream = new FileStream(_backupImagePath, FileMode.Open, FileAccess.Read,
          FileShare.Read, blockSize, FileOptions.SequentialScan);
      if(_backupDataStartOffset > 0)
         sourceStream.Position = _backupDataStartOffset;
      // Applies to ordinary and emergency restoration. A recycled path is not
      // authorization to write the saved image onto a different drive.
      await VerifyConfirmedTargetAsync(DiskPath, ct);
      using var targetStream = new FileStream(DiskPath, FileMode.Open, FileAccess.Write,
          FileShare.Read, 1, FileOptions.SequentialScan | FileOptions.WriteThrough);

      try
      {
         while(bytesWritten < totalSize)
         {
            ct.ThrowIfCancellationRequested();

            int bytesToRead = (int)Math.Min(blockSize, totalSize - bytesWritten);
            int bytesReadNow = 0;

            try
            {
               bytesReadNow = await sourceStream.ReadAsync(buffer.AsMemory(0, bytesToRead), ct);
            }
            catch(IOException ex) when(IsDeviceDisappearedError(ex))
            {
               throw new InvalidOperationException(
                   Tf("SafeDestructive.Error.SourceDisappearedDuringRestore",
                      "❌ Zdrojové zařízení zmizelo během obnovy (pozice {0}). Zkontrolujte připojení disku a opakujte operaci.",
                      FormatBytesLong(bytesWritten)), ex);
            }

            if(bytesReadNow == 0) break;

            try
            {
               await DiskStreamIoWatchdog.RunAsync(() =>
               {
                  targetStream.Write(buffer, 0, bytesReadNow);
                  return bytesReadNow;
               }, "Restore write", bytesWritten, ReportRestoreWait, ct);
            }
            catch(IOException ex) when(IsDeviceDisappearedError(ex))
            {
               throw new InvalidOperationException(
                   Tf("SafeDestructive.Error.TargetDisappearedDuringRestore",
                      "❌ Cílové zařízení zmizelo během obnovy (pozice {0}). Zkontrolujte připojení disku a opakujte operaci.",
                      FormatBytesLong(bytesWritten)), ex);
            }
            bytesWritten += bytesReadNow;
            _phaseBytesProcessed += bytesReadNow;

            if(bytesWritten % (64L * 1024 * 1024) < bytesReadNow ||
               bytesWritten == totalSize)
            {
               var recoveredPct = totalSize > 0 ? bytesWritten * 100d / totalSize : 0d;
               TryRecoveryUpdate(j => j.Checkpoint(
                  "RestoreSource", bytesWritten, totalSize, recoveredPct));
            }

            RestoreBytesWritten = bytesWritten;
            RestoreBytesWrittenText = FormatBytesLong(bytesWritten);
            RestoreCurrentSectorText = Tf("SafeDestructive.Progress.Block", "Blok {0:N0} / {1:N0}", bytesWritten / blockSize, totalSize / blockSize);

            double restoreProgress = totalSize > 0 ? (double)bytesWritten / totalSize * 100 : 0;
            RestoreProgress = restoreProgress;
            RestoreProgressText = $"{restoreProgress:F0}%";
            OverallProgress = ScaleWorkflowProgress(GetBackupWeight() + GetTestWeight(), GetRestoreWeight(), restoreProgress);
            OverallProgressText = Tf("SafeDestructive.Progress.Total", "Celkem {0}%", $"{OverallProgress:F0}");

            UpdatePhaseSpeedAndEta(ref _phaseStartTime, ref _phaseBytesProcessed,
                out var speed, out var elapsed, out var eta);
            RestoreSpeedText = speed;
            RestoreElapsedText = elapsed;
            RestoreEtaText = eta;

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct);
         }
      }
      catch(InvalidOperationException)
      {
         throw;
      }
      catch(IOException ex) when(IsDeviceDisappearedError(ex))
      {
         throw new InvalidOperationException(
             T("SafeDestructive.Error.DeviceDisappearedDuringRestore", "❌ Zařízení zmizelo během obnovy. Zkontrolujte připojení disku a opakujte operaci."), ex);
      }

      if(bytesWritten != totalSize)
         throw new IOException(Tf("SafeDestructive.Error.RestoreIncomplete", "Obnova zapsala jen {0} z {1}.", FormatBytesLong(bytesWritten), FormatBytesLong(totalSize)));

      // Flush and close the writer before independent raw readback.
      await DiskStreamIoWatchdog.RunAsync(() =>
      {
         targetStream.Flush(flushToDisk: true);
         return true;
      }, "Restore flush", bytesWritten, ReportRestoreWait, ct);
      targetStream.Dispose();
      await VerifyConfirmedTargetAsync(DiskPath, ct);
      await VerifyRestoredDiskAsync(ct);
      _restoreCompleted = true;
      TryRecoveryUpdate(j => j.SetPhaseMetadata("RestorationVerified", "true"));
      TryRecoveryUpdate(j => j.Checkpoint("RestoreVerified", totalSize, totalSize, 100));

      Log(Tf("SafeDestructive.Log.RestoreCompletedVerified", "Obnova dokončena a ověřena: {0}", FormatBytesLong(bytesWritten)));
      StatusMessage = L.Get("SafeDestructive.Status.RestoreDone");
   }

   // ──────────────────────────────────────────────
   //  Phase 4: Create Partition (VhdxOnly mode)
   // ──────────────────────────────────────────────

   private async Task RunPartitionPhaseAsync(CancellationToken ct)
   {
      Phase = SafeDestructivePhase.Partition;
      CurrentPhaseName = L.Get("DestructiveTest.Phase.Partition");
      CurrentPhaseIcon = "📋";
      StatusMessage = T("SafeDestructive.Status.CreatingPartition", "Vytvářím oddíl na disku...");

      if(SelectedDrive == null) return;

      Log(Tf("SafeDestructive.Log.CreatingPartitionOn", "Vytvářím oddíl na {0}...", DiskPath));

      try
      {
         await VerifyConfirmedTargetAsync(DiskPath, ct);
         var partitionResult = await _sanitizationService.CreatePartitionAsync(
             DiskPath,
             volumeLabel: "Tested",
             format: true,
             progress: new Progress<SanitizationProgress>(p =>
             {
                Dispatcher.UIThread.Post(() =>
                   {
                       if (_disposed) return;
                    OverallProgress = 90 + p.ProgressPercent * 0.10;
                    OverallProgressText = $"{OverallProgress:F0}%";
                    StatusMessage = p.Phase;
                 });
             }),
             ct,
             expectedTarget: CurrentSanitizationTarget());

         if(!partitionResult.Success)
         {
            Log(Tf("SafeDestructive.Log.PartitionFailed", "❌ Vytvoření oddílu selhalo: {0}", partitionResult.ErrorMessage));
         }
         else
         {
            Log(Tf("SafeDestructive.Log.PartitionCreated", "✅ Oddíl vytvořen: {0}", partitionResult.Formatted ? Tf("SafeDestructive.Partition.Formatted", "{0} formátován", partitionResult.FileSystem) : T("SafeDestructive.Partition.NotFormatted", "neformátován")));
         }
      }
      catch(Exception ex)
      {
         Log(Tf("SafeDestructive.Log.PartitionFailed", "❌ Vytvoření oddílu selhalo: {0}", ex.Message));
      }
   }

   // ──────────────────────────────────────────────
   //  Results
   // ──────────────────────────────────────────────

   private async Task BuildResultsAsync()
   {
      var sb = new System.Text.StringBuilder();
      var modeLabel = SelectedMode == SafeDestructiveMode.VhdxOnly ? "VHDx" : SelectedMode == SafeDestructiveMode.ImageRoundTrip ? T("SafeDestructive.Results.Mode.ImageRoundTrip", "Šetrný image round-trip") : T("SafeDestructive.Results.Mode.BackupRestore", "Záloha+Obnova");
      sb.AppendLine(Tf("SafeDestructive.Results.Header", "═══ BEZPEČNÝ DESTRUKTIVNÍ TEST — VÝSLEDKY ({0}) ═══", modeLabel));
      sb.AppendLine(Tf("SafeDestructive.Results.Disk", "Disk: {0}", DiskDisplayName));
      sb.AppendLine(Tf("SafeDestructive.Results.Path", "Cesta: {0}", DiskPath));
      sb.AppendLine(Tf("SafeDestructive.Results.Size", "Velikost: {0}", DiskTotalSizeText));
      sb.AppendLine();

      // Sanitize stats
      if(SanitizePass1WritePoints.Count > 0)
      {
         double avgWrite1 = SanitizePass1WritePoints.Average(p => p.Y ?? 0);
         double avgRead1 = SanitizePass1ReadPoints.Count > 0 ? SanitizePass1ReadPoints.Average(p => p.Y ?? 0) : 0;
         sb.AppendLine(Tf("SafeDestructive.Results.SanitizePass", "🧹 Sanitizace {0}: Write {1:F1} MB/s | Read {2:F1} MB/s", 1, avgWrite1, avgRead1));
      }
      if(SanitizePass2WritePoints.Count > 0)
      {
         double avgWrite2 = SanitizePass2WritePoints.Average(p => p.Y ?? 0);
         double avgRead2 = SanitizePass2ReadPoints.Count > 0 ? SanitizePass2ReadPoints.Average(p => p.Y ?? 0) : 0;
         sb.AppendLine(Tf("SafeDestructive.Results.SanitizePass", "🧹 Sanitizace {0}: Write {1:F1} MB/s | Read {2:F1} MB/s", 2, avgWrite2, avgRead2));
      }

      // Seek stats
      if(SeekFullStrokePoints.Count > 0)
         sb.AppendLine($"🎯 Seek Full Stroke: avg {SeekFullStrokePoints.Average(p => p.Y ?? 0):F2} ms, P95 {Percentile(SeekFullStrokePoints.Select(p => p.Y ?? 0).ToList(), 0.95):F2} ms");
      if(SeekRandomPoints.Count > 0)
         sb.AppendLine($"🎯 Seek Random: avg {SeekRandomPoints.Average(p => p.Y ?? 0):F2} ms, P95 {Percentile(SeekRandomPoints.Select(p => p.Y ?? 0).ToList(), 0.95):F2} ms");
      if(SeekSkipPoints.Count > 0)
         sb.AppendLine($"🎯 Seek Skip: avg {SeekSkipPoints.Average(p => p.Y ?? 0):F2} ms, P95 {Percentile(SeekSkipPoints.Select(p => p.Y ?? 0).ToList(), 0.95):F2} ms");

      ResultsSummary = sb.ToString();

      // SMART delta
      if(_smartBefore != null && _smartAfter != null)
      {
         var deltaSb = new System.Text.StringBuilder();
         deltaSb.AppendLine(T("SafeDestructive.Results.SmartChanges", "═══ SMART ZMĚNY ═══"));

         if(_smartBefore.Temperature != _smartAfter.Temperature)
            deltaSb.AppendLine(Tf("SafeDestructive.Results.SmartTemperature", "🌡 Teplota: {0}°C → {1}°C (Δ {2:+0;-0}°C)", _smartBefore.Temperature, _smartAfter.Temperature, _smartAfter.Temperature - _smartBefore.Temperature));
         if(_smartBefore.ReallocatedSectorCount != _smartAfter.ReallocatedSectorCount)
            deltaSb.AppendLine($"⚠️ Reallocated sectors: {_smartBefore.ReallocatedSectorCount} → {_smartAfter.ReallocatedSectorCount} (Δ {_smartAfter.ReallocatedSectorCount - _smartBefore.ReallocatedSectorCount:+0;-0})");
         if(_smartBefore.PendingSectorCount != _smartAfter.PendingSectorCount)
            deltaSb.AppendLine($"⚠️ Pending sectors: {_smartBefore.PendingSectorCount} → {_smartAfter.PendingSectorCount} (Δ {_smartAfter.PendingSectorCount - _smartBefore.PendingSectorCount:+0;-0})");
         if(_smartBefore.UncorrectableErrorCount != _smartAfter.UncorrectableErrorCount)
            deltaSb.AppendLine($"⚠️ Uncorrectable errors: {_smartBefore.UncorrectableErrorCount} → {_smartAfter.UncorrectableErrorCount} (Δ {_smartAfter.UncorrectableErrorCount - _smartBefore.UncorrectableErrorCount:+0;-0})");
         if(_smartBefore.PowerOnHours != _smartAfter.PowerOnHours)
            deltaSb.AppendLine($"⏱ Power-on hours: {_smartBefore.PowerOnHours} → {_smartAfter.PowerOnHours} (Δ {_smartAfter.PowerOnHours - _smartBefore.PowerOnHours:+0;-0}h)");

         SmartDeltaSummary = deltaSb.ToString();
      }

   }

   // ──────────────────────────────────────────────
   //  Certificate & Session persistence
   // ──────────────────────────────────────────────

   private async Task BuildCertificateAsync()
   {
      if(SelectedDrive == null) return;

      IsGeneratingCertificate = true;
      CertificateProgressText = T("SafeDestructive.Certificate.PreparingData", "Připravuji data certifikátu...");

      var card = await _diskCardRepository.GetByDevicePathAsync(SelectedDrive.Path);
      if(card == null)
      {
         card = new DiskCard
         {
            DevicePath = SelectedDrive.Path,
            ModelName = SelectedDrive.Name ?? DiskDisplayName,
            SerialNumber = SelectedDrive.SerialNumber ?? "",
            Capacity = SelectedDrive.TotalSize,
            DiskType = _smartBefore?.DeviceType ?? "Unknown",
            CreatedAt = DateTime.UtcNow,
            LastTestedAt = DateTime.UtcNow
         };
         card = await _diskCardRepository.CreateAsync(card);
      }

      // Capture all data needed for background computation (avoid cross-thread access)
      var capturedCardId = card.Id;
      var capturedDriveName = SelectedDrive.Name ?? DiskDisplayName;
      var capturedSerial = SelectedDrive.SerialNumber ?? "-";
      var capturedCapacity = DiskTotalSizeText;
      var capturedDiskType = _smartBefore?.DeviceType ?? "HDD";
      var capturedTestType = SelectedMode == SafeDestructiveMode.VhdxOnly
          ? T("SafeDestructive.Certificate.TestType.Vhdx", "Bezpečný destruktivní test (VHDx záloha → test → obnova)")
          : SelectedMode == SafeDestructiveMode.ImageRoundTrip
              ? T("SafeDestructive.Certificate.TestType.ImageRoundTrip", "Šetrný image round-trip test (RAW záloha → obnova → ověření)")
              : T("SafeDestructive.Certificate.TestType.BackupRestore", "Bezpečný destruktivní test (záloha → test → obnova)");
      var capturedTestDuration = DateTime.UtcNow - _workflowStartedAtUtc;
      var capturedSmartAfter = _smartAfter;
      var capturedSmartBefore = _smartBefore;
      var capturedResultsSummary = ResultsSummary;
      var capturedSmartDeltaSummary = SmartDeltaSummary;
      var capturedSelectedMode = SelectedMode;

      // Capture chart data for background processing
      var capturedSeekFullStroke = SeekFullStrokePoints.ToList();
      var capturedSeekRandom = SeekRandomPoints.ToList();
      var capturedSeekSkip = SeekSkipPoints.ToList();
      var capturedSanitizePass1Write = SanitizePass1WritePoints.ToList();
      var capturedSanitizePass1Read = SanitizePass1ReadPoints.ToList();
      var capturedSanitizePass2Write = SanitizePass2WritePoints.ToList();
      var capturedSanitizePass2Read = SanitizePass2ReadPoints.ToList();

      CertificateProgressText = T("SafeDestructive.Certificate.CalculatingMetrics", "Počítám metriky a známky...");

      // Run heavy computations on background thread to keep UI responsive
      var cert = await Task.Run(() =>
      {
         var c = new DiskCertificate
         {
            CertificateNumber = $"SAFE-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..24],
            DiskCardId = capturedCardId,
            GeneratedAt = DateTime.UtcNow,
            GeneratedBy = Environment.UserName,
            DiskModel = capturedDriveName,
            SerialNumber = capturedSerial,
            Capacity = capturedCapacity,
            DiskType = capturedDiskType,
            TestType = capturedTestType,
            TestDuration = capturedTestDuration,
            Grade = CalculateSafeGrade(),
            Score = CalculateSafeScore(),
            HealthStatus = DetermineSafeHealthStatus(),
            Status = CertificateStatus.Active,
            Recommended = true,
            Notes = capturedSelectedMode == SafeDestructiveMode.VhdxOnly
                   ? Tf("SafeDestructive.Notes.Vhdx", "Bezpečný destruktivní test: VHDx záloha → test → obnova.\n{0}", capturedResultsSummary)
                   : capturedSelectedMode == SafeDestructiveMode.ImageRoundTrip
                       ? Tf("SafeDestructive.Notes.ImageRoundTrip", "Šetrný image round-trip: RAW záloha → ověření → obnova → ověření bez opakované sanitizace.\n{0}", capturedResultsSummary)
                       : Tf("SafeDestructive.Notes.BackupRestore", "Bezpečný destruktivní test: záloha → test → obnova.\n{0}", capturedResultsSummary),
            SmartPassed = capturedSmartAfter?.ReallocatedSectorCount == 0 && capturedSmartAfter?.PendingSectorCount == 0,
            PowerOnHours = capturedSmartAfter?.PowerOnHours ?? capturedSmartBefore?.PowerOnHours ?? 0,
            ReallocatedSectors = capturedSmartAfter?.ReallocatedSectorCount ?? capturedSmartBefore?.ReallocatedSectorCount ?? 0,
            PendingSectors = capturedSmartAfter?.PendingSectorCount ?? capturedSmartBefore?.PendingSectorCount ?? 0,
            SanitizationPerformed = true,
            SanitizationMethod = "Zero-fill + verify (2×) - safe mode",
            DataVerified = _backupVerified && _restoreCompleted,
            ErrorCount = 0,
            TemperatureRange = $"{capturedSmartBefore?.Temperature ?? 0}-{capturedSmartAfter?.Temperature ?? 0}°C",
            SmartDeltaSummary = capturedSmartDeltaSummary
         };

         // Seek metrics
         var allSeekPoints = capturedSeekFullStroke.Concat(capturedSeekRandom).Concat(capturedSeekSkip)
               .Select(p => p.Y ?? 0).Where(y => y > 0).OrderBy(y => y).ToList();
         if(allSeekPoints.Count > 0)
         {
            c.SeekAvgLatencyMs = allSeekPoints.Average();
            c.SeekMinLatencyMs = allSeekPoints.Min();
            c.SeekMaxLatencyMs = allSeekPoints.Max();
            c.SeekP95LatencyMs = Percentile(allSeekPoints, 0.95);
            c.SeekP99LatencyMs = Percentile(allSeekPoints, 0.99);
            var orderedSamples = capturedSeekFullStroke
               .Concat(capturedSeekRandom).Concat(capturedSeekSkip).ToList();
            c.SeekTotalCount = orderedSamples.Count;
            c.SeekLatencyPoints = DownsampleCertificateSeries(orderedSamples);
         }

         // Sanitize metrics
         if(capturedSanitizePass1Write.Count > 0)
            c.Sanitize1AvgWriteMBps = capturedSanitizePass1Write.Average(p => p.Y ?? 0);
         if(capturedSanitizePass1Read.Count > 0)
            c.Sanitize1AvgReadMBps = capturedSanitizePass1Read.Average(p => p.Y ?? 0);
         if(capturedSanitizePass2Write.Count > 0)
            c.Sanitize2AvgWriteMBps = capturedSanitizePass2Write.Average(p => p.Y ?? 0);
         if(capturedSanitizePass2Read.Count > 0)
            c.Sanitize2AvgReadMBps = capturedSanitizePass2Read.Average(p => p.Y ?? 0);

         // PDF charts must include bounded measured series, not just averages.
         c.Sanitize1WritePoints = DownsampleCertificateSeries(capturedSanitizePass1Write);
         c.Sanitize1ReadPoints = DownsampleCertificateSeries(capturedSanitizePass1Read);
         c.Sanitize2WritePoints = DownsampleCertificateSeries(capturedSanitizePass2Write);
         c.Sanitize2ReadPoints = DownsampleCertificateSeries(capturedSanitizePass2Read);
         c.WriteProfilePoints = c.Sanitize2WritePoints.Count > 0
            ? c.Sanitize2WritePoints : c.Sanitize1WritePoints;
         c.ReadProfilePoints = c.Sanitize2ReadPoints.Count > 0
            ? c.Sanitize2ReadPoints : c.Sanitize1ReadPoints;
         c.AvgWriteSpeed = c.Sanitize2AvgWriteMBps ?? c.Sanitize1AvgWriteMBps ?? 0;
         c.AvgReadSpeed = c.Sanitize2AvgReadMBps ?? c.Sanitize1AvgReadMBps ?? 0;
         c.MaxWriteSpeed = c.WriteProfilePoints.Count > 0
            ? c.WriteProfilePoints.Max() : c.AvgWriteSpeed;
         c.MaxReadSpeed = c.ReadProfilePoints.Count > 0
            ? c.ReadProfilePoints.Max() : c.AvgReadSpeed;

         return c;
      });

      Certificate = cert;
      IsGeneratingCertificate = false;
      CertificateProgressText = string.Empty;
   }

   /// <summary>
   /// Samples a bounded number of real measurements in source order rather
   /// than using sorted percentiles as a synthetic graph.
   /// </summary>
   internal static List<double> DownsampleCertificateSeries(
      IReadOnlyList<ObservablePoint> source, int maximumPoints = 32)
   {
      ArgumentNullException.ThrowIfNull(source);
      ArgumentOutOfRangeException.ThrowIfLessThan(maximumPoints, 1);
      var count = Math.Min(source.Count, maximumPoints);
      var result = new List<double>(count);
      for(var i = 0; i < count; i++)
      {
         var sourceIndex = (int)((long)i * source.Count / count);
         result.Add(source[sourceIndex].Y ?? 0);
      }
      return result;
   }

   private DiskCertificate? Certificate { get; set; }

   /// <summary>
   /// Recovery checkpoint I/O is best effort once a dangerous physical
   /// operation has started. A sidecar failure must never interrupt emergency
   /// restoration or be mistaken for a raw-device failure.
   /// </summary>
   private void TryRecoveryUpdate(Action<LongTestRecoveryJournal> update)
   {
      if(_recoveryJournal == null) return;
      try
      {
         update(_recoveryJournal);
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or
         InvalidDataException or InvalidOperationException)
      {
         System.Diagnostics.Trace.TraceWarning(
             "Safe destructive recovery checkpoint retained: " + ex.Message);
      }
   }

   private async Task<bool> SaveTestSessionAsync()
   {
      try
      {
         if(SelectedDrive == null || Certificate == null) return false;

         var card = await _diskCardRepository.GetByDevicePathAsync(SelectedDrive.Path);
         if(card == null)
         {
            // Card must exist before we can attach a test session to it.
            // Create it now so the foreign key is valid.
            card = new DiskCard
            {
               DevicePath = SelectedDrive.Path,
               ModelName = SelectedDrive.Name ?? DiskDisplayName,
               SerialNumber = SelectedDrive.SerialNumber ?? "",
               Capacity = SelectedDrive.TotalSize,
               DiskType = _smartBefore?.DeviceType ?? "Unknown",
               CreatedAt = DateTime.UtcNow,
               LastTestedAt = DateTime.UtcNow
            };
            card = await _diskCardRepository.CreateAsync(card);
         }

         var session = new TestSession
         {
            DiskCardId = card.Id,
            SessionId = _recoveryJournal?.RunId ?? Guid.NewGuid(),
            TestType = TestType.AbsoluteDestructive,
            StartedAt = DateTime.UtcNow - Certificate.TestDuration,
            CompletedAt = DateTime.UtcNow,
            Duration = Certificate.TestDuration,
            Status = TestStatus.Completed,
            IsDestructive = true,
            WasLocked = true,
            SmartBefore = _smartBefore,
            SmartAfter = _smartAfter,
            StartTemperature = _smartBefore?.Temperature,
            MaxTemperature = Math.Max(_smartBefore?.Temperature ?? 0, _smartAfter?.Temperature ?? 0),
            AverageTemperature = ((_smartBefore?.Temperature ?? 0) + (_smartAfter?.Temperature ?? 0)) / 2.0,
            TemperatureSamples = _temperatureMonitor.GetSamples().ToList(),
            Result = Certificate.ErrorCount > 0 ? TestResult.Fail : TestResult.Pass,
            Grade = Certificate.Grade,
            Score = Certificate.Score,
            HealthAssessment = MapHealthAssessment(Certificate.HealthStatus),
            Notes = Certificate.Notes,
            SmartChanges = _smartBefore != null && _smartAfter != null
                 ? BuildSmartChanges(_smartBefore, _smartAfter)
                 : new List<SmartAttributeChange>()
         };

         await _diskCardRepository.CreateTestSessionAsync(session);
         TryRecoveryUpdate(j => j.MarkDatabaseSaved(session.SessionId));

         Certificate.TestSessionId = session.Id;
         Certificate.DiskCardId = card.Id;
         await _diskCardRepository.CreateCertificateAsync(Certificate);

         // Share the existing A4 certificate generator with all other tests.
         // A PDF filesystem failure must not invalidate a verified restored disk.
         try
         {
            var pdfPath = await _certificateGenerator.GeneratePdfAsync(Certificate);
            if(!string.IsNullOrWhiteSpace(pdfPath) && File.Exists(pdfPath))
            {
               var dbSession = await _diskCardRepository.GetTestSessionWithoutSamplesAsync(session.Id);
               var dbCertificate = await _diskCardRepository.GetCertificateAsync(Certificate.Id);
               if(dbSession?.SessionId == session.SessionId &&
                  dbCertificate?.TestSessionId == session.Id)
               {
                  TryRecoveryUpdate(j =>
                  {
                     j.MarkArtifactsSaved(Certificate.Id, pdfPath);
                     if(j.DeleteAfterVerification(id => id == dbSession.SessionId))
                        _recoveryJournal = null;
                  });
               }
            }
         }
         catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException)
         {
            Log(Tf("SafeDestructive.Log.CertificateSavedPdfFailed", "⚠ Certifikát uložen, ale export PDF selhal: {0}", ex.Message));
         }

         Log(Tf("SafeDestructive.Log.CertificateSaved", "Certifikát uložen: {0}", Certificate.CertificateNumber));
         return true;
      }
      catch(Exception ex)
      {
         Log(Tf("SafeDestructive.Log.SessionSaveFailed", "❌ Uložení session/certifikátu selhalo: {0}", ex.Message));
         return false;
      }
   }

   private string CalculateSafeGrade()
   {
      var score = CalculateSafeScore();
      return DiskChecker.Core.Scoring.SafeDestructiveScoring.CalculateGrade(score);
   }

   private int CalculateSafeScore()
   {
      double avgWrite = 0;
      if(SanitizePass1WritePoints.Count > 0) avgWrite = SanitizePass1WritePoints.Average(p => p.Y ?? 0);
      return DiskChecker.Core.Scoring.SafeDestructiveScoring.CalculateScore(avgWrite, _smartAfter ?? _smartBefore);
   }

   private string DetermineSafeHealthStatus()
   {
      var smart = _smartAfter ?? _smartBefore;
      return DiskChecker.Core.Scoring.SafeDestructiveScoring.EvaluateHealth(smart) switch
      {
         DiskChecker.Core.Scoring.SafeDestructiveHealth.Critical => "Critical - SMART critical counters present",
         DiskChecker.Core.Scoring.SafeDestructiveHealth.Warning => "Warning - SMART reallocated sectors present",
         _ => "Healthy - test completed successfully with backup/restore"
      };
   }

   private static HealthAssessment MapHealthAssessment(string? healthStatus)
   {
      if (string.IsNullOrWhiteSpace(healthStatus)) return HealthAssessment.Unknown;
      if (healthStatus.StartsWith("Healthy -", StringComparison.Ordinal)) return HealthAssessment.Excellent;
      if (healthStatus.StartsWith("Warning -", StringComparison.Ordinal)) return HealthAssessment.Fair;
      if (healthStatus.StartsWith("Critical -", StringComparison.Ordinal)) return HealthAssessment.Critical;
      return HealthAssessment.Unknown;
   }

   private static List<SmartAttributeChange> BuildSmartChanges(SmartaData before, SmartaData after)
   {
      var changes = new List<SmartAttributeChange>();
      long bTemp = before.Temperature ?? 0;
      long aTemp = after.Temperature ?? 0;
      if(bTemp != aTemp)
         changes.Add(new SmartAttributeChange { AttributeName = "Temperature", ValueBefore = bTemp, ValueAfter = aTemp, Change = aTemp - bTemp });

      long bRealloc = before.ReallocatedSectorCount ?? 0;
      long aRealloc = after.ReallocatedSectorCount ?? 0;
      if(bRealloc != aRealloc)
         changes.Add(new SmartAttributeChange { AttributeName = "ReallocatedSectorCount", ValueBefore = bRealloc, ValueAfter = aRealloc, Change = aRealloc - bRealloc });

      long bPending = before.PendingSectorCount ?? 0;
      long aPending = after.PendingSectorCount ?? 0;
      if(bPending != aPending)
         changes.Add(new SmartAttributeChange { AttributeName = "PendingSectorCount", ValueBefore = bPending, ValueAfter = aPending, Change = aPending - bPending });

      long bUncorr = before.UncorrectableErrorCount ?? 0;
      long aUncorr = after.UncorrectableErrorCount ?? 0;
      if(bUncorr != aUncorr)
         changes.Add(new SmartAttributeChange { AttributeName = "UncorrectableErrorCount", ValueBefore = bUncorr, ValueAfter = aUncorr, Change = aUncorr - bUncorr });

      long bPoh = before.PowerOnHours ?? 0;
      long aPoh = after.PowerOnHours ?? 0;
      if(bPoh != aPoh)
         changes.Add(new SmartAttributeChange { AttributeName = "PowerOnHours", ValueBefore = bPoh, ValueAfter = aPoh, Change = aPoh - bPoh });

      return changes;
   }

   // ──────────────────────────────────────────────
   //  Seek chart switching
   // ──────────────────────────────────────────────

   private void SwitchSeekChart()
   {
      ActiveSeekChartIndex = (ActiveSeekChartIndex + 1) % 3;
      RebuildSeekChart();
   }

   private void RebuildSeekChart()
   {
      var points = ActiveSeekChartIndex switch
      {
         0 => SeekFullStrokePoints,
         1 => SeekRandomPoints,
         2 => SeekSkipPoints,
         _ => SeekFullStrokePoints
      };

      var name = ActiveSeekChartIndex switch
      {
         0 => "Full Stroke",
         1 => T("SafeDestructive.SeekPattern.Random", "Náhodný"),
         2 => "Skip",
         _ => "Full Stroke"
      };

      var newSeries = new ISeries[]
      {
            new ScatterSeries<ObservablePoint>
            {
                Values = points,
                Name = name,
                Stroke = new SolidColorPaint(new SKColor(0x3B, 0x82, 0xF6), 1),
                Fill = new SolidColorPaint(new SKColor(0x3B, 0x82, 0xF6, 0x40)),
                GeometrySize = 4
            }
      };

      // Two-step assignment forces LiveCharts2 SkiaSharp to detect the change and redraw
      SeekChartSeries = Array.Empty<ISeries>();
      SeekChartSeries = newSeries;
   }

   // ──────────────────────────────────────────────
   //  Sanitize series toggle
   // ──────────────────────────────────────────────

   private void ToggleSanitizeSeries(string? param)
   {
      switch(param)
      {
         case "pass1write": ShowPass1Write = !ShowPass1Write; break;
         case "pass1read": ShowPass1Read = !ShowPass1Read; break;
         case "pass2write": ShowPass2Write = !ShowPass2Write; break;
         case "pass2read": ShowPass2Read = !ShowPass2Read; break;
      }
      RebuildSanitizeChart();
   }

   // ──────────────────────────────────────────────
   //  Helpers
   // ──────────────────────────────────────────────

   private double GetBackupWeight() => SelectedMode == SafeDestructiveMode.VhdxOnly ? VhdxBackupWeight : SelectedMode == SafeDestructiveMode.ImageRoundTrip ? 50d : BackupAndRestoreBackupWeight;
   private double GetTestWeight() => SelectedMode == SafeDestructiveMode.VhdxOnly ? VhdxTestWeight : SelectedMode == SafeDestructiveMode.ImageRoundTrip ? 0d : BackupAndRestoreTestWeight;
   private double GetRestoreWeight() => SelectedMode == SafeDestructiveMode.VhdxOnly ? VhdxRestoreWeight : SelectedMode == SafeDestructiveMode.ImageRoundTrip ? 50d : BackupAndRestoreRestoreWeight;

   private static double ScaleWorkflowProgress(double startPercent, double weightPercent, double phaseProgressPercent)
       => startPercent + Math.Clamp(phaseProgressPercent, 0, 100) / 100d * weightPercent;

   private async Task VerifyBackupImageAsync(string imagePath, long dataOffset, long dataBytes, string expectedSha256, CancellationToken ct)
   {
      if(string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
         throw new InvalidOperationException(T("SafeDestructive.BackupVerify.FileMissing", "Ověření zálohy selhalo — soubor zálohy neexistuje."));

      var fi = new FileInfo(imagePath);
      if(fi.Length < dataOffset + dataBytes)
         throw new InvalidOperationException(Tf("SafeDestructive.BackupVerify.FileTooShort", "Ověření zálohy selhalo — soubor je kratší ({0}) než očekávaná data ({1}).", FormatBytesLong(fi.Length), FormatBytesLong(dataOffset + dataBytes)));

      BackupVerificationText = T("SafeDestructive.BackupVerify.Verifying", "Ověřuji zálohu čtením...");
      StatusMessage = BackupVerificationText;
      Log(T("SafeDestructive.BackupVerify.LogVerifying", "Ověřuji vytvořenou zálohu plným čtením a SHA-256..."));

      var actual = await ComputeFileRegionSha256Async(imagePath, dataOffset, dataBytes, ct);
      if(!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
         throw new InvalidOperationException(T("SafeDestructive.BackupVerify.ChecksumMismatch", "Ověření zálohy selhalo — kontrolní součet nesouhlasí. Destruktivní test nebude spuštěn."));

      _backupVerified = true;
      BackupVerificationText = T("SafeDestructive.BackupVerify.Verified", "✅ Záloha ověřena");
      Log(Tf("SafeDestructive.BackupVerify.LogVerified", "✅ Záloha ověřena SHA-256: {0}", actual));
   }

   private async Task VerifyBackupImageBeforeRestoreAsync(CancellationToken ct)
   {
      if(!_backupVerified || string.IsNullOrWhiteSpace(_backupSha256))
         throw new InvalidOperationException(T("SafeDestructive.RestoreVerify.MissingChecksum", "Nelze ověřit obnovu — chybí kontrolní součet zálohy."));
      if(string.IsNullOrWhiteSpace(_backupImagePath) || !File.Exists(_backupImagePath))
         throw new InvalidOperationException(T("SafeDestructive.Error.BackupNotFound", "Záloha nebyla nalezena."));

      var info = new FileInfo(_backupImagePath);
      if(info.Length < _backupDataStartOffset + _backupTotalBytes)
         throw new InvalidOperationException(T("SafeDestructive.RestoreVerify.BackupChanged", "Ověření zálohy před obnovou selhalo – soubor zálohy se změnil nebo je poškozený. Obnova nebude spuštěna."));

      StatusMessage = T("SafeDestructive.RestoreVerify.RecheckingBackup", "Znovu ověřuji záložní obraz před obnovou...");
      var actual = await ComputeFileRegionSha256Async(_backupImagePath, _backupDataStartOffset, _backupTotalBytes, ct);
      if(!string.Equals(actual, _backupSha256, StringComparison.OrdinalIgnoreCase))
         throw new InvalidOperationException(T("SafeDestructive.RestoreVerify.BackupChanged", "Ověření zálohy před obnovou selhalo – soubor zálohy se změnil nebo je poškozený. Obnova nebude spuštěna."));
      Log(Tf("SafeDestructive.RestoreVerify.LogBackupRechecked", "✅ Záložní obraz před obnovou znovu ověřen SHA-256: {0}", actual));
   }

   private async Task VerifyRestoredDiskAsync(CancellationToken ct)
   {
      if(string.IsNullOrWhiteSpace(_backupSha256))
         throw new InvalidOperationException(T("SafeDestructive.RestoreVerify.MissingChecksum", "Nelze ověřit obnovu — chybí kontrolní součet zálohy."));

      StatusMessage = T("SafeDestructive.RestoreVerify.Verifying", "Ověřuji obnovená data na disku...");
      Log(T("SafeDestructive.RestoreVerify.LogVerifying", "Ověřuji obnovený disk plným čtením a SHA-256..."));

      var actual = await ComputeFileRegionSha256Async(DiskPath, 0, _backupTotalBytes, ct, ReportRestoreWait);
      if(!string.Equals(actual, _backupSha256, StringComparison.OrdinalIgnoreCase))
         throw new InvalidOperationException(T("SafeDestructive.RestoreVerify.Failed", "Ověření obnovy selhalo — data na disku neodpovídají ověřené záloze."));

      Log(Tf("SafeDestructive.RestoreVerify.LogVerified", "✅ Obnova ověřena SHA-256: {0}", actual));
   }

   private async Task<string> ComputeFileRegionSha256Async(string path, long offset, long bytesToHash, CancellationToken ct, Action<string>? onWait = null)
   {
      const int bufferSize = 1024 * 1024;
      var buffer = new byte[bufferSize];
      using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
      using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize, FileOptions.SequentialScan);
      if(offset > 0)
         stream.Position = offset;

      long remaining = bytesToHash;
      while(remaining > 0)
      {
         ct.ThrowIfCancellationRequested();
         int toRead = (int)Math.Min(buffer.Length, remaining);
         int read = onWait is null
            ? await stream.ReadAsync(buffer.AsMemory(0, toRead), ct)
            : await DiskStreamIoWatchdog.RunAsync(() => stream.Read(buffer, 0, toRead),
                "Restore verification", offset + bytesToHash - remaining, onWait, ct);
         if(read == 0)
            throw new EndOfStreamException(T("SafeDestructive.Hash.UnexpectedEnd", "Neočekávaný konec souboru při výpočtu kontrolního součtu."));
         hash.AppendData(buffer, 0, read);
         remaining -= read;
      }

      return Convert.ToHexString(hash.GetHashAndReset());
   }

   private void ReportRestoreWait(string detail)
   {
      Dispatcher.UIThread.Post(() =>
      {
         if (!_disposed && Phase == SafeDestructivePhase.Restore) StatusMessage = detail;
      });
   }

   private async Task TryEmergencyRestoreAsync(string reason)
   {
      if(!_backupVerified || string.IsNullOrWhiteSpace(_backupImagePath) || !File.Exists(_backupImagePath))
      {
         Log(Tf("SafeDestructive.Emergency.CannotStart", "⚠️ Nouzová obnova nelze spustit: {0}; záloha není ověřená nebo není dostupná.", reason));
         return;
      }

      try
      {
         Log(Tf("SafeDestructive.Emergency.Starting", "⚠️ {0}. Spouštím nouzovou obnovu ověřené zálohy...", reason));
         await RunRestorePhaseAsync(CancellationToken.None);
         Log(T("SafeDestructive.Emergency.Done", "✅ Nouzová obnova dokončena."));
      }
      catch(Exception restoreEx)
      {
         Log(Tf("SafeDestructive.Emergency.Failed", "❌ NOUZOVÁ OBNOVA SELHALA: {0}", restoreEx.Message));
      }
   }

   /// <summary>
   /// Detects whether an exception indicates the target device has disappeared
   /// (disconnected, powered off, or driver unloaded).
   /// </summary>
   private static bool IsDeviceDisappearedError(Exception ex)
   {
      var code = ex.HResult & 0xFFFF;
      return code is 21 or 1167 ||
             ex.Message.Contains("device is not connected", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such device", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("the device is not ready", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("cannot find the device", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("the device is not accessible", StringComparison.OrdinalIgnoreCase);
   }

   private double CalculateCurrentSpeed()
   {
      var elapsed = (DateTime.UtcNow - _phaseStartTime).TotalSeconds;
      if(elapsed > 0.5 && _phaseBytesProcessed > 0)
         return _phaseBytesProcessed / elapsed / (1024.0 * 1024.0); // MB/s
      return 0;
   }

   private void UpdatePhaseSpeedAndEta(ref DateTime startTime, ref long bytesProcessed,
       out string speedText, out string elapsedText, out string etaText)
   {
      var elapsed = DateTime.UtcNow - startTime;
      elapsedText = $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";

      if(elapsed.TotalSeconds > 1 && bytesProcessed > 0)
      {
         var speedBps = bytesProcessed / elapsed.TotalSeconds;
         speedText = FormatBytesLong((long)speedBps) + "/s";

         long totalForPhase = Phase switch
         {
            SafeDestructivePhase.Backup => DiskTotalBytes,
            SafeDestructivePhase.Restore => _backupTotalBytes,
            _ => DiskTotalBytes
         };

         if(totalForPhase > 0 && speedBps > 0)
         {
            var remainingBytes = totalForPhase - bytesProcessed;
            var remainingSeconds = remainingBytes / speedBps;
            etaText = remainingSeconds < 3600
                ? $"{remainingSeconds / 60:F0}m {remainingSeconds % 60:F0}s"
                : $"{(int)(remainingSeconds / 3600)}h {(int)(remainingSeconds % 3600 / 60)}m";
         }
         else
         {
            etaText = "—";
         }
      }
      else
      {
         speedText = "—";
         etaText = "—";
      }
   }

   private static double Percentile(List<double> values, double percentile)
   {
      if(values.Count == 0) return 0;
      var sorted = values.OrderBy(v => v).ToList();
      int index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
      return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
   }

   private static string FormatBytesLong(long bytes)
   {
      return bytes switch
      {
         >= 1_000_000_000_000L => $"{bytes / 1_000_000_000_000.0:F2} TB",
         >= 1_000_000_000L => $"{bytes / 1_000_000_000.0:F2} GB",
         >= 1_000_000L => $"{bytes / 1_000_000.0:F2} MB",
         >= 1_000L => $"{bytes / 1_000.0:F2} KB",
         _ => $"{bytes} B"
      };
   }

   /// <summary>
   /// Writes a minimal VHDx header and Block Allocation Table for a dynamic disk.
   /// This creates a valid, mountable VHDx file that Windows and Linux can open.
   /// </summary>
   private static long RoundUp(long value, long alignment) => VhdxImageUtility.RoundUp(value, alignment);

   private static long CalculateVhdxDataStartOffset(long diskSizeBytes) => VhdxImageUtility.CalculateDataStartOffset(diskSizeBytes);

   private static async Task WriteVhdxHeaderAsync(string path, long diskSizeBytes, CancellationToken ct)
   {
      const int logicalSectorSize = 1048576; // 1 MiB
      const int physicalSectorSize = 4096;

      long diskSizeRounded = RoundUp(diskSizeBytes, logicalSectorSize);
      long chunkCount = diskSizeRounded / logicalSectorSize;
      long batSize = RoundUp(chunkCount * 8, physicalSectorSize);
      long dataStartOffset = CalculateVhdxDataStartOffset(diskSizeBytes);

      using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan);
      using var writer = new BinaryWriter(fs);

      // 1. File Type Identifier (at 0) — "vhdxfile" signature
      writer.Write(new byte[] { 0x76, 0x68, 0x64, 0x78, 0x66, 0x69, 0x6C, 0x65 });
      writer.Write((uint)0); // CreatorVersion
      writer.Write(new byte[65536 - 12]); // Pad to 64 KB

      // 2. Header 1 (at 64 KB) — sequence 0
      long header1Pos = fs.Position;
      WriteVhdxHeaderAt(writer, 0, logicalSectorSize, physicalSectorSize);

      // Pad from end of Header 1 (64KB + 4KB = 68KB) to Header 2 position (128KB)
      while(fs.Position < 128L * 1024)
         writer.Write((byte)0);

      // 3. Header 2 (at 128 KB) — sequence 1
      long header2Pos = fs.Position;
      WriteVhdxHeaderAt(writer, 1, logicalSectorSize, physicalSectorSize);

      // Pad from end of Header 2 (128KB + 4KB = 132KB) to Region Table position (192KB)
      while(fs.Position < 192L * 1024)
         writer.Write((byte)0);

      // 4. Region Table (at 192 KB)
      long regionTablePos = fs.Position;
      writer.Write(new byte[] { 0x72, 0x65, 0x67, 0x69 }); // "regi"
      writer.Write((uint)0); // Checksum (simplified — 0 is acceptable)
      writer.Write((uint)2); // EntryCount = 2 (BAT + Metadata)
      writer.Write(new byte[4]); // Reserved (header = 16 bytes total)

      // Entry 0: BAT — GUID {2DC277E9-0F79-41E9-9E2E-7A1D5A1CB5D3}
      writer.Write(new byte[] { 0xE9, 0x77, 0xC2, 0x2D, 0x79, 0x0F, 0xE9, 0x41, 0x9E, 0x2E, 0x7A, 0x1D, 0x5A, 0x1C, 0xB5, 0xD3 });
      writer.Write((ulong)(256L * 1024)); // FileOffset (BAT at 256 KB)
      writer.Write((uint)batSize); // Length
      writer.Write((uint)1); // Required
                             // Entry is exactly 32 bytes (16+8+4+4), no padding

      // Entry 1: Metadata — GUID {8B983ECF-8B1D-CC43-ADE4-BCD55AEF5C6E}
      writer.Write(new byte[] { 0xCF, 0x3E, 0x98, 0x8B, 0x1D, 0x8B, 0x43, 0xCC, 0xAD, 0xE4, 0xBC, 0xD5, 0x5A, 0xEF, 0x5C, 0x6E });
      writer.Write((ulong)(256L * 1024 + batSize)); // FileOffset
      writer.Write((uint)(1024L * 1024)); // Length (1 MiB)
      writer.Write((uint)1); // Required
                             // Entry is exactly 32 bytes (16+8+4+4), no padding

      // Pad region table to 256 KB
      while(fs.Position < 256L * 1024) writer.Write((byte)0);

      // 5. BAT (at 256 KB) — Fixed VHDx: all entries = fully allocated
      long fileOffsetInSectors = dataStartOffset / logicalSectorSize;
      for(long i = 0; i < chunkCount; i++)
      {
         // State = 6 (PAYLOAD_BLOCK_FULLY_PRESENT), FileOffset at bits 20-63
         ulong batEntry = (6UL << 0) | ((ulong)(fileOffsetInSectors + i) << 20);
         writer.Write(batEntry);
      }

      // Pad BAT to batSize
      long batEnd = 256L * 1024 + batSize;
      while(fs.Position < batEnd) writer.Write((byte)0);

      // 6. Metadata (1 MiB)
      WriteVhdxMetadataAt(writer, diskSizeRounded, logicalSectorSize, physicalSectorSize);

      // Pad to data start offset
      while(fs.Position < dataStartOffset) writer.Write((byte)0);

      await fs.FlushAsync(ct);
   }

   private static void WriteVhdxHeaderAt(BinaryWriter writer, ulong sequenceNumber, int logicalSectorSize, int physicalSectorSize)
   {
      long startPos = writer.BaseStream.Position;

      // Build header in memory first (stream is write-only, can't read back)
      using var ms = new MemoryStream(4096);
      using var bw = new BinaryWriter(ms);

      bw.Write(new byte[] { 0x68, 0x65, 0x61, 0x64 }); // "head"
      bw.Write((uint)0); // Checksum placeholder (will be calculated)
      bw.Write(sequenceNumber);
      bw.Write(Guid.NewGuid().ToByteArray()); // FileWriteGuid
      bw.Write(Guid.NewGuid().ToByteArray()); // DataWriteGuid
      bw.Write(new byte[16]); // LogGuid (zero = no log → no log present)
      bw.Write((ushort)0); // LogVersion = 0 (must be 0 when no log)
      bw.Write((ushort)1); // Version = 1 (VHDx v1.0)
      bw.Write((uint)0); // LogLength = 0 (no log)
      bw.Write((ulong)0); // LogOffset = 0 (no log)
      bw.Write((uint)0); // Reserved
      bw.Write(new byte[4012]); // Pad to 4 KB

      byte[] header = ms.ToArray();

      // CRC32 over the 4KB block (checksum field bytes 4-7 are already zero)
      uint crc = Crc32(header);

      // Write CRC32 into the buffer at offset 4
      header[4] = (byte)(crc & 0xFF);
      header[5] = (byte)((crc >> 8) & 0xFF);
      header[6] = (byte)((crc >> 16) & 0xFF);
      header[7] = (byte)((crc >> 24) & 0xFF);

      // Write the complete header to the actual stream
      writer.Write(header);
   }

   /// <summary>CRC-32C (Castagnoli) as required by VHDX spec. Polynomial 0x1EDC6F41, reflected 0x82F63B78.</summary>
   private static uint Crc32(byte[] data)
   {
      uint[] table = new uint[256];
      for(uint i = 0; i < 256; i++)
      {
         uint crc = i;
         for(int j = 0; j < 8; j++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x82F63B78 : crc >> 1;
         table[i] = crc;
      }
      uint result = 0xFFFFFFFF;
      foreach(byte b in data)
         result = table[(result ^ b) & 0xFF] ^ (result >> 8);
      return result ^ 0xFFFFFFFF;
   }

   private static void WriteVhdxMetadataAt(BinaryWriter writer, long diskSizeRounded, int logicalSectorSize, int physicalSectorSize)
   {
      long metadataStart = writer.BaseStream.Position;

      // Metadata Table Header
      writer.Write(new byte[] { 0x6D, 0x65, 0x74, 0x61, 0x64, 0x61, 0x74, 0x61 }); // "metadata"
      writer.Write((ushort)0); // Reserved
      writer.Write((ushort)5); // EntryCount = 5
      writer.Write(new byte[20]); // Reserved

      // Reserve space for 5 entries (5 * 32 = 160 bytes)
      long entriesStart = writer.BaseStream.Position;
      byte[] entries = new byte[160];
      writer.Write(entries);

      // Write metadata items and update entries
      // Item 0: File Parameters (guid: CAA16737-FA36-4D43-B3B6-33F0AA44E76B)
      long item0Pos = writer.BaseStream.Position;
      writer.Write((uint)logicalSectorSize); // BlockSize
      writer.Write((uint)0); // Flags
      WriteMetadataEntry(entries, 0,
          new byte[] { 0x37, 0x67, 0xA1, 0xCA, 0x36, 0xFA, 0x43, 0x4D, 0xB3, 0xB6, 0x33, 0xF0, 0xAA, 0x44, 0xE7, 0x6B },
          (uint)(item0Pos - metadataStart), 8, false, false);

      // Item 1: Virtual Disk Size (guid: 2FA54224-CD1B-4876-B211-5DBED83BF4B8)
      long item1Pos = writer.BaseStream.Position;
      writer.Write((ulong)diskSizeRounded);
      WriteMetadataEntry(entries, 1,
          new byte[] { 0x24, 0x42, 0xA5, 0x2F, 0x1B, 0xCD, 0x76, 0x48, 0xB2, 0x11, 0x5D, 0xBE, 0xD8, 0x3B, 0xF4, 0xB8 },
          (uint)(item1Pos - metadataStart), 8, false, true);

      // Item 2: Logical Sector Size (guid: 8141BF1D-A96F-4709-BA47-F233A8FAAB5F)
      long item2Pos = writer.BaseStream.Position;
      writer.Write((uint)512); // Standard 512-byte logical sector
      WriteMetadataEntry(entries, 2,
          new byte[] { 0x1D, 0xBF, 0x41, 0x81, 0x6F, 0xA9, 0x09, 0x47, 0xBA, 0x47, 0xF2, 0x33, 0xA8, 0xFA, 0xAB, 0x5F },
          (uint)(item2Pos - metadataStart), 4, false, true);

      // Item 3: Physical Sector Size (guid: CDA348C7-445D-4471-9CC9-E9885251C556)
      long item3Pos = writer.BaseStream.Position;
      writer.Write((uint)physicalSectorSize);
      WriteMetadataEntry(entries, 3,
          new byte[] { 0xC7, 0x48, 0xA3, 0xCD, 0x5D, 0x44, 0x71, 0x44, 0x9C, 0xC9, 0xE9, 0x88, 0x52, 0x51, 0xC5, 0x56 },
          (uint)(item3Pos - metadataStart), 4, false, true);

      // Item 4: Virtual Disk Id (guid: BECA12AB-B2E6-4523-93EF-C309E000C746)
      long item4Pos = writer.BaseStream.Position;
      writer.Write(Guid.NewGuid().ToByteArray());
      WriteMetadataEntry(entries, 4,
          new byte[] { 0xAB, 0x12, 0xCA, 0xBE, 0xE6, 0xB2, 0x23, 0x45, 0x93, 0xEF, 0xC3, 0x09, 0xE0, 0x00, 0xC7, 0x46 },
          (uint)(item4Pos - metadataStart), 16, false, true);

      // Write updated entries back
      long currentPos = writer.BaseStream.Position;
      writer.BaseStream.Position = entriesStart;
      writer.Write(entries);
      writer.BaseStream.Position = currentPos;

      // Pad to 1 MiB
      while(writer.BaseStream.Position < metadataStart + 1024L * 1024)
         writer.Write((byte)0);
   }

   private static void WriteMetadataEntry(byte[] buffer, int index, byte[] guid, uint offset, uint length, bool isUser, bool isVirtualDisk)
   {
      int baseOffset = index * 32;
      Array.Copy(guid, 0, buffer, baseOffset, 16);
      BitConverter.GetBytes(offset).CopyTo(buffer, baseOffset + 16);
      BitConverter.GetBytes(length).CopyTo(buffer, baseOffset + 20);
      buffer[baseOffset + 24] = isUser ? (byte)1 : (byte)0;
      buffer[baseOffset + 25] = isVirtualDisk ? (byte)1 : (byte)0;
      // bytes 26-31 are reserved (zero)
   }
   private void Log(string message)
   {
      var entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
      _logEntries.Add(entry);
      LogText = string.Join("\n", _logEntries);
   }

   // ──────────────────────────────────────────────
   //  Cancel / GoBack
   // ──────────────────────────────────────────────

   private void OnMonitorTemperatureChanged(object? sender, int temperature)
   {
      Dispatcher.UIThread.Post(() =>
      {
         if(_disposed) return;
         CurrentTemperature = temperature;
         if(temperature < MinTemperature) MinTemperature = temperature;
         if(temperature > MaxTemperature) MaxTemperature = temperature;
         TestCurrentTemperatureText = temperature + "°C";
      });
   }

   private void OnMonitorThresholdExceeded(object? sender, int threshold)
   {
      _ = Dispatcher.UIThread.InvokeAsync(async () =>
      {
         if(_disposed) return;
         var stop = await _dialogService.ShowConfirmationAsync(
            L.Get("DestructiveTest.TempWarningTitle"),
            string.Format(L.Get("DestructiveTest.TempWarningMessage"), CurrentTemperature, threshold));
         if(stop)
         {
            _cts?.Cancel();
         }
      });
   }

   private static int? ResolveSmartTemperatureThreshold(SmartaData? smart)
   {
      if(smart == null) return null;
      foreach(var attr in smart.Attributes)
      {
         if((attr.Id == 194 || attr.Id == 190) && attr.Threshold > 0)
            return attr.Threshold;
      }
      return null;
   }

   private void Cancel()
   {
      StatusMessage = L.Get("DestructiveTest.Status.Interrupting");
      _cts?.Cancel();
      Log(T("SafeDestructive.Log.CancellationRequested", "⏹ Zrušení požadováno..."));
   }

   private void GoBack()
   {
      if(Phase == SafeDestructivePhase.Backup || Phase == SafeDestructivePhase.Test || Phase == SafeDestructivePhase.Restore || Phase == SafeDestructivePhase.Partition)
      {
         _ = _dialogService.ShowErrorAsync(L.Get("Common.OperationRunning"), L.Get("Common.CannotLeaveDuringOperation"));
         return;
      }
      _navigationService.NavigateTo<AbsoluteDestructiveTestViewModel>();
   }

   // ──────────────────────────────────────────────
   //  INavigableViewModel
   // ──────────────────────────────────────────────

   public void OnNavigatedTo()
   {
      _ = InitializeAsync();
   }

   // ──────────────────────────────────────────────
   //  IDisposable
   // ──────────────────────────────────────────────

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
     _uiActions?.Stop();
     _cts?.Cancel();
      _temperatureMonitor.StopMonitoring();
      _powerSession?.Dispose();
      _powerSession = null;
      _cts?.Dispose();
      _cts = null;
      GC.SuppressFinalize(this);
   }
}
