using System;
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
    
    private string _loadingState = "Načítám disky...";
    private bool _isBusy = true;
    private string _statusMessage = "Připraven";
    private CoreDriveInfo? _selectedDrive;
    
    // System disk quick report properties
    private string _systemDiskName = "Načítám...";
    private string _systemDiskGrade = "?";
    private string _systemDiskTemperature = "N/A";
    private string _systemDiskSummary = "Načítám data...";
    
    // Dashboard properties
    private int _physicalDiskCount;
    private string _totalCapacity = "0 GB";
    private int _healthyDiskCount;
    private string _healthSummary = "Načítám...";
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
            LoadingState = "Načítám disky...";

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
                ? "Žádné disky nenalezeny"
                : gradedCount == 0
                    ? "SMART data nedostupná – disky nelze hodnotit"
                    : healthyCount == gradedCount
                        ? unknownCount > 0
                            ? $"Hodnocené disky v pořádku ({unknownCount}× bez SMART)"
                            : "Všechny disky v pořádku"
                        : $"{gradedCount - healthyCount} disků potřebuje pozornost";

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

            LoadingState = DiskCards.Count > 0 ? $"Načteno {DiskCards.Count} disků" : "Žádné disky nenalezeny";
            StatusMessage = $"Nalezeno {DiskCards.Count} disků";

            // Check if SMART access was denied due to permissions
            if (_smartaProvider.LastOperationWasPermissionDenied)
            {
                StatusMessage = "⚠️ SMART data nedostupná – spusťte aplikaci s právy root (sudo)";
            }
        }
        catch (Exception ex)
        {
            LoadingState = $"Chyba: {ex.Message}";
            StatusMessage = "Nepodařilo se načíst disky";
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
        
        // Check if disk is locked
        var isLocked = lockedDisks.Any(p => IsSameDiskk(p, drive.Path)) || isSystemDisk;
        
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
            IsSystemDiskLabel = isSystemDisk ? "Systémový disk" : "",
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
    
    private static string BuildPartitionsDisplay(CoreDriveInfo drive)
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
            result += $" +{drive.Volumes.Count - 4} dalších";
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
    
    private static bool IsSameDiskk(string identifier1, string identifier2)
    {
        if (string.IsNullOrEmpty(identifier1) || string.IsNullOrEmpty(identifier2)) return false;
        
        // Direct match
        if (string.Equals(identifier1, identifier2, StringComparison.OrdinalIgnoreCase)) return true;
        
        // Extract drive number from path
        var num1 = ExtractDriveNumber(identifier1);
        var num2 = ExtractDriveNumber(identifier2);
        
        if (num1.HasValue && num2.HasValue)
        {
            return num1.Value == num2.Value;
        }
        
        return false;
    }
    
    private static int? ExtractDriveNumber(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var digits = new string(path.Where(char.IsDigit).ToArray());
        if (int.TryParse(digits, out var num))
        {
            return num;
        }
        return null;
    }

    private void AddBasicDriveCard(CoreDriveInfo drive, List<string> lockedDisks)
    {
        var isSystemDisk = drive.IsSystemDisk;
        var isLocked = lockedDisks.Any(p => IsSameDiskk(p, drive.Path)) || isSystemDisk;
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
            IsSystemDiskLabel = isSystemDisk ? "Systémový disk" : "",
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
            SystemDiskName = "Systémový disk nenalezen";
            SystemDiskGrade = "?";
            SystemDiskTemperature = "N/A";
            SystemDiskSummary = "Nelze najít systémový disk";
            return;
        }

        SystemDiskName = !string.IsNullOrEmpty(smartData?.DeviceModel)
            ? smartData.DeviceModel
            : systemDisk.Name ?? "Neznámý disk";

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
                summaryParts.Add($"Hodiny: {smartData.PowerOnHours}h");
            if (smartData.ReallocatedSectorCount > 0)
                summaryParts.Add($"Reallocated: {smartData.ReallocatedSectorCount}");
            if (smartData.PendingSectorCount > 0)
                summaryParts.Add($"Pending: {smartData.PendingSectorCount}");
            
            SystemDiskSummary = quality == null
                ? "SMART data nedostupná – disk nelze hodnotit"
                : summaryParts.Count > 0
                    ? string.Join(" | ", summaryParts)
                    : "Stav disku: OK";
        }
        else
        {
            SystemDiskGrade = "N/A";
            SystemDiskTemperature = "N/A";
            SystemDiskSummary = "SMART data nedostupná";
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
        
        StatusMessage = $"Vybrán disk: {card.DisplayName}";
        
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

        if (card.IsLocked)
        {
            // Unlock - but warn for system disk
            if (card.IsSystemDisk)
            {
                StatusMessage = "Systémový disk nelze odemknout - je chráněn automaticky";
                return;
            }
            await _settingsService.UnlockDiskAsync(diskPath);
            card.IsLocked = false;
            StatusMessage = $"Disk {card.DisplayName} odemčen";
        }
        else
        {
            // Lock
            await _settingsService.LockDiskAsync(diskPath);
            card.IsLocked = true;
            StatusMessage = $"Disk {card.DisplayName} zamčen";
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

        var trendLine = "Trend: první uložený test";
        if (previous != null)
        {
            var scoreDelta = last.Score - previous.Score;
            var errorDelta = last.ErrorCount - previous.ErrorCount;
            var tempDelta = last.Temperature - previous.Temperature;

            var scoreTrend = scoreDelta > 0 ? "zlepšení" : scoreDelta < 0 ? "zhoršení" : "beze změny";
            var errorsTrend = errorDelta < 0 ? "méně chyb" : errorDelta > 0 ? "více chyb" : "beze změny";
            var tempTrend = tempDelta < 0 ? "nižší teplota" : tempDelta > 0 ? "vyšší teplota" : "stejná teplota";

            trendLine =
                $"Trend vs předchozí test: {scoreTrend} (Δ skóre {scoreDelta:+0;-0;0}), " +
                $"{errorsTrend} (Δ chyb {errorDelta:+0;-0;0}), " +
                $"{tempTrend} (Δ {tempDelta:+0;-0;0}°C)";
        }

        var timeline = string.Join(
            Environment.NewLine,
            sessions.Take(3).Select((s, i) =>
                $"{i + 1}. {s.TestedAt:dd.MM.yyyy HH:mm} | {s.TestType} | {s.Grade} | {s.Score:F0}/100"));

        var notesLine = string.IsNullOrWhiteSpace(last.Notes)
            ? string.Empty
            : $"{Environment.NewLine}Poznámky: {last.Notes}";

        var message =
            $"Poslední test:{Environment.NewLine}" +
            $"Datum: {last.TestedAt:dd.MM.yyyy HH:mm}{Environment.NewLine}" +
            $"Typ testu: {last.TestType}{Environment.NewLine}" +
            $"Výsledek: {last.Grade} (Skóre: {last.Score:F0}/100){Environment.NewLine}" +
            $"Teplota: {last.Temperature}°C{Environment.NewLine}" +
            $"Chyby: {last.ErrorCount}{Environment.NewLine}" +
            $"Sektory testovány: {last.SectorsTested:N0}{Environment.NewLine}" +
            $"Trvání: {last.Duration} min" +
            notesLine +
            $"{Environment.NewLine}{Environment.NewLine}{trendLine}{Environment.NewLine}" +
            $"{Environment.NewLine}Poslední 3 testy:{Environment.NewLine}{timeline}{Environment.NewLine}{Environment.NewLine}" +
            "Chcete otevřít kompletní kartu disku?";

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
