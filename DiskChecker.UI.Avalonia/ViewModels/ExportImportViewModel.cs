using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services.Interfaces;

namespace DiskChecker.UI.Avalonia.ViewModels;

/// <summary>
/// Fáze export/import procesu.
/// </summary>
public enum ExportImportPhase
{
    Idle,
    Exporting,
    Importing,
    Completed,
    Failed
}

/// <summary>
/// ViewModel pro modul exportu a importu databázových dat.
/// </summary>
public partial class ExportImportViewModel : ViewModelBase, INavigableViewModel, INavigationActivity, IDisposable
{
    private readonly IDataExportImportService _exportImportService;
    private readonly IDiskCardRepository _repository;
    private readonly IDialogService _dialogService;
    private readonly INavigationService _navigationService;
    private readonly IBackupService _backupService;
    private readonly ISettingsService _settingsService;

    private CancellationTokenSource? _operationCts;
    private bool _disposed;

    [ObservableProperty] private ExportImportPhase _phase = ExportImportPhase.Idle;

    public bool IsNavigationBlocked => _operationCts != null ||
        Phase is ExportImportPhase.Exporting or ExportImportPhase.Importing;

    partial void OnPhaseChanged(ExportImportPhase value) => NotifyOperationState();

    private void NotifyOperationState()
    {
        OnPropertyChanged(nameof(IsNavigationBlocked));
        ExportCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        CreateLocalBackupCommand.NotifyCanExecuteChanged();
        RestoreLocalBackupCommand.NotifyCanExecuteChanged();
    }
    [ObservableProperty] private string _statusMessage = string.Empty;

    // Export
    [ObservableProperty] private ExportScope _exportScope = ExportScope.All;
    [ObservableProperty] private bool _isExportAll = true;
    [ObservableProperty] private bool _isExportMeasurements;
    [ObservableProperty] private bool _isExportSelected;
    [ObservableProperty] private string _exportFilePath = string.Empty;
    [ObservableProperty] private double _exportProgress;
    [ObservableProperty] private string _exportLogText = string.Empty;

    // Import
    [ObservableProperty] private ImportMode _importMode = ImportMode.Add;
    [ObservableProperty] private bool _isImportAdd = true;
    [ObservableProperty] private bool _isImportReplace;
    [ObservableProperty] private string _importFilePath = string.Empty;
    [ObservableProperty] private double _importProgress;
    [ObservableProperty] private string _importLogText = string.Empty;
    [ObservableProperty] private string _importPreviewText = string.Empty;

    // Lokální záloha
    [ObservableProperty] private string _backupPath = string.Empty;
    [ObservableProperty] private string _backupLogText = string.Empty;
    [ObservableProperty] private bool _isLoadingBackups;
    [ObservableProperty] private IBackupService.BackupInfo? _selectedLocalBackup;
    public ObservableCollection<IBackupService.BackupInfo> AvailableLocalBackups { get; } = new();

    // Výsledek
    [ObservableProperty] private string _resultText = string.Empty;
    [ObservableProperty] private bool _isResultSuccess;

    public ObservableCollection<SelectableDiskCard> AvailableDisks { get; } = new();
    public ObservableCollection<SelectableDiskCard> SelectedDisks => new(AvailableDisks.Where(d => d.IsSelected));

    private readonly List<string> _log = new();

    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand ImportCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public IRelayCommand GoBackCommand { get; }
    public IAsyncRelayCommand BrowseExportPathCommand { get; }
    public IAsyncRelayCommand BrowseImportPathCommand { get; }
    public IAsyncRelayCommand PreviewImportCommand { get; }
    public IAsyncRelayCommand LoadDisksCommand { get; }
    public IAsyncRelayCommand CreateLocalBackupCommand { get; }
    public IAsyncRelayCommand RestoreLocalBackupCommand { get; }
    public IAsyncRelayCommand RefreshLocalBackupsCommand { get; }
    public IAsyncRelayCommand BrowseBackupPathCommand { get; }

    public ExportImportViewModel(
        IDataExportImportService exportImportService,
        IDiskCardRepository repository,
        IDialogService dialogService,
        INavigationService navigationService,
        IBackupService backupService,
        ISettingsService settingsService)
    {
        _exportImportService = exportImportService;
        _repository = repository;
        _dialogService = dialogService;
        _navigationService = navigationService;
        _backupService = backupService;
        _settingsService = settingsService;

        StatusMessage = L.Get("ExportImport.Ui.StatusReady");

        ExportCommand = new AsyncRelayCommand(ExecuteExportAsync, () => !IsNavigationBlocked);
        ImportCommand = new AsyncRelayCommand(ExecuteImportAsync, () => !IsNavigationBlocked);
        CancelCommand = new RelayCommand(CancelOperation);
        GoBackCommand = new RelayCommand(GoBack);
        BrowseExportPathCommand = new AsyncRelayCommand(BrowseExportPathAsync);
        BrowseImportPathCommand = new AsyncRelayCommand(BrowseImportPathAsync);
        PreviewImportCommand = new AsyncRelayCommand(PreviewImportAsync);
        LoadDisksCommand = new AsyncRelayCommand(LoadDisksAsync);
        CreateLocalBackupCommand = new AsyncRelayCommand(CreateLocalBackupAsync, () => !IsNavigationBlocked);
        RestoreLocalBackupCommand = new AsyncRelayCommand(RestoreLocalBackupAsync, () => !IsNavigationBlocked && SelectedLocalBackup != null);
        RefreshLocalBackupsCommand = new AsyncRelayCommand(RefreshLocalBackupsAsync);
        BrowseBackupPathCommand = new AsyncRelayCommand(BrowseBackupPathAsync);
    }

    public void OnNavigatedTo()
    {
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        await LoadDisksAsync();
        StatusMessage = L.Get("ExportImport.Ui.StatusReadyCount", AvailableDisks.Count);
    }

    private async Task LoadDisksAsync()
    {
        try
        {
            var disks = await _repository.GetAllAsync();
            AvailableDisks.Clear();
            foreach (var disk in disks.OrderBy(d => d.ModelName))
                AvailableDisks.Add(new SelectableDiskCard(disk));
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync(L.Get("ExportImport.Ui.ErrorTitle"), L.Get("ExportImport.Ui.LoadDisksFailed", ex.Message));
        }
    }

    partial void OnIsExportAllChanged(bool value)
    {
        if (value) ExportScope = ExportScope.All;
    }

    partial void OnIsExportMeasurementsChanged(bool value)
    {
        if (value) ExportScope = ExportScope.MeasurementsAndDisks;
    }

    partial void OnIsExportSelectedChanged(bool value)
    {
        if (value) ExportScope = ExportScope.SelectedDisks;
    }

    partial void OnIsImportAddChanged(bool value)
    {
        if (value) ImportMode = ImportMode.Add;
    }

    partial void OnIsImportReplaceChanged(bool value)
    {
        if (value) ImportMode = ImportMode.Replace;
    }

    partial void OnSelectedLocalBackupChanged(IBackupService.BackupInfo? value)
    {
        RestoreLocalBackupCommand.NotifyCanExecuteChanged();
    }

    private async Task BrowseExportPathAsync()
    {
        try
        {
            var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow
                : null;

            if (topLevel == null) return;

            var preferredDirectory = await _settingsService.GetDefaultExportPathAsync();
            // Settings page's export folder must actually affect the file picker.
            // If it no longer exists, safely fall back to the app's export folder.
            var defaultDir = !string.IsNullOrWhiteSpace(preferredDirectory) &&
                             System.IO.Directory.Exists(preferredDirectory)
                ? preferredDirectory
                : _exportImportService.GetDefaultExportDirectory();
            var defaultFile = $"DiskChecker_Export_{DateTime.Now:yyyyMMdd_HHmmss}.json";

            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.Get("ExportImport.Ui.SaveExportDialogTitle"),
                SuggestedFileName = defaultFile,
                DefaultExtension = ".json",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType(L.Get("ExportImport.Ui.JsonFileType")) { Patterns = new[] { "*.json" } }
                },
                SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(defaultDir)
            });

            if (file != null)
            {
                ExportFilePath = file.Path.IsFile ? file.Path.LocalPath
                    : throw new InvalidOperationException("Only local files are supported.");
            }
        }
        catch (Exception ex)
        {
            _log.Add(L.Get("ExportImport.Ui.LogExportPathError", ex.Message));
        }
    }

    private async Task BrowseImportPathAsync()
    {
        try
        {
            var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow
                : null;

            if (topLevel == null) return;

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.Get("ExportImport.Ui.SelectImportFileDialogTitle"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(L.Get("ExportImport.Ui.JsonFileType")) { Patterns = new[] { "*.json" } }
                }
            });

            if (files.Count > 0)
            {
                ImportFilePath = files[0].Path.IsFile ? files[0].Path.LocalPath
                    : throw new InvalidOperationException("Only local files are supported.");
                await PreviewImportAsync();
            }
        }
        catch (Exception ex)
        {
            _log.Add(L.Get("ExportImport.Ui.LogImportFileError", ex.Message));
        }
    }

    private async Task PreviewImportAsync()
    {
        if (string.IsNullOrEmpty(ImportFilePath) || !File.Exists(ImportFilePath))
        {
            ImportPreviewText = L.Get("ExportImport.Ui.FileNotFoundPreview");
            return;
        }

        try
        {
            var meta = await _exportImportService.PeekMetadataAsync(ImportFilePath);
            if (meta == null)
            {
                ImportPreviewText = L.Get("ExportImport.Ui.InvalidExportFile");
                return;
            }

            ImportPreviewText = L.Get(
                "ExportImport.Ui.PreviewFormat",
                meta.Version,
                meta.ExportedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                meta.DiskCount,
                meta.TestSessionCount,
                meta.CertificateCount,
                FormatBytes(meta.TotalSizeBytes),
                meta.Scope);
        }
        catch (Exception ex)
        {
            ImportPreviewText = L.Get("ExportImport.Ui.PreviewReadError", ex.Message);
        }
    }

    private async Task ExecuteExportAsync()
    {
        if (IsNavigationBlocked) return;

        if (string.IsNullOrEmpty(ExportFilePath))
        {
            await _dialogService.ShowErrorAsync(L.Get("ExportImport.Ui.ErrorTitle"), L.Get("ExportImport.Ui.SelectExportFileFirst"));
            return;
        }

        if (ExportScope == ExportScope.SelectedDisks && SelectedDisks.Count == 0)
        {
            await _dialogService.ShowErrorAsync(L.Get("ExportImport.Ui.ErrorTitle"), L.Get("ExportImport.Ui.SelectAtLeastOneDisk"));
            return;
        }

        var scopeText = ExportScope switch
        {
            ExportScope.All => L.Get("ExportImport.Ui.ScopeAll"),
            ExportScope.MeasurementsAndDisks => L.Get("ExportImport.Ui.ScopeMeasurementsAndDisks"),
            ExportScope.SelectedDisks => L.Get("ExportImport.Ui.ScopeSelectedDisks", SelectedDisks.Count),
            _ => "?"
        };
        var confirmed = await _dialogService.ShowConfirmationAsync(
            L.Get("ExportImport.Ui.ExportConfirmTitle"),
            L.Get("ExportImport.Ui.ExportConfirmMessage", ExportFilePath, scopeText));

        if (!confirmed) return;

        _operationCts = new CancellationTokenSource();
        Phase = ExportImportPhase.Exporting;
        StatusMessage = L.Get("ExportImport.Ui.StatusExporting");
        ExportProgress = 0;
        _log.Clear();
        _log.Add(L.Get("ExportImport.Ui.LogExportStarting", DateTime.Now.ToString("HH:mm:ss")));

        try
        {
            var selectedIds = ExportScope == ExportScope.SelectedDisks
                ? SelectedDisks.Select(d => d.Id).ToList()
                : null;

            var result = await Task.Run(() =>
                _exportImportService.ExportAsync(ExportFilePath, ExportScope, selectedIds, _operationCts.Token));

            ExportProgress = 100;
            _log.Add(L.Get("ExportImport.Ui.LogExportCompleted", DateTime.Now.ToString("HH:mm:ss"), result));
            _log.Add(L.Get("ExportImport.Ui.LogFileSize", DateTime.Now.ToString("HH:mm:ss"), FormatBytes(new FileInfo(result).Length)));

            Phase = ExportImportPhase.Completed;
            StatusMessage = L.Get("ExportImport.Ui.StatusExportCompleted");
            ResultText = L.Get("ExportImport.Ui.ExportResult", result, FormatBytes(new FileInfo(result).Length));
            IsResultSuccess = true;
        }
        catch (OperationCanceledException)
        {
            Phase = ExportImportPhase.Idle;
            StatusMessage = L.Get("ExportImport.Ui.StatusExportCancelled");
            _log.Add(L.Get("ExportImport.Ui.LogExportCancelled", DateTime.Now.ToString("HH:mm:ss")));
        }
        catch (Exception ex)
        {
            Phase = ExportImportPhase.Failed;
            StatusMessage = L.Get("ExportImport.Ui.StatusExportFailed", ex.Message);
            _log.Add(L.Get("ExportImport.Ui.LogError", DateTime.Now.ToString("HH:mm:ss"), ex.Message));
            ResultText = L.Get("ExportImport.Ui.ExportFailedResult", ex.Message);
            IsResultSuccess = false;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            NotifyOperationState();
            ExportLogText = string.Join("\n", _log);
        }
    }

    private async Task ExecuteImportAsync()
    {
        if (IsNavigationBlocked) return;

        if (string.IsNullOrEmpty(ImportFilePath) || !File.Exists(ImportFilePath))
        {
            await _dialogService.ShowErrorAsync(L.Get("ExportImport.Ui.ErrorTitle"), L.Get("ExportImport.Ui.SelectValidImportFile"));
            return;
        }

        var modeText = ImportMode == ImportMode.Replace
            ? L.Get("ExportImport.Ui.ImportModeReplaceText")
            : L.Get("ExportImport.Ui.ImportModeAddText");
        var confirmed = await _dialogService.ShowConfirmationAsync(
            L.Get("ExportImport.Ui.ImportConfirmTitle"),
            L.Get("ExportImport.Ui.ImportConfirmMessage", ImportFilePath, modeText));

        if (!confirmed) return;

        _operationCts = new CancellationTokenSource();
        Phase = ExportImportPhase.Importing;
        StatusMessage = L.Get("ExportImport.Ui.StatusImporting");
        ImportProgress = 0;
        _log.Clear();
        _log.Add(L.Get("ExportImport.Ui.LogImportStarting", DateTime.Now.ToString("HH:mm:ss")));
        _log.Add(L.Get("ExportImport.Ui.LogImportMode", DateTime.Now.ToString("HH:mm:ss"), modeText));

        try
        {
            var result = await Task.Run(() =>
                _exportImportService.ImportAsync(ImportFilePath, ImportMode, _operationCts.Token));

            ImportProgress = 100;

            if (result.Success)
            {
                _log.Add(L.Get("ExportImport.Ui.LogImportCompleted", DateTime.Now.ToString("HH:mm:ss")));
                _log.Add(L.Get("ExportImport.Ui.LogDisksImported", result.DisksImported));
                _log.Add(L.Get("ExportImport.Ui.LogDisksSkipped", result.DisksSkipped));
                _log.Add(L.Get("ExportImport.Ui.LogTestSessionsImported", result.TestSessionsImported));
                _log.Add(L.Get("ExportImport.Ui.LogTestSessionsSkipped", result.TestSessionsSkipped));
                _log.Add(L.Get("ExportImport.Ui.LogCertificatesImported", result.CertificatesImported));
                _log.Add(L.Get("ExportImport.Ui.LogCertificatesSkipped", result.CertificatesSkipped));

                if (result.Warnings.Count > 0)
                {
                    _log.Add(L.Get("ExportImport.Ui.LogWarningsHeader"));
                    foreach (var w in result.Warnings)
                        _log.Add(L.Get("ExportImport.Ui.LogWarningEntry", w));
                }

                Phase = ExportImportPhase.Completed;
                StatusMessage = L.Get("ExportImport.Ui.StatusImportCompleted");
                ResultText = L.Get(
                    "ExportImport.Ui.ImportResult",
                    result.DisksImported,
                    result.DisksSkipped,
                    result.TestSessionsImported,
                    result.TestSessionsSkipped,
                    result.CertificatesImported,
                    result.CertificatesSkipped);
                IsResultSuccess = true;

                // Znovu načíst seznam disků
                await LoadDisksAsync();
            }
            else
            {
                _log.Add(L.Get("ExportImport.Ui.LogImportFailed", DateTime.Now.ToString("HH:mm:ss"), result.ErrorMessage ?? string.Empty));
                Phase = ExportImportPhase.Failed;
                StatusMessage = L.Get("ExportImport.Ui.StatusImportFailed");
                ResultText = L.Get("ExportImport.Ui.ImportFailedResult", result.ErrorMessage ?? string.Empty);
                IsResultSuccess = false;
            }
        }
        catch (OperationCanceledException)
        {
            Phase = ExportImportPhase.Idle;
            StatusMessage = L.Get("ExportImport.Ui.StatusImportCancelled");
            _log.Add(L.Get("ExportImport.Ui.LogImportCancelled", DateTime.Now.ToString("HH:mm:ss")));
        }
        catch (Exception ex)
        {
            Phase = ExportImportPhase.Failed;
            StatusMessage = L.Get("ExportImport.Ui.StatusImportFailedWithError", ex.Message);
            _log.Add(L.Get("ExportImport.Ui.LogError", DateTime.Now.ToString("HH:mm:ss"), ex.Message));
            ResultText = L.Get("ExportImport.Ui.ImportFailedResult", ex.Message);
            IsResultSuccess = false;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            NotifyOperationState();
            ImportLogText = string.Join("\n", _log);
        }
    }

    private void CancelOperation()
    {
        _operationCts?.Cancel();
        StatusMessage = L.Get("ExportImport.Ui.StatusCancelling");
    }

    private void GoBack()
    {
        if (IsNavigationBlocked)
        {
            _ = _dialogService.ShowErrorAsync(L.Get("ExportImport.Ui.OperationRunning"), L.Get("ExportImport.Ui.CannotLeaveDuringOperation"));
            return;
        }
        _navigationService.NavigateTo<SettingsViewModel>();
    }

    private async Task BrowseBackupPathAsync()
    {
        try
        {
            var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow
                : null;

            if (topLevel == null) return;

            var dir = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = L.Get("ExportImport.Ui.SelectBackupFolderDialogTitle"),
                AllowMultiple = false
            });

            if (dir.Count > 0)
            {
                BackupPath = dir[0].Path.IsFile ? dir[0].Path.LocalPath
                    : throw new InvalidOperationException("Only local folders are supported.");
            }
        }
        catch (Exception ex)
        {
            _log.Add(L.Get("ExportImport.Ui.LogBackupPathError", ex.Message));
        }
    }

    private async Task CreateLocalBackupAsync()
    {
        if (IsNavigationBlocked) return;

        var destPath = string.IsNullOrEmpty(BackupPath)
            ? string.Empty
            : BackupPath;

        var destinationText = string.IsNullOrEmpty(destPath)
            ? L.Get("ExportImport.Ui.BackupDefaultDirectory")
            : L.Get("ExportImport.Ui.BackupDestination", destPath);
        var confirmed = await _dialogService.ShowConfirmationAsync(
            L.Get("ExportImport.Ui.BackupConfirmTitle"),
            L.Get("ExportImport.Ui.BackupConfirmMessage", destinationText));

        if (!confirmed) return;

        _operationCts = new CancellationTokenSource();
        Phase = ExportImportPhase.Exporting;
        StatusMessage = L.Get("ExportImport.Ui.StatusCreatingBackup");
        _log.Clear();
        _log.Add(L.Get("ExportImport.Ui.LogCreatingBackup", DateTime.Now.ToString("HH:mm:ss")));

        try
        {
            var result = await Task.Run(() => _backupService.CreateBackupAsync(destPath), _operationCts.Token);

            _log.Add(L.Get("ExportImport.Ui.LogBackupCreated", DateTime.Now.ToString("HH:mm:ss"), result));
            _log.Add(L.Get("ExportImport.Ui.LogBackupSize", DateTime.Now.ToString("HH:mm:ss"), FormatBytes(new FileInfo(result).Length)));

            Phase = ExportImportPhase.Completed;
            StatusMessage = L.Get("ExportImport.Ui.StatusBackupCreated");
            ResultText = L.Get("ExportImport.Ui.BackupCreatedResult", result, FormatBytes(new FileInfo(result).Length));
            IsResultSuccess = true;

            await RefreshLocalBackupsAsync();
        }
        catch (OperationCanceledException)
        {
            Phase = ExportImportPhase.Idle;
            StatusMessage = L.Get("ExportImport.Ui.StatusBackupCancelled");
        }
        catch (Exception ex)
        {
            Phase = ExportImportPhase.Failed;
            StatusMessage = L.Get("ExportImport.Ui.StatusBackupFailed", ex.Message);
            _log.Add(L.Get("ExportImport.Ui.LogError", DateTime.Now.ToString("HH:mm:ss"), ex.Message));
            ResultText = L.Get("ExportImport.Ui.BackupFailedResult", ex.Message);
            IsResultSuccess = false;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            NotifyOperationState();
            BackupLogText = string.Join("\n", _log);
        }
    }

    private async Task RestoreLocalBackupAsync()
    {
        if (IsNavigationBlocked || SelectedLocalBackup == null) return;

        var confirmed = await _dialogService.ShowConfirmationAsync(
            L.Get("ExportImport.Ui.RestoreConfirmTitle"),
            L.Get(
                "ExportImport.Ui.RestoreConfirmMessage",
                SelectedLocalBackup.FileName,
                SelectedLocalBackup.CreatedAt.ToString("dd.MM.yyyy HH:mm"),
                FormatBytes(SelectedLocalBackup.SizeBytes)));

        if (!confirmed) return;

        _operationCts = new CancellationTokenSource();
        Phase = ExportImportPhase.Importing;
        StatusMessage = L.Get("ExportImport.Ui.StatusRestoringBackup");
        _log.Clear();
        _log.Add(L.Get("ExportImport.Ui.LogRestoringBackup", DateTime.Now.ToString("HH:mm:ss"), SelectedLocalBackup.FilePath));

        try
        {
            await Task.Run(() => _backupService.RestoreBackupAsync(SelectedLocalBackup.FilePath), _operationCts.Token);

            _log.Add(L.Get("ExportImport.Ui.LogRestoreCompleted", DateTime.Now.ToString("HH:mm:ss")));

            Phase = ExportImportPhase.Completed;
            StatusMessage = L.Get("ExportImport.Ui.StatusRestoreCompleted");
            ResultText = L.Get("ExportImport.Ui.RestoreCompletedResult");
            IsResultSuccess = true;
        }
        catch (OperationCanceledException)
        {
            Phase = ExportImportPhase.Idle;
            StatusMessage = L.Get("ExportImport.Ui.StatusRestoreCancelled");
        }
        catch (Exception ex)
        {
            Phase = ExportImportPhase.Failed;
            StatusMessage = L.Get("ExportImport.Ui.StatusRestoreFailed", ex.Message);
            _log.Add(L.Get("ExportImport.Ui.LogError", DateTime.Now.ToString("HH:mm:ss"), ex.Message));
            ResultText = L.Get("ExportImport.Ui.RestoreFailedResult", ex.Message);
            IsResultSuccess = false;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            NotifyOperationState();
            BackupLogText = string.Join("\n", _log);
        }
    }

    private async Task RefreshLocalBackupsAsync()
    {
        try
        {
            IsLoadingBackups = true;
            var backups = await _backupService.GetAvailableBackupsAsync();
            AvailableLocalBackups.Clear();
            foreach (var b in backups)
                AvailableLocalBackups.Add(b);
        }
        catch (Exception ex)
        {
            _log.Add(L.Get("ExportImport.Ui.LogBackupListError", ex.Message));
        }
        finally
        {
            IsLoadingBackups = false;
        }
    }

    private static string FormatBytes(long bytes)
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
        _operationCts?.Cancel();
        _operationCts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
