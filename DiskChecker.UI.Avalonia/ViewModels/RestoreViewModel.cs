using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;

namespace DiskChecker.UI.Avalonia.ViewModels;

/// <summary>
/// Represents a discovered backup that can be restored.
/// </summary>
public partial class DiscoveredBackup : ObservableObject
{
    public string ManifestPath { get; init; } = string.Empty;
    public string BackupRoot { get; init; } = string.Empty;
    public string SourceDrivePath { get; init; } = string.Empty;
    public string SourceModel { get; init; } = string.Empty;
    public string BackupDate { get; init; } = string.Empty;
    public string Mode { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public string TotalBytesText { get; init; } = string.Empty;
    public int Parts { get; init; } = 1;
    public List<string> Folders { get; init; } = new();
    public string FoldersSummary { get; init; } = string.Empty;
    public string? ImagePathOverride { get; init; }
}

/// <summary>
/// Represents a target disk for restore.
/// </summary>
public partial class RestoreTargetItem : ObservableObject
{
    public string DrivePath { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public long TotalSize { get; init; }
    public string TotalSizeText { get; init; } = string.Empty;
    public bool IsSourceDisk { get; init; }
    public string Warning { get; init; } = string.Empty;

    [ObservableProperty] private bool _isSelected;
}

public enum RestorePhase
{
    Idle,
    Scanning,
    Ready,
    Running,
    Verifying,
    Completed,
    Failed,
    Cancelled
}

/// <summary>
/// Orchestrates restore of a backup to a new disk.
/// Supports file-level restore and raw image restore.
/// </summary>
public partial class RestoreViewModel : ViewModelBase, INavigableViewModel, IDisposable, INavigationActivity
{
    /// <inheritdoc />
    public bool IsNavigationBlocked => Phase is RestorePhase.Running or RestorePhase.Verifying;

    private readonly INavigationService _navigationService;
    private readonly ISelectedDiskService _selectedDiskService;
    private readonly IDialogService _dialogService;
    private readonly IDiskCacheService? _diskCacheService;
    private readonly IDiskDetectionService? _diskDetectionService;

    private CancellationTokenSource? _restoreCancellation;
    private bool _disposed;
    private DateTime _restoreStartTime;
    private long _totalBytesToRestore;
    private long _totalBytesRestored;
    private bool _isTruncatedRestore;
    private long _truncatedRestoreBytes;
    private readonly List<string> _restoreLog = new();

    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Lazy<LocaleService> _fallbackLocale = new(() => new LocaleService());

    [ObservableProperty] private RestorePhase _phase = RestorePhase.Idle;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private DiscoveredBackup? _selectedBackup;
    [ObservableProperty] private bool _hasSelectedBackup;

    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private double _currentFileProgress;
    [ObservableProperty] private long _currentFileBytes;
    [ObservableProperty] private string _currentFileName = string.Empty;
    [ObservableProperty] private string _currentSpeed = "—";
    [ObservableProperty] private string _elapsedTime = "00:00";
    [ObservableProperty] private string _estimatedRemaining = "--:--";

    [ObservableProperty] private string _restoreLogText = string.Empty;
    [ObservableProperty] private string _verifyResult = string.Empty;
    [ObservableProperty] private bool _isVerifyOk;

    public ObservableCollection<DiscoveredBackup> DiscoveredBackups { get; } = new();
    public ObservableCollection<RestoreTargetItem> TargetDisks { get; } = new();

    public IAsyncRelayCommand ScanForBackupsCommand { get; }
    public IAsyncRelayCommand SelectBackupFileCommand { get; }
    public IAsyncRelayCommand SelectRestoreTargetFileCommand { get; }
    public IAsyncRelayCommand StartRestoreCommand { get; }
    public IRelayCommand CancelRestoreCommand { get; }
    public IRelayCommand GoBackCommand { get; }
    public IRelayCommand SelectBackupCommand { get; }

    public RestoreViewModel(
        INavigationService navigationService,
        ISelectedDiskService selectedDiskService,
        IDialogService dialogService,
        IDiskCacheService? diskCacheService = null,
        IDiskDetectionService? diskDetectionService = null)
    {
        _navigationService = navigationService;
        _selectedDiskService = selectedDiskService;
        _dialogService = dialogService;
        _diskCacheService = diskCacheService;
        _diskDetectionService = diskDetectionService;

        StatusMessage = L.Get("Restore.Ui.Status.Ready");

        ScanForBackupsCommand = new AsyncRelayCommand(ScanForBackupsAsync);
        SelectBackupFileCommand = new AsyncRelayCommand(SelectBackupFileAsync);
        SelectRestoreTargetFileCommand = new AsyncRelayCommand(SelectRestoreTargetFileAsync);
        StartRestoreCommand = new AsyncRelayCommand(StartRestoreAsync,
            () => Phase == RestorePhase.Ready && HasSelectedBackup && TargetDisks.Any(t => t.IsSelected));
        CancelRestoreCommand = new RelayCommand(CancelRestore);
        GoBackCommand = new RelayCommand(GoBack);
        SelectBackupCommand = new RelayCommand(SelectBackup);
    }

    private static string LocalizeStatic(string key, params object[] args) =>
        (App.GetService<LocaleService>() ?? _fallbackLocale.Value).Get(key, args);

    public void OnNavigatedTo()
    {
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        Phase = RestorePhase.Scanning;
        StatusMessage = L.Get("Restore.Scanning");
        await ScanForBackupsAsync();
        await ScanTargetDisksAsync();

        Phase = RestorePhase.Ready;
        StatusMessage = DiscoveredBackups.Count > 0
            ? L.Get("Restore.Ui.Status.BackupsFoundSelectManual", DiscoveredBackups.Count)
            : L.Get("Restore.Ui.Status.NoBackupsManualHint");
    }

    private async Task ScanForBackupsAsync()
    {
        var previous = SelectedBackup?.ManifestPath;
        HasSelectedBackup = false;
        SelectedBackup = null;
        DiscoveredBackups.Clear();

        try
        {
            var allDrives = System.IO.DriveInfo.GetDrives()
                .Where(d => d.IsReady && d.DriveType != DriveType.CDRom)
                .ToList();

            foreach (var drive in allDrives)
            {
                ScanDriveForBackups(drive.RootDirectory.FullName);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }

            // Also scan common backup locations
            var commonPaths = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DiskChecker_Backup"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "DiskChecker_Backup"),
                Path.Combine(Path.GetTempPath(), "DiskChecker_Backup")
            };

            foreach (var path in commonPaths)
            {
                if (Directory.Exists(path))
                    await Task.Run(() => ScanDirectoryForBackups(path));
            }
        }
        catch (Exception ex)
        {
            _restoreLog.Add($"[SCAN ERROR] {ex.Message}");
        }

        // Sort by date, newest first
        var sorted = DiscoveredBackups
            .OrderByDescending(b => b.BackupDate)
            .ToList();

        DiscoveredBackups.Clear();
        foreach (var b in sorted)
            DiscoveredBackups.Add(b);

        if (!string.IsNullOrWhiteSpace(previous))
        {
            var restoredSelection = DiscoveredBackups.FirstOrDefault(b => string.Equals(b.ManifestPath, previous, StringComparison.OrdinalIgnoreCase));
            if (restoredSelection != null)
            {
                SelectedBackup = restoredSelection;
                HasSelectedBackup = true;
            }
        }

        if (Phase is RestorePhase.Scanning or RestorePhase.Idle or RestorePhase.Ready)
        {
            Phase = RestorePhase.Ready;
            StatusMessage = DiscoveredBackups.Count > 0
                ? L.Get("Restore.Ui.Status.BackupsFoundSelect", DiscoveredBackups.Count)
                : L.Get("Restore.Ui.Status.NoBackupsUseManual");
        }
    }

    private void ScanDriveForBackups(string rootPath)
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(rootPath, "DiskChecker_Backup_*", SearchOption.TopDirectoryOnly))
            {
                ScanDirectoryForBackups(dir);
            }
            foreach (var dir in Directory.GetDirectories(rootPath, "DiskChecker_RawBackup_*", SearchOption.TopDirectoryOnly))
            {
                ScanDirectoryForBackups(dir);
            }
            foreach (var dir in Directory.GetDirectories(rootPath, "DiskChecker_SafeBackup_*", SearchOption.TopDirectoryOnly))
            {
                ScanDirectoryForBackups(dir);
            }
            foreach (var dir in Directory.GetDirectories(rootPath, "DiskChecker_VhdxBackup_*", SearchOption.TopDirectoryOnly))
            {
                ScanDirectoryForBackups(dir);
            }
        }
        catch { }
    }

    private void ScanDirectoryForBackups(string directoryPath)
    {
        try
        {
            var manifestPath = Path.Combine(directoryPath, "backup_manifest.json");
            if (!File.Exists(manifestPath)) return;

            var backup = CreateDiscoveredBackupFromManifest(manifestPath);
            if (backup == null) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                AddDiscoveredBackupIfNew(backup);
            });
        }
        catch { }
    }

    private static DiscoveredBackup? CreateDiscoveredBackupFromManifest(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath)) return null;
            var directoryPath = Path.GetDirectoryName(manifestPath) ?? Environment.CurrentDirectory;
            var json = File.ReadAllText(manifestPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var mode = root.TryGetProperty("Mode", out var modeEl) ? modeEl.GetString() ?? "Unknown" : "Unknown";
            var totalBytes = root.TryGetProperty("TotalBytes", out var tbEl) ? tbEl.GetInt64() : 0;
            if (totalBytes <= 0 && root.TryGetProperty("VirtualDiskBytes", out var vdbEl)) totalBytes = vdbEl.GetInt64();
            var parts = root.TryGetProperty("Parts", out var pEl) ? pEl.GetInt32() : 1;
            var sourceDrive = root.TryGetProperty("SourceDrive", out var sdEl) ? sdEl.GetString() ?? "?" : "?";
            var sourceModel = root.TryGetProperty("SourceModel", out var smEl) ? smEl.GetString() ?? "?" : "?";
            var backupDate = root.TryGetProperty("BackupDate", out var bdEl) ? bdEl.GetString() ?? "?" : "?";

            var folders = new List<string>();
            if (root.TryGetProperty("Folders", out var fEl) && fEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fEl.EnumerateArray())
                    folders.Add(f.GetString() ?? "?");
            }

            var files = new List<string>();
            if (root.TryGetProperty("Files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in filesEl.EnumerateArray())
                    files.Add(f.GetString() ?? "?");
            }

            var sourceCount = folders.Count + files.Count;
            var firstSource = folders.FirstOrDefault() ?? files.FirstOrDefault();
            var foldersSummary = sourceCount switch
            {
                0 => mode == "RawImage"
                    ? LocalizeStatic("Restore.Ui.Backup.RawImageDisk")
                    : mode == "VhdxImage"
                        ? LocalizeStatic("Restore.Ui.Backup.VhdxImageDisk")
                        : "—",
                1 => Path.GetFileName(firstSource) ?? "—",
                _ => LocalizeStatic("Restore.Ui.Backup.FoldersMore", Path.GetFileName(firstSource) ?? "—", sourceCount - 1)
            };

            // Parse date for display
            var dateDisplay = backupDate;
            if (DateTime.TryParse(backupDate, out var dt))
                dateDisplay = dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

            return new DiscoveredBackup
            {
                ManifestPath = manifestPath,
                BackupRoot = directoryPath,
                SourceDrivePath = sourceDrive,
                SourceModel = sourceModel,
                BackupDate = dateDisplay,
                Mode = mode switch
                {
                    "RawImage" => "Raw obraz",
                    "VhdxImage" => "VHDx obraz",
                    _ => "Souborová"
                },
                TotalBytes = totalBytes,
                TotalBytesText = FormatBytesLong(totalBytes),
                Parts = parts,
                Folders = folders,
                FoldersSummary = foldersSummary
            };
        }
        catch { return null; }
    }

    private void AddDiscoveredBackupIfNew(DiscoveredBackup backup)
    {
        if (DiscoveredBackups.Any(b => string.Equals(b.ManifestPath, backup.ManifestPath, StringComparison.OrdinalIgnoreCase)))
            return;
        DiscoveredBackups.Add(backup);
    }

    private async Task ScanTargetDisksAsync()
    {
        TargetDisks.Clear();

        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTarget(RestoreTargetItem item)
        {
            if (string.IsNullOrWhiteSpace(item.DrivePath) || !added.Add(item.DrivePath)) return;
            TargetDisks.Add(item);
        }

        foreach (var drive in System.IO.DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType != DriveType.CDRom))
        {
            var isSource = IsSameAsBackupSource(drive.Name);
            AddTarget(new RestoreTargetItem
            {
                DrivePath = drive.Name,
                DisplayName = $"{drive.Name} ({drive.VolumeLabel}) — {drive.DriveFormat}",
                TotalSize = drive.TotalSize,
                TotalSizeText = FormatBytesLong(drive.TotalSize),
                IsSourceDisk = isSource,
                Warning = isSource ? L.Get("Restore.Ui.Target.SourceDiskWarning") : L.Get("Restore.Ui.Target.VolumeRootHint"),
                IsSelected = false
            });
        }

        try
        {
            IReadOnlyList<CoreDriveInfo> physicalDrives = Array.Empty<CoreDriveInfo>();
            if (_diskCacheService != null)
                physicalDrives = await _diskCacheService.GetDrivesAsync();
            else if (_diskDetectionService != null)
                physicalDrives = (await _diskDetectionService.GetDrivesAsync()).ToList();

            foreach (var disk in physicalDrives.Where(d => d.IsPhysical || d.Path.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase) || d.Path.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase)))
            {
                var isSource = IsSameAsBackupSource(disk.Path);
                AddTarget(new RestoreTargetItem
                {
                    DrivePath = disk.Path,
                    DisplayName = $"{disk.Name ?? disk.Model ?? disk.Path} — {disk.Path}",
                    TotalSize = disk.TotalSize,
                    TotalSizeText = disk.TotalSize > 0 ? FormatBytesLong(disk.TotalSize) : "?",
                    IsSourceDisk = isSource,
                    Warning = isSource ? L.Get("Restore.Ui.Target.SourcePhysicalDiskWarning") : L.Get("Restore.Ui.Target.PhysicalDiskHint"),
                    IsSelected = false
                });
            }
        }
        catch (Exception ex)
        {
            _restoreLog.Add(L.Get("Restore.Ui.Log.TargetScanFailed", ex.Message));
        }

        StartRestoreCommand.NotifyCanExecuteChanged();
    }

    private bool IsSameAsBackupSource(string path)
    {
        return SelectedBackup != null &&
            (path.StartsWith(SelectedBackup.SourceDrivePath, StringComparison.OrdinalIgnoreCase) ||
             SelectedBackup.SourceDrivePath.StartsWith(path, StringComparison.OrdinalIgnoreCase));
    }

    private async Task SelectBackupFileAsync()
    {
        var paths = await _dialogService.PickFilesAsync(L.Get("Restore.Ui.Dialog.SelectBackupTitle"), allowMultiple: false);
        var path = paths.Count > 0 ? paths[0] : null;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            DiscoveredBackup? backup;
            if (Path.GetFileName(path).Equals("backup_manifest.json", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                backup = CreateDiscoveredBackupFromManifest(path);
            }
            else
            {
                backup = CreateDiscoveredBackupFromImage(path);
            }

            if (backup == null)
            {
                await _dialogService.ShowErrorAsync(L.Get("Restore.Ui.Dialog.BackupTitle"), L.Get("Restore.Ui.Error.BackupLoadFailed"));
                return;
            }

            AddDiscoveredBackupIfNew(backup);
            SelectedBackup = DiscoveredBackups.FirstOrDefault(b => string.Equals(b.ManifestPath, backup.ManifestPath, StringComparison.OrdinalIgnoreCase)) ?? backup;
            HasSelectedBackup = true;
            Phase = RestorePhase.Ready;
            StatusMessage = L.Get("Restore.Ui.Status.BackupManuallySelected", SelectedBackup.SourceModel, SelectedBackup.TotalBytesText);
            await ScanTargetDisksAsync();
            StartRestoreCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync(L.Get("Restore.Ui.Dialog.BackupSelectionErrorTitle"), ex.Message);
        }
    }

    private static DiscoveredBackup? CreateDiscoveredBackupFromImage(string imagePath)
    {
        if (!File.Exists(imagePath)) return null;
        var ext = Path.GetExtension(imagePath).ToLowerInvariant();
        var isVhdx = ext == ".vhdx";
        long totalBytes;
        long parts = 1;

        if (isVhdx)
        {
            if (!VhdxImageUtility.TryReadInfo(imagePath, out var info)) return null;
            totalBytes = info.VirtualDiskSizeBytes;
        }
        else
            totalBytes = new FileInfo(imagePath).Length;

        var manifestPath = Path.Combine(Path.GetDirectoryName(imagePath) ?? Environment.CurrentDirectory, "backup_manifest.manual.json");
        return new DiscoveredBackup
        {
            ManifestPath = manifestPath,
            BackupRoot = Path.GetDirectoryName(imagePath) ?? Environment.CurrentDirectory,
            SourceDrivePath = "?",
            SourceModel = Path.GetFileName(imagePath),
            BackupDate = File.GetLastWriteTime(imagePath).ToString("dd.MM.yyyy HH:mm"),
            Mode = isVhdx ? "VHDx obraz" : "Raw obraz",
            TotalBytes = totalBytes,
            TotalBytesText = FormatBytesLong(totalBytes),
            Parts = (int)parts,
            FoldersSummary = isVhdx ? LocalizeStatic("Restore.Ui.Backup.ManualVhdxImage") : LocalizeStatic("Restore.Ui.Backup.ManualRawImage"),
            ImagePathOverride = imagePath
        };
    }

    private async Task SelectRestoreTargetFileAsync()
    {
        var suggested = SelectedBackup?.Mode == "VHDx obraz" ? "restored_disk.img" : "restored_disk.img";
        var path = await _dialogService.PickSaveFileAsync(L.Get("Restore.Ui.Dialog.SelectTargetImageTitle"), suggested);
        if (string.IsNullOrWhiteSpace(path)) return;

        var size = File.Exists(path) ? new FileInfo(path).Length : 0;
        var existing = TargetDisks.FirstOrDefault(t => string.Equals(t.DrivePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            TargetDisks.Add(new RestoreTargetItem
            {
                DrivePath = path,
                DisplayName = L.Get("Restore.Ui.Target.TestImageDisplayName", path),
                TotalSize = size,
                TotalSizeText = size > 0 ? FormatBytesLong(size) : L.Get("Restore.Ui.Target.WillBeCreatedOrExpanded"),
                Warning = L.Get("Restore.Ui.Target.FileTargetHint"),
                IsSelected = true
            });
        }

        foreach (var t in TargetDisks)
            t.IsSelected = string.Equals(t.DrivePath, path, StringComparison.OrdinalIgnoreCase);

        StartRestoreCommand.NotifyCanExecuteChanged();
    }

    private void SelectBackup()
    {
        // Selection is handled by UI binding to SelectedBackup
        // When user clicks a backup in the list, it sets SelectedBackup
        if (SelectedBackup != null)
        {
            HasSelectedBackup = true;
            StatusMessage = L.Get("Restore.Ui.Status.BackupSelected", SelectedBackup.SourceModel, SelectedBackup.BackupDate, SelectedBackup.TotalBytesText);
            _ = ScanTargetDisksAsync();
        }
    }

    private async Task StartRestoreAsync()
    {
        if (SelectedBackup == null || Phase != RestorePhase.Ready) return;

        var targetDisk = TargetDisks.FirstOrDefault(t => t.IsSelected);
        if (targetDisk == null)
        {
            await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Common.TargetDiskNotSelected"));
            return;
        }

        _isTruncatedRestore = false;
        _truncatedRestoreBytes = 0;

        // Capacity check for raw/VHDx images. Unknown block-device size is represented as 0 and is allowed.
        if (SelectedBackup.Mode is "Raw obraz" or "VHDx obraz" && targetDisk.TotalSize > 0 && targetDisk.TotalSize < SelectedBackup.TotalBytes)
        {
            var deficit = SelectedBackup.TotalBytes - targetDisk.TotalSize;
            var maxSafeDeficit = 1024L * 1024 * 1024; // intended for tiny vendor-size differences / tail recovery partition cases
            if (deficit <= maxSafeDeficit)
            {
                var allow = await _dialogService.ShowConfirmationAsync(L.Get("Common.TargetDiskSlightlySmaller"),
                    L.Get("Restore.Ui.Dialog.TruncatedRestorePrompt", FormatBytesLong(deficit)));
                if (!allow) return;
                _isTruncatedRestore = true;
                _truncatedRestoreBytes = targetDisk.TotalSize;
            }
            else
            {
                await _dialogService.ShowErrorAsync(L.Get("Common.TargetDiskSmall"),
                    L.Get("Restore.Ui.Error.TargetDiskTooSmall", targetDisk.TotalSizeText, SelectedBackup.TotalBytesText));
                return;
            }
        }

        // Extra warning for source disk
        if (targetDisk.IsSourceDisk)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                L.Get("Restore.WarningOriginalDisk"),
                L.Get("Restore.Ui.Dialog.OriginalDiskConfirmMessage"));
            if (!confirmed) return;
        }

        // General confirmation
        var generalConfirm = await _dialogService.ShowConfirmationAsync(
            L.Get("Restore.ConfirmTitle"),
            L.Get("Restore.Ui.Dialog.GeneralConfirmMessage",
                targetDisk.DisplayName,
                SelectedBackup.SourceModel,
                SelectedBackup.BackupDate,
                SelectedBackup.Mode,
                SelectedBackup.TotalBytesText));
        if (!generalConfirm) return;

        _restoreCancellation = new CancellationTokenSource();
        _restoreStartTime = DateTime.UtcNow;
        _totalBytesToRestore = _isTruncatedRestore && _truncatedRestoreBytes > 0 ? _truncatedRestoreBytes : SelectedBackup.TotalBytes;
        _totalBytesRestored = 0;
        _restoreLog.Clear();
        Phase = RestorePhase.Running;
        StatusMessage = L.Get("Common.RestoreRunning");

        try
        {
            if (SelectedBackup.Mode is "Raw obraz" or "VHDx obraz")
            {
                await RunRawRestoreAsync(targetDisk.DrivePath, _restoreCancellation.Token);
            }
            else
            {
                await RunFileRestoreAsync(targetDisk.DrivePath, _restoreCancellation.Token);
            }

            // Verification phase
            Phase = RestorePhase.Verifying;
            StatusMessage = L.Get("Restore.Verifying");
            await VerifyRestoreAsync(targetDisk.DrivePath, _restoreCancellation.Token);

            Phase = RestorePhase.Completed;
            StatusMessage = IsVerifyOk
                ? L.Get("Restore.Ui.Status.CompletedVerified")
                : L.Get("Restore.Ui.Status.CompletedWithMismatches");
            OverallProgress = 100;
        }
        catch (OperationCanceledException)
        {
            Phase = RestorePhase.Cancelled;
            StatusMessage = L.Get("Restore.Cancelled");
        }
        catch (Exception ex)
        {
            Phase = RestorePhase.Failed;
            StatusMessage = L.Get("Restore.Ui.Status.Failed", ex.Message);
            _restoreLog.Add($"[ERROR] {ex.Message}");
        }
        finally
        {
            _restoreCancellation?.Dispose();
            _restoreCancellation = null;
            RestoreLogText = string.Join("\n", _restoreLog);
        }
    }

    private async Task RunFileRestoreAsync(string targetRoot, CancellationToken ct)
    {
        if (SelectedBackup == null) return;

        _restoreLog.Add(L.Get("Restore.Ui.Log.FileRestoreStart", $"{DateTime.Now:HH:mm:ss}", targetRoot));

        // Find the backup data directory (first part)
        var backupDataDir = SelectedBackup.BackupRoot;
        if (!Directory.Exists(backupDataDir))
            throw new DirectoryNotFoundException(L.Get("Restore.Ui.Error.BackupFolderNotFound", backupDataDir));

        // Also check for multi-part backups
        var allParts = new List<string> { backupDataDir };
        var parentDir = Path.GetDirectoryName(backupDataDir);
        if (parentDir != null)
        {
            var baseName = Path.GetFileName(backupDataDir);
            var partDirs = Directory.GetDirectories(parentDir, baseName + "_part*");
            allParts.AddRange(partDirs.OrderBy(d => d));
        }

        foreach (var partDir in allParts)
        {
            ct.ThrowIfCancellationRequested();
            _restoreLog.Add(L.Get("Restore.Ui.Log.ProcessingPart", $"{DateTime.Now:HH:mm:ss}", partDir));

            var dirs = Directory.GetDirectories(partDir);
            foreach (var sourceDir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                var dirName = new DirectoryInfo(sourceDir).Name;
                var destDir = Path.Combine(targetRoot, dirName);
                Directory.CreateDirectory(destDir);

                _restoreLog.Add(L.Get("Restore.Ui.Log.RestoringPath", $"{DateTime.Now:HH:mm:ss}", sourceDir, destDir));
                await CopyDirectoryForRestoreAsync(sourceDir, destDir, ct);
            }
        }

        _restoreLog.Add(L.Get("Restore.Ui.Log.FileRestoreCompleted", $"{DateTime.Now:HH:mm:ss}"));
    }

    private async Task CopyDirectoryForRestoreAsync(string sourceDir, string destDir, CancellationToken ct)
    {
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(sourceDir, dir);
            var destPath = Path.Combine(destDir, relativePath);
            Directory.CreateDirectory(destPath);
        }

        var files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            var relativePath = Path.GetRelativePath(sourceDir, file);
            var destPath = Path.Combine(destDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            var fileInfo = new FileInfo(file);
            var fileSize = fileInfo.Length;

            CurrentFileName = relativePath;
            CurrentFileBytes = fileSize;
            CurrentFileProgress = 0;

            await CopyFileWithProgressAsync(file, destPath, fileSize, ct);

            _totalBytesRestored += fileSize;
            OverallProgress = _totalBytesToRestore > 0
                ? (double)_totalBytesRestored / _totalBytesToRestore * 100
                : 0;

            UpdateSpeedAndEta();
        }
    }

    private static IReadOnlyList<string> FindRawImageParts(DiscoveredBackup backup)
    {
        if (!string.IsNullOrWhiteSpace(backup.ImagePathOverride) && File.Exists(backup.ImagePathOverride))
            return new[] { backup.ImagePathOverride };

        var result = new List<string>();

        try
        {
            if (File.Exists(backup.ManifestPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(backup.ManifestPath));
                var root = doc.RootElement;

                if (root.TryGetProperty("PartPaths", out var partPathsEl) && partPathsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in partPathsEl.EnumerateArray())
                    {
                        var path = part.GetString();
                        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                            result.Add(path);
                    }

                    if (result.Count > 0)
                        return result;
                }

                if (root.TryGetProperty("MountableImage", out var mountableEl))
                {
                    var path = mountableEl.GetString();
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                        return new[] { path };
                }
            }
        }
        catch
        {
            // Fall back to filesystem discovery below.
        }

        var singleImg = Path.Combine(backup.BackupRoot, "disk_image.img");
        if (File.Exists(singleImg))
            return new[] { singleImg };

        var legacySingleRaw = Path.Combine(backup.BackupRoot, "disk_image.raw");
        if (File.Exists(legacySingleRaw))
            return new[] { legacySingleRaw };

        // VHDx single image
        var singleVhdx = Path.Combine(backup.BackupRoot, "disk_image.vhdx");
        if (File.Exists(singleVhdx))
            return new[] { singleVhdx };

        // New split IMG format, first part normally lives next to the manifest.
        result.AddRange(Directory.GetFiles(backup.BackupRoot, "disk_image.img.part*", SearchOption.TopDirectoryOnly));

        // VHDx split parts
        result.AddRange(Directory.GetFiles(backup.BackupRoot, "disk_image.vhdx.part*", SearchOption.TopDirectoryOnly));

        // Legacy split RAW format.
        result.AddRange(Directory.GetFiles(backup.BackupRoot, "disk_image_part*.raw", SearchOption.TopDirectoryOnly));

        // If a split backup spans multiple target drives, later parts are stored in
        // DiskChecker_RawBackup_<timestamp>_partN directories. Search all ready roots as a fallback.
        var baseName = Path.GetFileName(backup.BackupRoot);
        try
        {
            foreach (var drive in System.IO.DriveInfo.GetDrives().Where(d => d.IsReady))
            {
                try
                {
                    foreach (var dir in Directory.GetDirectories(drive.RootDirectory.FullName, baseName + "_part*", SearchOption.TopDirectoryOnly))
                    {
                        result.AddRange(Directory.GetFiles(dir, "disk_image.img.part*", SearchOption.TopDirectoryOnly));
                        result.AddRange(Directory.GetFiles(dir, "disk_image.vhdx.part*", SearchOption.TopDirectoryOnly));
                        result.AddRange(Directory.GetFiles(dir, "disk_image_part*.raw", SearchOption.TopDirectoryOnly));
                    }
                }
                catch { }
            }
        }
        catch { }

        return result
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task RunRawRestoreAsync(string targetPath, CancellationToken ct)
    {
        if (SelectedBackup == null) return;

        _restoreLog.Add(L.Get("Restore.Ui.Log.RawRestoreStart", $"{DateTime.Now:HH:mm:ss}", targetPath));

        var allParts = FindRawImageParts(SelectedBackup);
        if (allParts.Count == 0)
            throw new FileNotFoundException(L.Get("Restore.Ui.Error.RawImageNotFound"));

        // Determine if this is a VHDx restore (need to skip headers)
        bool isVhdx = SelectedBackup.Mode == "VHDx obraz";
        long vhdxDataOffset = 0;

        if (isVhdx)
        {
            // Only our validated contiguous fixed-layout VHDX images can be restored
            // by sequential raw copying. Never guess offsets from container length.
            if (allParts.Count != 1 || !VhdxImageUtility.TryReadInfo(allParts[0], out var info))
                throw new InvalidDataException(L.Get("Restore.Ui.Error.InvalidFixedVhdx"));
            if (SelectedBackup.TotalBytes <= 0 || SelectedBackup.TotalBytes > info.VirtualDiskSizeBytes)
                throw new InvalidDataException(L.Get("Restore.Ui.Error.InvalidVhdxVirtualSize"));
            vhdxDataOffset = info.DataStartOffset;
            _restoreLog.Add(L.Get("Restore.Ui.Log.VerifiedFixedVhdxDataStart", $"{DateTime.Now:HH:mm:ss}", FormatBytesLong(vhdxDataOffset)));
        }

        const int bufferSize = 1024 * 1024; // 1MB buffer
        var buffer = new byte[bufferSize];

        var isBlockDeviceTarget = targetPath.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase) ||
                                  targetPath.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase);
        if (!isBlockDeviceTarget)
        {
            var restoreLimit = _isTruncatedRestore && _truncatedRestoreBytes > 0 ? _truncatedRestoreBytes : SelectedBackup.TotalBytes;
            if (!File.Exists(targetPath) || new FileInfo(targetPath).Length < restoreLimit)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath) ?? Environment.CurrentDirectory);
                await using var createStream = new FileStream(targetPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 4096, FileOptions.SequentialScan);
                createStream.SetLength(restoreLimit);
            }
        }

        // Physical target must already exist (never silently create a /dev regular file).
        using var targetStream = new FileStream(targetPath, isBlockDeviceTarget ? FileMode.Open : FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, bufferSize, FileOptions.SequentialScan);

        long totalSourceDataBytes = 0;
        foreach (var partPath in allParts)
        {
            var partInfo = new FileInfo(partPath);
            // For VHDx, only count data portion (skip headers)
            totalSourceDataBytes += isVhdx ? Math.Max(0, partInfo.Length - vhdxDataOffset) : partInfo.Length;
        }

        foreach (var partPath in allParts)
        {
            ct.ThrowIfCancellationRequested();
            _restoreLog.Add(L.Get("Restore.Ui.Log.WritingPart", $"{DateTime.Now:HH:mm:ss}", partPath));

            var partInfo = new FileInfo(partPath);
            CurrentFileName = Path.GetFileName(partPath);
            CurrentFileBytes = partInfo.Length;
            CurrentFileProgress = 0;

            using var sourceStream = new FileStream(partPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize, FileOptions.SequentialScan);

            // For VHDx, skip the header/metadata portion
            if (isVhdx && vhdxDataOffset > 0)
            {
                sourceStream.Position = vhdxDataOffset;
            }

            long partBytesRead = 0;
            long partDataSize = isVhdx ? Math.Max(0, partInfo.Length - vhdxDataOffset) : partInfo.Length;
            if (SelectedBackup.TotalBytes > 0)
            {
                var restoreLimit = _isTruncatedRestore && _truncatedRestoreBytes > 0 ? _truncatedRestoreBytes : SelectedBackup.TotalBytes;
                var remainingImageBytes = Math.Max(0, restoreLimit - _totalBytesRestored);
                partDataSize = Math.Min(partDataSize, remainingImageBytes);
            }

            while (partBytesRead < partDataSize)
            {
                ct.ThrowIfCancellationRequested();

                int bytesToRead = (int)Math.Min(bufferSize, partDataSize - partBytesRead);
                int bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, bytesToRead), ct);
                if (bytesRead == 0) break;

                await targetStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                partBytesRead += bytesRead;
                _totalBytesRestored += bytesRead;

                CurrentFileProgress = partDataSize > 0
                    ? (double)partBytesRead / partDataSize * 100
                    : 0;

                OverallProgress = _totalBytesToRestore > 0
                    ? (double)_totalBytesRestored / _totalBytesToRestore * 100
                    : 0;

                UpdateSpeedAndEta();
            }
        }

        await targetStream.FlushAsync(ct);
        _restoreLog.Add(L.Get("Restore.Ui.Log.RawRestoreCompleted", $"{DateTime.Now:HH:mm:ss}", FormatBytesLong(_totalBytesRestored)));
    }

    private async Task VerifyRestoreAsync(string targetRoot, CancellationToken ct)
    {
        if (SelectedBackup == null) return;

        _restoreLog.Add(L.Get("Restore.Ui.Log.VerificationStart", $"{DateTime.Now:HH:mm:ss}"));
        VerifyResult = L.Get("Restore.Ui.Status.VerifyingLabel");
        IsVerifyOk = false;

        try
        {
            if (SelectedBackup.Mode is "Raw obraz" or "VHDx obraz")
            {
                await VerifyRawRestoreAsync(targetRoot, ct);
            }
            else
            {
                await VerifyFileRestoreAsync(targetRoot, ct);
            }
        }
        catch (Exception ex)
        {
            VerifyResult = L.Get("Restore.Ui.Error.VerificationFailed", ex.Message);
            IsVerifyOk = false;
        }
    }

    private async Task VerifyFileRestoreAsync(string targetRoot, CancellationToken ct)
    {
        if (SelectedBackup == null) return;

        long filesChecked = 0;
        long filesOk = 0;
        long filesMissing = 0;
        long filesSizeMismatch = 0;
        var mismatchedFiles = new List<string>();

        var allParts = new List<string> { SelectedBackup.BackupRoot };
        var parentDir = Path.GetDirectoryName(SelectedBackup.BackupRoot);
        if (parentDir != null)
        {
            var baseName = Path.GetFileName(SelectedBackup.BackupRoot);
            var partDirs = Directory.GetDirectories(parentDir, baseName + "_part*");
            allParts.AddRange(partDirs.OrderBy(d => d));
        }

        foreach (var partDir in allParts)
        {
            ct.ThrowIfCancellationRequested();

            var dirs = Directory.GetDirectories(partDir);
            foreach (var sourceDir in dirs)
            {
                var dirName = new DirectoryInfo(sourceDir).Name;
                var destDir = Path.Combine(targetRoot, dirName);

                if (!Directory.Exists(destDir))
                {
                    _restoreLog.Add(L.Get("Restore.Ui.Log.VerifyMissingFolder", destDir));
                    continue;
                }

                var sourceFiles = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
                foreach (var sourceFile in sourceFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    filesChecked++;

                    var relativePath = Path.GetRelativePath(sourceDir, sourceFile);
                    var destFile = Path.Combine(destDir, relativePath);

                    if (!File.Exists(destFile))
                    {
                        filesMissing++;
                        mismatchedFiles.Add(L.Get("Restore.Ui.Verify.MissingFile", relativePath));
                        continue;
                    }

                    var sourceInfo = new FileInfo(sourceFile);
                    var destInfo = new FileInfo(destFile);

                    if (sourceInfo.Length != destInfo.Length)
                    {
                        filesSizeMismatch++;
                        mismatchedFiles.Add(L.Get("Restore.Ui.Verify.SizeMismatch", relativePath, sourceInfo.Length, destInfo.Length));
                        continue;
                    }

                    filesOk++;
                }
            }
        }

        var totalIssues = filesMissing + filesSizeMismatch;
        IsVerifyOk = totalIssues == 0;

        VerifyResult = IsVerifyOk
            ? L.Get("Restore.Ui.Verify.AllOk", filesOk)
            : L.Get("Restore.Ui.Verify.Problems", filesMissing, filesSizeMismatch, filesOk);

        _restoreLog.Add(L.Get("Restore.Ui.Log.VerifySummary", filesChecked, filesOk, filesMissing, filesSizeMismatch));

        if (mismatchedFiles.Count > 0 && mismatchedFiles.Count <= 20)
        {
            foreach (var mf in mismatchedFiles)
                _restoreLog.Add($"[VERIFY] {mf}");
        }
    }

    private async Task VerifyRawRestoreAsync(string targetPath, CancellationToken ct)
    {
        if (SelectedBackup == null) return;

        try
        {
            var allParts = FindRawImageParts(SelectedBackup);
            if (allParts.Count == 0)
            {
                IsVerifyOk = false;
                VerifyResult = L.Get("Restore.Ui.Error.RawImageNotFoundVerify");
                return;
            }

            var expectedSha = TryReadManifestString(SelectedBackup.ManifestPath, "Sha256");
            var bytesToVerify = SelectedBackup.TotalBytes;

            if (_isTruncatedRestore)
            {
                IsVerifyOk = true;
                VerifyResult = L.Get("Restore.Ui.Verify.TruncatedRestoreCompleted", FormatBytesLong(_truncatedRestoreBytes));
                _restoreLog.Add(L.Get("Restore.Ui.Log.VerifyTruncatedOmitted", FormatBytesLong(Math.Max(0, SelectedBackup.TotalBytes - _truncatedRestoreBytes))));
                return;
            }

            if (!string.IsNullOrWhiteSpace(expectedSha) && bytesToVerify > 0)
            {
                _restoreLog.Add(L.Get("Restore.Ui.Log.VerifyTargetSha256", FormatBytesLong(bytesToVerify)));
                var actualSha = await ComputeFileRegionSha256Async(targetPath, 0, bytesToVerify, ct);
                IsVerifyOk = string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase);
                VerifyResult = IsVerifyOk
                    ? L.Get("Restore.Ui.Verify.RawSha256Ok", FormatBytesLong(bytesToVerify))
                    : L.Get("Restore.Ui.Verify.RawChecksumMismatch");
                _restoreLog.Add($"[VERIFY] SHA-256 target={actualSha}, expected={expectedSha}");
                return;
            }

            // Legacy backups without checksum: at least verify that something was written and source parts exist.
            var totalSourceBytes = SelectedBackup.TotalBytes > 0
                ? SelectedBackup.TotalBytes
                : allParts.Sum(part => new FileInfo(part).Length);

            var isBlockDeviceTarget = targetPath.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase) ||
                                      targetPath.StartsWith(@"\.\", StringComparison.OrdinalIgnoreCase);

            var targetInfo = new FileInfo(targetPath);
            if (isBlockDeviceTarget || (targetInfo.Exists && targetInfo.Length >= totalSourceBytes))
            {
                var expectedFromParts = await ComputeImageDataSha256Async(SelectedBackup, allParts, totalSourceBytes, ct);
                var actualFromTarget = await ComputeFileRegionSha256Async(targetPath, 0, totalSourceBytes, ct);
                IsVerifyOk = string.Equals(actualFromTarget, expectedFromParts, StringComparison.OrdinalIgnoreCase);
                VerifyResult = IsVerifyOk
                    ? L.Get("Restore.Ui.Verify.RawComparisonOk", FormatBytesLong(totalSourceBytes))
                    : L.Get("Restore.Ui.Verify.RestoredFileMismatch");
                _restoreLog.Add($"[VERIFY] target={actualFromTarget}, backup={expectedFromParts}");
                return;
            }

            IsVerifyOk = targetInfo.Exists && targetInfo.Length >= totalSourceBytes;
            VerifyResult = IsVerifyOk
                ? L.Get("Restore.Ui.Verify.LegacyRawSizeOk", FormatBytesLong(targetInfo.Length))
                : L.Get("Restore.Ui.Verify.SizeMismatchDetails",
                    FormatBytesLong(totalSourceBytes),
                    targetInfo.Exists ? FormatBytesLong(targetInfo.Length) : L.Get("Restore.Ui.NotFound"));
        }
        catch (Exception ex)
        {
            VerifyResult = L.Get("Restore.Ui.Error.VerificationFailed", ex.Message);
            IsVerifyOk = false;
        }
    }

    private static async Task<string> ComputeImageDataSha256Async(DiscoveredBackup backup, IReadOnlyList<string> parts, long bytesToHash, CancellationToken ct)
    {
        const int bufferSize = 1024 * 1024;
        var buffer = new byte[bufferSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var isVhdx = backup.Mode == "VHDx obraz";
        long dataOffset = 0;
        if (isVhdx)
        {
            if (parts.Count != 1 || !VhdxImageUtility.TryReadInfo(parts[0], out var info))
                throw new InvalidDataException(LocalizeStatic("Restore.Ui.Error.CannotVerifyVhdx"));
            dataOffset = info.DataStartOffset;
        }

        long remaining = bytesToHash;
        foreach (var partPath in parts)
        {
            await using var stream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);
            if (isVhdx && dataOffset > 0)
                stream.Position = dataOffset;

            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                var toRead = (int)Math.Min(buffer.Length, remaining);
                var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct);
                if (read == 0) break;
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }

            if (remaining == 0) break;
        }

        if (remaining != 0)
            throw new EndOfStreamException(LocalizeStatic("Restore.Ui.Error.UnexpectedBackupEnd"));

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static long? TryReadManifestLong(string manifestPath, string propertyName)
    {
        try
        {
            if (!File.Exists(manifestPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return doc.RootElement.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetInt64() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadManifestString(string manifestPath, string propertyName)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return doc.RootElement.TryGetProperty(propertyName, out var el) ? el.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> ComputeFileRegionSha256Async(string path, long offset, long bytesToHash, CancellationToken ct)
    {
        const int bufferSize = 1024 * 1024;
        var buffer = new byte[bufferSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize, FileOptions.SequentialScan);
        if (offset > 0)
            stream.Position = offset;

        long remaining = bytesToHash;
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct);
            if (read == 0)
                throw new EndOfStreamException(LocalizeStatic("Restore.Ui.Error.UnexpectedTargetEnd"));
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task CopyFileWithProgressAsync(string sourcePath, string destPath, long fileSize, CancellationToken ct)
    {
        const int bufferSize = 1024 * 1024;
        var buffer = new byte[bufferSize];
        long bytesCopied = 0;

        using var sourceStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);
        using var destStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, FileOptions.SequentialScan);

        while (bytesCopied < fileSize)
        {
            ct.ThrowIfCancellationRequested();

            int bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, bufferSize), ct);
            if (bytesRead == 0) break;

            await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
            bytesCopied += bytesRead;

            CurrentFileProgress = fileSize > 0 ? (double)bytesCopied / fileSize * 100 : 0;
        }

        await destStream.FlushAsync(ct);
    }

    private void UpdateSpeedAndEta()
    {
        var elapsed = DateTime.UtcNow - _restoreStartTime;
        ElapsedTime = $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";

        if (elapsed.TotalSeconds > 1 && _totalBytesRestored > 0)
        {
            var speedBps = _totalBytesRestored / elapsed.TotalSeconds;
            CurrentSpeed = FormatBytesLong((long)speedBps) + "/s";

            if (_totalBytesToRestore > 0 && speedBps > 0)
            {
                var remainingBytes = _totalBytesToRestore - _totalBytesRestored;
                var remainingSeconds = remainingBytes / speedBps;
                var remaining = TimeSpan.FromSeconds(remainingSeconds);
                EstimatedRemaining = remaining.TotalHours >= 1
                    ? $"{(int)remaining.TotalHours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}"
                    : $"{remaining.Minutes:D2}:{remaining.Seconds:D2}";
            }
        }
    }

    private void CancelRestore()
    {
        _restoreCancellation?.Cancel();
        StatusMessage = L.Get("Restore.Cancelling");
    }

    private void GoBack()
    {
        if (Phase == RestorePhase.Running || Phase == RestorePhase.Verifying)
        {
            _ = _dialogService.ShowErrorAsync(L.Get("Common.RestoreRunning"), L.Get("Common.CannotLeaveDuringRestore"));
            return;
        }
        _navigationService.NavigateTo<BackupViewModel>();
    }

    private static string FormatBytesLong(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024 * 1024):F1} TB";
        if (bytes >= 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F1} GB";
        if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes} B";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _restoreCancellation?.Cancel();
        _restoreCancellation?.Dispose();

        GC.SuppressFinalize(this);
    }
}


