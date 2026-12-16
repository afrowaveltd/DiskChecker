using System;
using System.Globalization;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services.Interfaces;

namespace DiskChecker.UI.Avalonia.ViewModels;
public partial class DiskSelectionViewModel : ViewModelBase, INavigableViewModel
{
    private readonly INavigationService _navigationService;
    private readonly IDiskCacheService _diskCacheService;
    private readonly ISmartaProvider _smartaProvider;
    private readonly IQualityCalculator _qualityCalculator;
    private readonly ISettingsService _settingsService;
    private readonly ISelectedDiskService _selectedDiskService;
    private readonly IDiskCardRepository _diskCardRepository;
    private readonly IDialogService _dialogService;
    
    private string _loadingState = string.Empty;
    private bool _isBusy = true;
    private string _statusMessage = string.Empty;
    private CoreDriveInfo? _selectedDrive;
    
    // System disk quick report properties
    private string _systemDiskName = string.Empty;
    private string _systemDiskGrade = "?";
    private string _systemDiskTemperature = "N/A";
    private string _systemDiskSummary = string.Empty;
    
    // Dashboard properties
    private int _physicalDiskCount;
    private string _totalCapacity = "0 GB";
    private int _healthyDiskCount;
    private string _healthSummary = string.Empty;
    private bool _isSystemDiskHealthy;

    public DiskSelectionViewModel(
        INavigationService navigationService, 
        IDiskCacheService diskCacheService,
        ISmartaProvider smartaProvider, 
        IQualityCalculator qualityCalculator,
        ISettingsService settingsService,
        ISelectedDiskService selectedDiskService,
        IDiskCardRepository diskCardRepository,
        IDialogService dialogService)
    {
        _navigationService = navigationService;
        _diskCacheService = diskCacheService;
        _smartaProvider = smartaProvider;
        _qualityCalculator = qualityCalculator;
        _settingsService = settingsService;
        _selectedDiskService = selectedDiskService;
        _diskCardRepository = diskCardRepository;
        _dialogService = dialogService;
        _loadingState = L.Get("Status.LoadingDisks");
        _statusMessage = L.Get("Status.Ready");
        _systemDiskName = L.Get("Status.Loading");
        _systemDiskSummary = L.Get("Status.LoadingData");
        _healthSummary = L.Get("Status.Loading");
        DiskCards = new ObservableCollection<DiskStatusCardItem>();
        RecentTests = new ObservableCollection<TestHistoryItem>();
    }

    /// <summary>
    /// Collection of disk cards to display.
    /// </summary>
    public ObservableCollection<DiskStatusCardItem> DiskCards { get; }

    /// <summary>
    /// Collection of recent tests.
    /// </summary>
    public ObservableCollection<TestHistoryItem> RecentTests { get; }

    /// <summary>
    /// Current loading state message.
    /// </summary>
    public string LoadingState
    {
        get => _loadingState;
        set => SetProperty(ref _loadingState, value);
    }

    /// <summary>
    /// Whether the view is currently busy loading.
    /// </summary>
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    /// <summary>
    /// Current status message.
    /// </summary>
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>
    /// Currently selected drive.
    /// </summary>
    public CoreDriveInfo? SelectedDrive
    {
        get => _selectedDrive;
        set => SetProperty(ref _selectedDrive, value);
    }

    /// <summary>
    /// System disk display name for quick report.
    /// </summary>
    public string SystemDiskName
    {
        get => _systemDiskName;
        set => SetProperty(ref _systemDiskName, value);
    }

    /// <summary>
    /// System disk SMART grade for quick report.
    /// </summary>
    public string SystemDiskGrade
    {
        get => _systemDiskGrade;
        set => SetProperty(ref _systemDiskGrade, value);
    }

    /// <summary>
    /// System disk temperature for quick report.
    /// </summary>
    public string SystemDiskTemperature
    {
        get => _systemDiskTemperature;
        set => SetProperty(ref _systemDiskTemperature, value);
    }

    /// <summary>
    /// System disk health summary for quick report.
    /// </summary>
    public string SystemDiskSummary
    {
        get => _systemDiskSummary;
        set => SetProperty(ref _systemDiskSummary, value);
    }

    /// <summary>
    /// Number of physical disks detected.
    /// </summary>
    public int PhysicalDiskCount
    {
        get => _physicalDiskCount;
        set => SetProperty(ref _physicalDiskCount, value);
    }

    /// <summary>
    /// Total capacity of all disks combined.
    /// </summary>
    public string TotalCapacity
    {
        get => _totalCapacity;
        set => SetProperty(ref _totalCapacity, value);
    }

    /// <summary>
    /// Number of healthy disks.
    /// </summary>
    public int HealthyDiskCount
    {
        get => _healthyDiskCount;
        set => SetProperty(ref _healthyDiskCount, value);
    }

    /// <summary>
    /// Health summary text.
    /// </summary>
    public string HealthSummary
    {
        get => _healthSummary;
        set => SetProperty(ref _healthSummary, value);
    }

    /// <summary>
    /// Whether the system disk is healthy.
    /// </summary>
    public bool IsSystemDiskHealthy
    {
        get => _isSystemDiskHealthy;
        set => SetProperty(ref _isSystemDiskHealthy, value);
    }

    /// <inheritdoc/>
    public void OnNavigatedTo()
    {
        // Always clear cache and force refresh when navigating to disk selection
        _diskCacheService.ClearCache();
        Task.Run(() => LoadDataAsync(forceRefresh: true));
    }

    private async Task LoadDataAsync(bool forceRefresh = false)
    {
        try
        {
            IsBusy = true;
            LoadingState = L.Get("Status.LoadingDisks");

            var lockedDisks = await _settingsService.GetLockedDisksAsync();
            var drives = await _diskCacheService.GetDrivesAsync(forceRefresh);
            
            // Clear existing items
            DiskCards.Clear();
            
            // Track totals for dashboard
            long totalBytes = 0;
            int healthyCount = 0;
            
            // Load each drive and build disk cards.
            // Each drive's SMART query has its own timeout so that one
            // unresponsive disk cannot freeze the whole application.
            foreach (var drive in drives)
            {
                try
                {
                    var card = await LoadDriveAsync(drive, lockedDisks);
                    totalBytes += drive.TotalSize;
                    if (card.GradeText is "A" or "B" or "C")
                    {
                        healthyCount++;
                    }
                }
                catch (Exception)
                {
                    // If we can't get SMART data, add the drive with basic info
                    AddBasicDriveCard(drive, lockedDisks);
                    totalBytes += drive.TotalSize;
                }
            }
            
            // Update dashboard stats.
            // Only gradeable disks (with real SMART data) may be counted in the health
            // summary — a disk without SMART is unknown, not "needing attention".
            var gradedCount = DiskCards.Count(c => c.Quality != null);
            var unknownCount = DiskCards.Count - gradedCount;

            PhysicalDiskCount = DiskCards.Count;
            TotalCapacity = FormatCapacity(totalBytes);
            HealthyDiskCount = healthyCount;
            HealthSummary = DiskCards.Count == 0
                ? L.Get("DiskSelection.Health.NoDisks")
                : gradedCount == 0
                    ? L.Get("DiskSelection.Health.SmartUnavailable")
                    : healthyCount == gradedCount
                        ? unknownCount > 0
                            ? L.Get("DiskSelection.Health.GradedOkUnknown", unknownCount)
                            : L.Get("DiskSelection.Health.AllOk")
                        : L.Get("DiskSelection.Health.Attention", gradedCount - healthyCount);

            // SINGLE SOURCE OF TRUTH: Find system disk from the already-loaded disk cards
            var systemDiskCard = DiskCards.FirstOrDefault(c => c.IsSystemDisk);
            if (systemDiskCard != null)
            {
                UpdateSystemDiskReport(systemDiskCard.Drive, systemDiskCard.SmartData);
                IsSystemDiskHealthy = systemDiskCard.GradeText is "A" or "B" or "C";
            }
            else
            {
                UpdateSystemDiskReport(null, null);
                IsSystemDiskHealthy = false;
            }

            LoadingState = DiskCards.Count > 0 ? L.Get("DiskSelection.Status.Loaded", DiskCards.Count) : L.Get("DiskSelection.Status.NoDisks");
            StatusMessage = L.Get("DiskSelection.Status.Found", DiskCards.Count);

            // Check if SMART access was denied due to permissions
            if (_smartaProvider.LastOperationWasPermissionDenied)
            {
                StatusMessage = L.Get("DiskSelection.Status.SmartPermission");
            }
        }
        catch (Exception ex)
        {
            LoadingState = L.Get("Common.ErrorWithDetail", ex.Message);
            StatusMessage = L.Get("DiskSelection.Status.LoadError");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<DiskStatusCardItem> LoadDriveAsync(CoreDriveInfo drive, List<string> lockedDisks)
    {
        // Get SMART data for the drive with a per-disk timeout to prevent
        // the entire disk enumeration from hanging on a single unresponsive disk.
        // Skip entirely if the drive was already detected as not supporting SMART.
        SmartaData? smartData = null;
        if (drive.SupportsSmart)
        {
            try
            {
                using var perDiskCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                smartData = await _smartaProvider.GetSmartaDataAsync(drive.Path, perDiskCts.Token);
            }
            catch (OperationCanceledException)
            {
                // Timed out – proceed without SMART data for this disk
            }
            catch (Exception)
            {
                // Other errors – proceed without SMART data
            }
        }

        if (DriveIdentityResolver.IsReliableSerialNumber(smartData?.SerialNumber))
        {
            if (string.IsNullOrWhiteSpace(drive.OsSerialNumber))
                drive.OsSerialNumber = drive.SerialNumber;
            drive.SerialNumber = DriveIdentityResolver.NormalizeSerial(smartData!.SerialNumber);
            drive.SerialNumberFromSmart = true;
        }

        if (!string.IsNullOrWhiteSpace(smartData?.FirmwareVersion))
        {
            drive.FirmwareVersion = smartData.FirmwareVersion;
        }

        if (!string.IsNullOrWhiteSpace(smartData?.DeviceModel))
        {
            drive.Model = smartData.DeviceModel;
        }
        
        // Calculate quality rating
        QualityRating? quality = null;
        if (smartData != null)
        {
            quality = _qualityCalculator.CalculateQuality(smartData);
        }
        
        // Format capacity
        var capacityText = FormatCapacity(drive.TotalSize);
        
        // Format temperature
        var temperatureText = smartData?.Temperature.HasValue == true && smartData.Temperature.Value > 0 
            ? $"{smartData.Temperature.Value}°C" 
            : "N/A";
        
        // Use ONLY the IsSystemDisk property set by DiskDetectionService
        var isSystemDisk = drive.IsSystemDisk;
        
        // Check if disk is locked (stable serial identity first, legacy exact path fallback)
        var isLocked = DiskChecker.Application.Services.DriveIdentityResolver.IsLockedByAny(lockedDisks, drive) || isSystemDisk;
        
        // Build partitions display
        var partitionsDisplay = BuildPartitionsDisplay(drive);
        var partitionCount = drive.Volumes?.Count ?? 0;
        
        // Determine health status
        var healthStatus = quality?.Grade switch
        {
            QualityGrade.A or QualityGrade.B => "OK",
            QualityGrade.C => "Warning",
            QualityGrade.D or QualityGrade.E or QualityGrade.F => "Critical",
            _ => "Unknown"
        };
        
        // Check if disk has test history (disk card exists)
        bool hasTestHistory = false;
        TestSession? latestTest = null;

        var diskCard = await FindDiskCardAsync(drive, smartData);
        if (diskCard != null)
        {
            hasTestHistory = true;
            var sessions = await _diskCardRepository.GetTestSessionsAsync(diskCard.Id);
            latestTest = sessions.OrderByDescending(s => s.TestedAt).FirstOrDefault();
        }
        
        var card = new DiskStatusCardItem
        {
            Drive = drive,
            DisplayName = !string.IsNullOrEmpty(smartData?.DeviceModel) 
                ? smartData.DeviceModel 
                : drive.Name ?? "Unknown",
            DisplayPath = drive.Path,
            CapacityText = capacityText,
            GradeText = quality?.Grade.ToString() ?? "N/A",
            TemperatureText = temperatureText,
            SmartData = smartData,
            Quality = quality,
            IsSystemDisk = isSystemDisk,
            IsSystemDiskLabel = isSystemDisk ? L.Get("DiskSelection.SystemDisk.Label") : "",
            IsLocked = isLocked,
            SerialNumber = DriveIdentityResolver.IsReliableSerialNumber(smartData?.SerialNumber)
                ? smartData!.SerialNumber
                : (DriveIdentityResolver.IsReliableSerialNumber(drive.SerialNumber)
                    ? drive.SerialNumber
                    : null),
            Interface = drive.Interface,
            PartitionsDisplay = partitionsDisplay,
            PartitionCount = partitionCount,
            HealthStatus = healthStatus,
            HasTestHistory = hasTestHistory,
            LatestTest = latestTest
        };
        
        DiskCards.Add(card);
        
        return card;
    }

    private async Task<DiskCard?> FindDiskCardAsync(CoreDriveInfo drive, SmartaData? smartData = null)
    {
        var serial = DriveIdentityResolver.IsReliableSerialNumber(smartData?.SerialNumber)
            ? smartData!.SerialNumber
            : drive.SerialNumber;
        var model = !string.IsNullOrWhiteSpace(smartData?.DeviceModel)
            ? smartData.DeviceModel
            : drive.Name ?? "Unknown";
        var firmware = !string.IsNullOrWhiteSpace(smartData?.FirmwareVersion)
            ? smartData.FirmwareVersion
            : drive.FirmwareVersion;

        var identityKey = DriveIdentityResolver.BuildIdentityKey(drive.Path, serial, model, firmware);
        var bySerial = await _diskCardRepository.GetBySerialNumberAsync(identityKey);
        if (bySerial != null)
        {
            return bySerial;
        }

        if (DriveIdentityResolver.IsReliableSerialNumber(serial))
        {
            return null;
        }

        var byDevicePath = await _diskCardRepository.GetByDevicePathAsync(drive.Path);
        if (byDevicePath == null)
        {
            return null;
        }

        var sameModel = string.Equals(NormalizeComparableToken(byDevicePath.ModelName), NormalizeComparableToken(model), StringComparison.Ordinal);
        var sameCapacity = byDevicePath.Capacity <= 0 || drive.TotalSize <= 0 || Math.Abs(byDevicePath.Capacity - drive.TotalSize) < 32L * 1024L * 1024L;
        var pathFallbackAllowed = sameModel && sameCapacity && !DriveIdentityResolver.IsReliableSerialNumber(byDevicePath.SerialNumber);
        return pathFallbackAllowed ? byDevicePath : null;
    }

    private static string NormalizeComparableToken(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();
    }
    
    private string BuildPartitionsDisplay(CoreDriveInfo drive)
    {
        if (drive.Volumes == null || drive.Volumes.Count == 0)
        {
            return "";
        }
        
        var parts = new System.Collections.Generic.List<string>();
        foreach (var vol in drive.Volumes.Take(4)) // Limit to 4 partitions for display
        {
            var label = !string.IsNullOrEmpty(vol.Name) ? vol.Name : vol.Path;
            var mountPoint = vol.Path;
            var fs = !string.IsNullOrEmpty(vol.FileSystem) ? vol.FileSystem : "";
            
            if (!string.IsNullOrEmpty(mountPoint))
            {
                var sizeStr = FormatCapacity(vol.TotalSize);
                var partText = !string.IsNullOrEmpty(fs) 
                    ? $"{mountPoint} ({fs}, {sizeStr})"
                    : $"{mountPoint} ({sizeStr})";
                parts.Add(partText);
            }
        }
        
        var result = string.Join(" | ", parts);
        
        if (drive.Volumes.Count > 4)
        {
            result += " " + L.Get("DiskSelection.MorePartitions", drive.Volumes.Count - 4);
        }
        
        return result;
    }
    
    private static string FormatCapacity(long bytes)
    {
        if (bytes <= 0) return "Unknown";
        
        var gb = bytes / (1024.0 * 1024.0 * 1024.0);
        if (gb >= 1000)
        {
            return $"{gb / 1024.0:F1} TB";
        }
        return $"{gb:F0} GB";
    }
    
    private void AddBasicDriveCard(CoreDriveInfo drive, List<string> lockedDisks)
    {
        var isSystemDisk = drive.IsSystemDisk;
        var isLocked = DiskChecker.Application.Services.DriveIdentityResolver.IsLockedByAny(lockedDisks, drive) || isSystemDisk;
        var partitionsDisplay = BuildPartitionsDisplay(drive);
        
        DiskCards.Add(new DiskStatusCardItem
        {
            Drive = drive,
            DisplayName = drive.Name ?? "Unknown",
            DisplayPath = drive.Path,
            CapacityText = FormatCapacity(drive.TotalSize),
            GradeText = "?",
            TemperatureText = "N/A",
            IsSystemDisk = isSystemDisk,
            IsSystemDiskLabel = isSystemDisk ? L.Get("DiskSelection.SystemDisk.Label") : "",
            IsLocked = isLocked,
            SerialNumber = drive.SerialNumber,
            Interface = drive.Interface,
            PartitionsDisplay = partitionsDisplay,
            PartitionCount = drive.Volumes?.Count ?? 0,
            HealthStatus = "Unknown"
        });
    }

    private void UpdateSystemDiskReport(CoreDriveInfo? systemDisk, SmartaData? smartData)
    {
        if (systemDisk == null)
        {
            SystemDiskName = L.Get("DiskSelection.SystemDisk.NotFound");
            SystemDiskGrade = "?";
            SystemDiskTemperature = "N/A";
            SystemDiskSummary = L.Get("DiskSelection.SystemDisk.CannotFind");
            return;
        }

        SystemDiskName = !string.IsNullOrEmpty(smartData?.DeviceModel)
            ? smartData.DeviceModel
            : systemDisk.Name ?? L.Get("DiskSelection.SystemDisk.UnknownDisk");

        if (smartData != null)
        {
            var quality = _qualityCalculator.CalculateQuality(smartData);
            // A disk without usable SMART data must not display a made-up grade.
            SystemDiskGrade = quality?.Grade.ToString() ?? "N/A";
            SystemDiskTemperature = smartData.Temperature.HasValue && smartData.Temperature.Value > 0
                ? $"{smartData.Temperature.Value}°C"
                : "N/A";
            
            // Build summary
            var summaryParts = new System.Collections.Generic.List<string>();
            if (smartData.PowerOnHours > 0)
                summaryParts.Add(L.Get("DiskSelection.SystemDisk.Hours", smartData.PowerOnHours));
            if (smartData.ReallocatedSectorCount > 0)
                summaryParts.Add($"Reallocated: {smartData.ReallocatedSectorCount}");
            if (smartData.PendingSectorCount > 0)
                summaryParts.Add($"Pending: {smartData.PendingSectorCount}");
            
            SystemDiskSummary = quality == null
                ? L.Get("DiskSelection.SystemDisk.SmartUnavailableEval")
                : summaryParts.Count > 0
                    ? string.Join(" | ", summaryParts)
                    : "Stav disku: OK";
        }
        else
        {
            SystemDiskGrade = "N/A";
            SystemDiskTemperature = "N/A";
            SystemDiskSummary = L.Get("DiskSelection.SystemDisk.SmartUnavailable");
        }
    }

    /// <summary>
    /// Reload the list of disks.
    /// </summary>
    [RelayCommand]
    private async Task ReloadDisks()
    {
        DiskCards.Clear();
        _diskCacheService.ClearCache();
        await LoadDataAsync(forceRefresh: true);
    }

    /// <summary>
    /// Select a disk card and navigate to tests.
    /// </summary>
    [RelayCommand]
    private void SelectDisk(DiskStatusCardItem card)
    {
        // Deselect all cards
        foreach (var c in DiskCards)
        {
            c.IsSelected = false;
        }

        // Select clicked card
        card.IsSelected = true;
        SelectedDrive = card.Drive;
        
        // Store selected disk for navigation
        _selectedDiskService.SelectedDisk = card.Drive;
        _selectedDiskService.SelectedDiskDisplayName = card.DisplayName;
        _selectedDiskService.IsSelectedDiskLocked = card.IsLocked;
        
        StatusMessage = L.Get("DiskSelection.Status.Selected", card.DisplayName);
        
        // Navigate to SMART Check view
        _navigationService.NavigateTo<SmartCheckViewModel>();
    }

    /// <summary>
    /// Toggle disk lock status.
    /// </summary>
    [RelayCommand]
    private async Task ToggleLockDisk(DiskStatusCardItem card)
    {
        if (card?.Drive == null) return;

        var diskPath = card.Drive.Path;
        var lockIdentifier = DiskChecker.Application.Services.DriveIdentityResolver.BuildLockIdentifier(card.Drive);

        if (card.IsLocked)
        {
            // Unlock - but warn for system disk
            if (card.IsSystemDisk)
            {
                StatusMessage = L.Get("DiskSelection.Status.SystemLocked");
                return;
            }
            await _settingsService.UnlockDiskAsync(diskPath);
            if (!string.Equals(lockIdentifier, diskPath, StringComparison.OrdinalIgnoreCase))
            {
                await _settingsService.UnlockDiskAsync(lockIdentifier);
            }
            card.IsLocked = false;
            StatusMessage = L.Get("DiskSelection.Status.Unlocked", card.DisplayName);
        }
        else
        {
            // Replace any legacy path lock with the stable identity when available.
            if (await _settingsService.IsDiskLockedAsync(diskPath))
            {
                await _settingsService.UnlockDiskAsync(diskPath);
            }
            await _settingsService.LockDiskAsync(lockIdentifier);
            card.IsLocked = true;
            StatusMessage = L.Get("DiskSelection.Status.Locked", card.DisplayName);
        }
    }
    
    /// <summary>
    /// Show last test preview for a disk with test history.
    /// </summary>
    [RelayCommand]
    private async Task ShowTestPreview(DiskStatusCardItem card)
    {
        if (card?.Drive == null)
        {
            return;
        }

        var diskCard = await FindDiskCardAsync(card.Drive);
        if (diskCard == null)
        {
            await _dialogService.ShowInfoAsync(L.Get("Common.NoHistory"), L.Get("Common.DiskNoCard"));
            return;
        }

        var sessions = (await _diskCardRepository.GetTestSessionsAsync(diskCard.Id))
            .OrderByDescending(s => s.TestedAt)
            .ToList();

        if (sessions.Count == 0)
        {
            await _dialogService.ShowInfoAsync(L.Get("Common.NoHistory"), L.Get("Common.DiskNotTested"));
            return;
        }

        var last = sessions[0];
        var previous = sessions.Count > 1 ? sessions[1] : null;
        card.HasTestHistory = true;
        card.LatestTest = last;

        var trendLine = L.Get("DiskSelection.Trend.FirstTest");
        if (previous != null)
        {
            var scoreDelta = last.Score - previous.Score;
            var errorDelta = last.ErrorCount - previous.ErrorCount;
            var tempDelta = last.Temperature - previous.Temperature;

            var scoreTrend = scoreDelta > 0 ? L.Get("DiskSelection.Trend.Improvement") : scoreDelta < 0 ? L.Get("DiskSelection.Trend.Worsening") : L.Get("DiskSelection.Trend.Unchanged");
            var errorsTrend = errorDelta < 0 ? L.Get("DiskSelection.Trend.FewerErrors") : errorDelta > 0 ? L.Get("DiskSelection.Trend.MoreErrors") : L.Get("DiskSelection.Trend.Unchanged");
            var tempTrend = tempDelta < 0 ? L.Get("DiskSelection.Trend.LowerTemp") : tempDelta > 0 ? L.Get("DiskSelection.Trend.HigherTemp") : L.Get("DiskSelection.Trend.SameTemp");

            trendLine = L.Get("DiskSelection.Trend.Line", scoreTrend,
                scoreDelta.ToString("+0;-0;0", CultureInfo.InvariantCulture),
                errorsTrend,
                errorDelta.ToString("+0;-0;0", CultureInfo.InvariantCulture),
                tempTrend,
                tempDelta.ToString("+0;-0;0", CultureInfo.InvariantCulture));
        }

        var timeline = string.Join(
            Environment.NewLine,
            sessions.Take(3).Select((s, i) =>
                $"{i + 1}. {s.TestedAt:dd.MM.yyyy HH:mm} | {s.TestType} | {s.Grade} | {s.Score:F0}/100"));

        var notesLine = string.IsNullOrWhiteSpace(last.Notes)
            ? string.Empty
            : L.Get("DiskSelection.Preview.Notes", Environment.NewLine, last.Notes);

        var message =
            L.Get("DiskSelection.Preview.LastTest") + Environment.NewLine +
            L.Get("DiskSelection.Preview.Date", last.TestedAt.ToString("dd.MM.yyyy HH:mm")) + Environment.NewLine +
            L.Get("DiskSelection.Preview.Type", last.TestType) + Environment.NewLine +
            L.Get("DiskSelection.Preview.Result", last.Grade, last.Score.ToString("F0", CultureInfo.InvariantCulture)) + Environment.NewLine +
            L.Get("DiskSelection.Preview.Temperature", last.Temperature) + Environment.NewLine +
            L.Get("DiskSelection.Preview.Errors", last.ErrorCount) + Environment.NewLine +
            L.Get("DiskSelection.Preview.Sectors", last.SectorsTested.ToString("N0")) + Environment.NewLine +
            L.Get("DiskSelection.Preview.Duration", last.Duration) +
            notesLine +
            Environment.NewLine + Environment.NewLine + trendLine + Environment.NewLine +
            Environment.NewLine + L.Get("DiskSelection.Preview.LastThree") + Environment.NewLine + timeline + Environment.NewLine + Environment.NewLine +
            L.Get("DiskSelection.Preview.OpenCard");

        var viewCard = await _dialogService.ShowConfirmationAsync(string.Format(L.Get("DiskSelection.HistoryTitle"), card.DisplayName), message);

        if (viewCard)
        {
            _selectedDiskService.SelectedDisk = card.Drive;
            _selectedDiskService.SelectedDiskDisplayName = card.DisplayName;
            _selectedDiskService.IsSelectedDiskLocked = card.IsLocked;
            _navigationService.NavigateTo<DiskCardDetailViewModel>();
        }
    }
}
