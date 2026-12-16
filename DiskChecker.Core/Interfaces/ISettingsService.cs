using DiskChecker.Core.Models;

namespace DiskChecker.Core.Interfaces;

/// <summary>
/// Service for managing application settings.
/// </summary>
public interface ISettingsService
{
    Task<bool> GetAutoCheckForUpdatesAsync();
    Task SetAutoCheckForUpdatesAsync(bool value);
    Task<bool> GetRunAtStartupAsync();
    Task SetRunAtStartupAsync(bool value);
    Task<bool> GetMinimizeToTrayAsync();
    Task SetMinimizeToTrayAsync(bool value);
    Task<int> GetAutoSaveIntervalAsync();
    Task SetAutoSaveIntervalAsync(int value);
    Task<string> GetDefaultExportPathAsync();
    Task SetDefaultExportPathAsync(string path);
    Task<string> GetLanguageAsync();
    Task SetLanguageAsync(string language);
    /// <summary>Certificate language preference: follow, cs, or en.</summary>
    Task<string> GetReportLanguageAsync() => Task.FromResult("follow");
    /// <summary>Persist a certificate language independently of the UI language.</summary>
    Task SetReportLanguageAsync(string language) => Task.CompletedTask;
    /// <summary>Terminal theme preference: auto (environment), dark, light or contrast.</summary>
    Task<string> GetTuiThemeAsync() => Task.FromResult("auto");
    /// <summary>Persist the terminal theme preference.</summary>
    Task SetTuiThemeAsync(string theme) => Task.CompletedTask;
    Task<bool> GetEnableLoggingAsync();
    Task SetEnableLoggingAsync(bool value);
    Task<string> GetLogLevelAsync();
    Task SetLogLevelAsync(string level);
    Task ResetToDefaultsAsync();
    
    /// <summary>
    /// Gets the e-mail address used as recipient for automatic test reports.
    /// </summary>
    Task<string> GetReportRecipientEmailAsync();

    /// <summary>
    /// Sets the e-mail address used as recipient for automatic test reports.
    /// </summary>
    Task SetReportRecipientEmailAsync(string email);
    
    /// <summary>
    /// Gets whether automatic report e-mails should be sent only for long-running tests.
    /// </summary>
    Task<bool> GetEmailSendOnlyForLongRunningTestsAsync();

    /// <summary>
    /// Sets whether automatic report e-mails should be sent only for long-running tests.
    /// </summary>
    Task SetEmailSendOnlyForLongRunningTestsAsync(bool value);

    /// <summary>
    /// Gets whether automatic e-mail notifications include PDF certificate attachment.
    /// </summary>
    Task<bool> GetEmailIncludeCertificateAttachmentAsync();

    /// <summary>
    /// Sets whether automatic e-mail notifications include PDF certificate attachment.
    /// </summary>
    Task SetEmailIncludeCertificateAttachmentAsync(bool value);

    Task<ChartAppearanceSettings> GetChartAppearanceAsync() => Task.FromResult(ChartAppearanceSettings.Default);
    Task SetChartAppearanceAsync(ChartAppearanceSettings value) => Task.CompletedTask;

    // Theme settings
    /// <summary>
    /// Gets whether dark theme is enabled.
    /// </summary>
    Task<bool> GetIsDarkThemeAsync();
    
    /// <summary>
    /// Sets the dark theme preference.
    /// </summary>
    Task SetIsDarkThemeAsync(bool isDark);

    /// <summary>
    /// Gets number of retry attempts for USB communication recovery during destructive test I/O.
    /// </summary>
    Task<int> GetUsbRecoveryRetryCountAsync();

    /// <summary>
    /// Sets number of retry attempts for USB communication recovery during destructive test I/O.
    /// </summary>
    Task SetUsbRecoveryRetryCountAsync(int value);

    // SMART probe configuration (persisted)
    Task<int> GetSmartCacheTtlMinutesAsync();
    Task SetSmartCacheTtlMinutesAsync(int minutes);
    Task<int> GetSmartProbeTimeoutSecondsAsync();
    Task SetSmartProbeTimeoutSecondsAsync(int seconds);
    Task<int> GetSmartProbeParallelismAsync();
    Task SetSmartProbeParallelismAsync(int parallelism);
    // Persisted setter for SMART cache TTL
    Task SetSmartCacheTtlMinutesAsyncPersistent(int minutes);
    
    // Disk Lock Management
    /// <summary>
    /// Gets the list of locked disk paths (serial numbers or device paths).
    /// </summary>
    Task<List<string>> GetLockedDisksAsync();
    
    /// <summary>
    /// Sets the list of locked disk paths.
    /// </summary>
    Task SetLockedDisksAsync(List<string> lockedPaths);
    
    /// <summary>
    /// Checks if a disk is locked.
    /// </summary>
    Task<bool> IsDiskLockedAsync(string diskPath);
    
    /// <summary>
    /// Locks a disk (adds to locked list).
    /// </summary>
    Task LockDiskAsync(string diskPath);
    
    /// <summary>
    /// Unlocks a disk (removes from locked list).
    /// </summary>
    Task UnlockDiskAsync(string diskPath);
    
    // Certificate path settings
    /// <summary>
    /// Gets the custom certificate storage path, or null if default is used.
    /// </summary>
    Task<string?> GetCertificatePathAsync();
    
    /// <summary>
    /// Sets a custom certificate storage path. Pass null or empty to use default.
    /// </summary>
    Task SetCertificatePathAsync(string? path);

    // Database storage settings
    Task<DatabaseStorageSettings> GetDatabaseStorageSettingsAsync();
    Task SetDatabaseStorageSettingsAsync(DatabaseStorageSettings settings);

    Task<AnalysisWorkspaceMode> GetAnalysisWorkspaceModeAsync();
    Task SetAnalysisWorkspaceModeAsync(AnalysisWorkspaceMode mode);
}

