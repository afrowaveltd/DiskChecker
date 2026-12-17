using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Linq;

namespace DiskChecker.Application.Services;

/// <summary>
/// Service for managing application settings.
/// </summary>
public class SettingsService : ISettingsService
{
    private bool _autoCheckForUpdates = true;
    private bool _runAtStartup;
    private bool _minimizeToTray = true;
    private int _autoSaveInterval = 5;
    private string _defaultExportPath = GetDefaultDocumentsFolder();
    private string _language = "cs";
    private string _reportLanguage = "follow";
    private string _tuiTheme = "auto";
    private ChartAppearanceSettings _chartAppearance = ChartAppearanceSettings.Default;
    private bool _enableLogging = true;
    private string _logLevel = "Information";
    private List<string> _lockedDisks = new();
    private bool _isDarkTheme;
    private string _reportRecipientEmail = string.Empty;
    // SMART probe persisted settings
    private int _smartCacheTtlMinutes = 10;
    private int _smartProbeTimeoutSeconds = 4;
    private int _smartProbeParallelism; // 0 = auto
    private int _usbRecoveryRetryCount = 2;
    private bool _emailSendOnlyForLongRunningTests = true;
    private bool _emailIncludeCertificateAttachment = true;
    private string? _certificatePath;
    private DatabaseStorageSettings _databaseStorageSettings = DatabaseStorageSettings.Default;
    private bool _hasStoredDatabaseSettings;
    private AnalysisWorkspaceMode _analysisWorkspaceMode = AnalysisWorkspaceMode.Auto;
    private const string DatabaseSecretScope = "database.connection";
    private readonly ISecretProtector _secrets;
    private string? _storedDatabaseConnectionString;
    private string? _pendingSecretLoadError;
    private bool _pendingDatabaseSecretMigration;

    /// <summary>
    /// Non-persisted warning when the OS secret store could not protect a legacy DB
    /// connection string; never contains the secret itself.
    /// </summary>
    public string? SecretStorageWarning { get; private set; }
    
    private readonly string _settingsFilePath;
    private readonly string _lockedDisksFilePath;
    private readonly string _darkThemeFilePath;
    private readonly string _logDirectory;

    /// <summary>Actual settings file used by this instance, including user or test overrides.</summary>
    public string SettingsFilePath => _settingsFilePath;

    /// <summary>Directory where the file logger stores daily log files when enabled.</summary>
    public string LogDirectory => _logDirectory;

    /// <summary>Current persisted logging switch for the live file logger provider.</summary>
    public bool LoggingEnabled => _enableLogging;

    /// <summary>Current persisted log level name for the live file logger provider.</summary>
    public string LogLevelName => _logLevel;

    /// <summary>The database selected when this settings service started; later edits need a restart.</summary>
    public DatabaseStorageSettings StartupDatabaseStorageSettings { get; private set; } = DatabaseStorageSettings.Default;

    /// <summary>Other pre-existing SQLite files to review manually; never merged or deleted automatically.</summary>
    public IReadOnlyList<string> OtherDatabaseCandidates { get; private set; } = Array.Empty<string>();
    
    // Cached JsonSerializerOptions for performance
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    
    public SettingsService()
        : this(null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsService"/> class.
    /// </summary>
    /// <param name="settingsDirectoryPath">
    /// Optional settings directory override. This keeps tests and tools from reading or
    /// overwriting the user's real application settings.
    /// </param>
    public SettingsService(string? settingsDirectoryPath, ISecretProtector? secretProtector = null)
    {
        _secrets = secretProtector ?? new DiskChecker.Infrastructure.Security.SystemSecretProtector();
        var appFolder = string.IsNullOrWhiteSpace(settingsDirectoryPath)
            ? GetDefaultAppDataFolder()
            : settingsDirectoryPath;

        Directory.CreateDirectory(appFolder);
        
        _settingsFilePath = Path.Combine(appFolder, "settings.json");
        _lockedDisksFilePath = Path.Combine(appFolder, "locked_disks.json");
        _darkThemeFilePath = Path.Combine(appFolder, "dark_theme");
        _logDirectory = Path.Combine(appFolder, "logs");

        LoadSettingsFromFile();
        if (!string.IsNullOrEmpty(_pendingSecretLoadError))
        {
            // Fail closed: never silently fall back to a different/default database when the
            // stored protected connection string cannot be resolved.
            throw new InvalidOperationException(_pendingSecretLoadError);
        }
        if (_pendingDatabaseSecretMigration)
        {
            SaveSettingsToFile();
            _pendingDatabaseSecretMigration = false;
        }
        PinDatabaseLocation(appFolder, settingsDirectoryPath != null);
        StartupDatabaseStorageSettings = new DatabaseStorageSettings
        {
            Provider = _databaseStorageSettings.Provider,
            ConnectionString = _databaseStorageSettings.ConnectionString
        };
        LoadLockedDisksFromFile();
        LoadDarkThemeFromFile();
    }

    private static bool IsProtectedEnvelope(string? value) =>
        value != null && (value.StartsWith(
            DiskChecker.Infrastructure.Security.SystemSecretProtector.DpapiPrefix, StringComparison.Ordinal) ||
            value.StartsWith(DiskChecker.Infrastructure.Security.SystemSecretProtector.KeyringPrefix, StringComparison.Ordinal));

    internal static bool ConnectionStringContainsSecret(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0) continue;
            var key = part[..equals].Trim().ToLowerInvariant();
            var value = part[(equals + 1)..].Trim();
            if (value.Length > 0 && (key == "pwd" || key.Contains("password", StringComparison.Ordinal) ||
                                     key.Contains("passphrase", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveSudoUserHome()
    {
        var sudoUser = Environment.GetEnvironmentVariable("SUDO_USER");
        if (string.IsNullOrWhiteSpace(sudoUser) || sudoUser == "root")
        {
            return null;
        }

        string? passwd = null;
        try
        {
            if (File.Exists("/etc/passwd"))
            {
                passwd = File.ReadAllText("/etc/passwd");
            }
        }
        catch
        {
            passwd = null;
        }

        return SudoHomeResolver.Resolve(sudoUser, passwd);
    }

    private static string GetDefaultAppDataFolder()
    {
        try
        {
            var homeDir = ResolveSudoUserHome();
            if (!string.IsNullOrWhiteSpace(homeDir))
            {
                return Path.Combine(homeDir, ".config", "DiskChecker");
            }
        }
        catch
        {
            // Fall through to default
        }

        // Fall back defensively when the platform reports no application data folder:
        // Path.Combine("", "DiskChecker") would otherwise create a relative folder in the
        // process working directory (seen in stripped container environments).
        string applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(applicationData))
        {
            applicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(applicationData))
        {
            applicationData = Path.Combine(Path.GetTempPath(), "DiskChecker-Config");
        }

        return Path.Combine(applicationData, "DiskChecker");
    }

    /// <summary>
    /// Returns the real user's Documents folder even when running under sudo.
    /// On Linux, checks SUDO_USER to find the original user's $HOME/Documents.
    /// Falls back to Environment.SpecialFolder.MyDocuments.
    /// </summary>
    private static string GetDefaultDocumentsFolder()
    {
        try
        {
            var homeDir = ResolveSudoUserHome();
            if (!string.IsNullOrWhiteSpace(homeDir))
            {
                var documentsDir = Path.Combine(homeDir, "Dokumenty");
                if (Directory.Exists(documentsDir))
                    return documentsDir;

                documentsDir = Path.Combine(homeDir, "Documents");
                if (Directory.Exists(documentsDir))
                    return documentsDir;

                return homeDir;
            }
        }
        catch
        {
            // Fall through
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    public Task<bool> GetAutoCheckForUpdatesAsync() => Task.FromResult(_autoCheckForUpdates);
    public Task SetAutoCheckForUpdatesAsync(bool value) { _autoCheckForUpdates = value; SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<bool> GetRunAtStartupAsync() => Task.FromResult(_runAtStartup);
    public Task SetRunAtStartupAsync(bool value) { _runAtStartup = value; SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<bool> GetMinimizeToTrayAsync() => Task.FromResult(_minimizeToTray);
    public Task SetMinimizeToTrayAsync(bool value) { _minimizeToTray = value; SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<int> GetAutoSaveIntervalAsync() => Task.FromResult(_autoSaveInterval);
    public Task SetAutoSaveIntervalAsync(int value) { _autoSaveInterval = Math.Clamp(value, 0, 1440); SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<string> GetDefaultExportPathAsync() => Task.FromResult(_defaultExportPath);
    public Task SetDefaultExportPathAsync(string path) { _defaultExportPath = path; SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<string> GetLanguageAsync() => Task.FromResult(_language);
    public Task SetLanguageAsync(string language) { _language = language; SaveSettingsToFile(); return Task.CompletedTask; }

    public Task<string> GetReportLanguageAsync() => Task.FromResult(_reportLanguage);

    public Task SetReportLanguageAsync(string language)
    {
        _reportLanguage = NormalizeReportLanguage(language);
        SaveSettingsToFile();
        return Task.CompletedTask;
    }

    private static string NormalizeReportLanguage(string? language) =>
        language?.Trim().ToLowerInvariant() switch { "cs" => "cs", "en" => "en", _ => "follow" };

    public Task<string> GetTuiThemeAsync() => Task.FromResult(_tuiTheme);

    public Task SetTuiThemeAsync(string theme)
    {
        _tuiTheme = NormalizeTuiTheme(theme);
        SaveSettingsToFile();
        return Task.CompletedTask;
    }

    private static string NormalizeTuiTheme(string? theme) =>
        theme?.Trim().ToLowerInvariant() switch
        {
            "dark" => "dark",
            "light" or "svetly" or "světlý" => "light",
            "contrast" or "high-contrast" or "highcontrast" or "kontrast" => "contrast",
            _ => "auto"
        };
    
    public Task<bool> GetEnableLoggingAsync() => Task.FromResult(_enableLogging);
    public Task SetEnableLoggingAsync(bool value) { _enableLogging = value; SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<string> GetLogLevelAsync() => Task.FromResult(_logLevel);
    public Task SetLogLevelAsync(string level) { _logLevel = level; SaveSettingsToFile(); return Task.CompletedTask; }
    
    public Task<string> GetReportRecipientEmailAsync() => Task.FromResult(_reportRecipientEmail);
    public Task<bool> GetEmailIncludeCertificateAttachmentAsync() => Task.FromResult(_emailIncludeCertificateAttachment);
    public Task<bool> GetEmailSendOnlyForLongRunningTestsAsync() => Task.FromResult(_emailSendOnlyForLongRunningTests);
    public Task<int> GetUsbRecoveryRetryCountAsync() => Task.FromResult(_usbRecoveryRetryCount);

    public Task SetUsbRecoveryRetryCountAsync(int value)
    {
        _usbRecoveryRetryCount = Math.Clamp(value, 0, 10);
        SaveSettingsToFile();
        return Task.CompletedTask;
    }
 
     public Task SetEmailSendOnlyForLongRunningTestsAsync(bool value)
    {
        _emailSendOnlyForLongRunningTests = value;
        SaveSettingsToFile();
        return Task.CompletedTask;
    }

    public Task SetEmailIncludeCertificateAttachmentAsync(bool value)
    {
        _emailIncludeCertificateAttachment = value;
        SaveSettingsToFile();
        return Task.CompletedTask;
    }
    
    // Certificate path settings
    public Task<string?> GetCertificatePathAsync() => Task.FromResult(_certificatePath);
    
    public Task SetCertificatePathAsync(string? path)
    {
        _certificatePath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        SaveSettingsToFile();
        return Task.CompletedTask;
    }

    public Task<DatabaseStorageSettings> GetDatabaseStorageSettingsAsync() => Task.FromResult(new DatabaseStorageSettings
    {
        Provider = _databaseStorageSettings.Provider,
        ConnectionString = _databaseStorageSettings.ConnectionString
    });

    public Task SetDatabaseStorageSettingsAsync(DatabaseStorageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var connectionString = string.IsNullOrWhiteSpace(settings.ConnectionString)
            ? DatabaseStorageSettings.Default.ConnectionString
            : settings.ConnectionString;
        var normalizedConnectionString = settings.Provider == DatabaseProviderKind.Sqlite
            ? DatabaseProviderConfiguration.NormalizeSqliteConnectionString(connectionString!)
            : connectionString;

        string storedConnectionString;
        if (IsProtectedEnvelope(normalizedConnectionString))
        {
            // Runtime settings always hold plaintext; keep the validated envelope for disk storage.
            var protectedEnvelope = normalizedConnectionString!;
            var resolved = _secrets.Resolve(protectedEnvelope, DatabaseSecretScope);
            if (!resolved.Success || string.IsNullOrEmpty(resolved.Value))
            {
                throw new InvalidOperationException(resolved.ErrorMessage ??
                    "Chráněné připojení k databázi se nepodařilo dešifrovat; nastavení nebylo uloženo.");
            }
            normalizedConnectionString = resolved.Value;
            storedConnectionString = protectedEnvelope;
        }
        else if (ConnectionStringContainsSecret(normalizedConnectionString))
        {
            var protectedConnection = _secrets.Protect(normalizedConnectionString, DatabaseSecretScope);
            if (!protectedConnection.Success || string.IsNullOrEmpty(protectedConnection.ProtectedValue))
            {
                throw new InvalidOperationException(
                    protectedConnection.ErrorMessage ??
                    "Připojovací řetězec obsahuje tajemství a systémové úložiště není dostupné; nastavení nebylo uloženo.");
            }
            storedConnectionString = protectedConnection.ProtectedValue;
        }
        else
        {
            storedConnectionString = normalizedConnectionString!;
        }

        var previousStored = _storedDatabaseConnectionString;
        _databaseStorageSettings = new DatabaseStorageSettings
        {
            Provider = settings.Provider,
            ConnectionString = normalizedConnectionString
        };
        _storedDatabaseConnectionString = storedConnectionString;
        _hasStoredDatabaseSettings = true;
        try
        {
            SaveDatabaseLocationOrThrow();
        }
        catch
        {
            _storedDatabaseConnectionString = previousStored;
            throw;
        }
        SecretStorageWarning = null;
        return Task.CompletedTask;
    }

    public Task<AnalysisWorkspaceMode> GetAnalysisWorkspaceModeAsync() => Task.FromResult(_analysisWorkspaceMode);

    public Task SetAnalysisWorkspaceModeAsync(AnalysisWorkspaceMode mode)
    {
        _analysisWorkspaceMode = mode;
        SaveSettingsToFile();
        return Task.CompletedTask;
    }
 
     public Task SetReportRecipientEmailAsync(string email)
    {
        _reportRecipientEmail = email?.Trim() ?? string.Empty;
        SaveSettingsToFile();
        return Task.CompletedTask;
    }
    
    public Task ResetToDefaultsAsync()
    {
        _autoCheckForUpdates = true;
        _runAtStartup = false;
        _minimizeToTray = true;
        _autoSaveInterval = 5;
        _defaultExportPath = GetDefaultDocumentsFolder();
        _language = "cs";
        _reportLanguage = "follow";
        _tuiTheme = "auto";
        _chartAppearance = ChartAppearanceSettings.Default;
        _enableLogging = true;
        _logLevel = "Information";
        // Safety locks must NOT be cleared by resetting cosmetic/general
        // preferences. Unlocking a drive requires an explicit disk action.
        _smartCacheTtlMinutes = 10;
        _smartProbeTimeoutSeconds = 4;
        _smartProbeParallelism = 0;
        _usbRecoveryRetryCount = 2;
        _reportRecipientEmail = string.Empty;
        _emailSendOnlyForLongRunningTests = true;
        _emailIncludeCertificateAttachment = true;
        _certificatePath = null;
        // Preserve locked_disks.json and the in-memory lock list.
        SaveSettingsToFile();
        return Task.CompletedTask;
    }
    
    public Task<ChartAppearanceSettings> GetChartAppearanceAsync() => Task.FromResult(_chartAppearance);

    public Task SetChartAppearanceAsync(ChartAppearanceSettings value)
    {
        if (value?.IsValid != true) throw new ArgumentException("Invalid chart appearance.", nameof(value));
        var previous = _chartAppearance;
        _chartAppearance = value;
        try { SaveSettingsToFile(); }
        catch { _chartAppearance = previous; throw; }
        return Task.CompletedTask;
    }

    // Theme settings
    public Task<bool> GetIsDarkThemeAsync() => Task.FromResult(_isDarkTheme);
    
    public Task SetIsDarkThemeAsync(bool isDark)
    {
        _isDarkTheme = isDark;
        SaveDarkThemeToFile();
        return Task.CompletedTask;
    }
    
    private void LoadDarkThemeFromFile()
    {
        try
        {
            _isDarkTheme = File.Exists(_darkThemeFilePath);
        }
        catch
        {
            _isDarkTheme = false;
        }
    }
    
    private void SaveDarkThemeToFile()
    {
        try
        {
            if (_isDarkTheme)
            {
                // Create empty file to indicate dark theme
                File.WriteAllText(_darkThemeFilePath, string.Empty);
            }
            else
            {
                // Delete file to indicate light theme
                if (File.Exists(_darkThemeFilePath))
                {
                    File.Delete(_darkThemeFilePath);
                }
            }
        }
        catch
        {
            // Ignore file errors
        }
    }
    
    // Disk Lock Management
    public Task<List<string>> GetLockedDisksAsync() => Task.FromResult(_lockedDisks);
    
    public Task SetLockedDisksAsync(List<string> lockedPaths)
    {
        _lockedDisks = lockedPaths ?? new List<string>();
        SaveLockedDisksToFile();
        return Task.CompletedTask;
    }

    // SMART settings persisted
    public Task<int> GetSmartCacheTtlMinutesAsync() => Task.FromResult(_smartCacheTtlMinutes);
    public Task SetSmartCacheTtlMinutesAsync(int minutes) { _smartCacheTtlMinutes = Math.Max(1, minutes); SaveSettingsToFile(); return Task.CompletedTask; }
    public Task<int> GetSmartProbeTimeoutSecondsAsync() => Task.FromResult(_smartProbeTimeoutSeconds);
    public Task SetSmartProbeTimeoutSecondsAsync(int seconds) { _smartProbeTimeoutSeconds = Math.Max(1, seconds); SaveSettingsToFile(); return Task.CompletedTask; }
    public Task<int> GetSmartProbeParallelismAsync() => Task.FromResult(_smartProbeParallelism);
    public Task SetSmartProbeParallelismAsync(int parallelism) { _smartProbeParallelism = Math.Max(0, parallelism); SaveSettingsToFile(); return Task.CompletedTask; }

    /// <summary>
    /// Freeze the database path at first launch so a different working directory
    /// cannot silently create an unrelated SQLite database on a later launch.
    /// Existing CWD databases win for legacy compatibility; no files are moved,
    /// combined or deleted. Explicitly configured database settings always win.
    /// </summary>
    private void PinDatabaseLocation(string appFolder, bool isIsolatedSettingsDirectory)
    {
        if (_databaseStorageSettings.Provider != DatabaseProviderKind.Sqlite)
            return;

        var inWorkingDirectory = Path.GetFullPath("DiskChecker.db");
        var besideExecutable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "DiskChecker.db"));
        var inAppData = Path.GetFullPath(Path.Combine(appFolder, "DiskChecker.db"));

        if (!_hasStoredDatabaseSettings)
        {
            // Test-specific settings folders must never accidentally attach a real
            // user DB from the working directory or executable directory.
            var selectedPath = isIsolatedSettingsDirectory ? inAppData
                : File.Exists(inWorkingDirectory) ? inWorkingDirectory
                : File.Exists(besideExecutable) ? besideExecutable : inAppData;
            _databaseStorageSettings.ConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = selectedPath
            }.ToString();
        }
        else
        {
            _databaseStorageSettings.ConnectionString = DatabaseProviderConfiguration.NormalizeSqliteConnectionString(
                _databaseStorageSettings.ConnectionString ?? DatabaseStorageSettings.Default.ConnectionString!);
        }

        var currentSource = new SqliteConnectionStringBuilder(_databaseStorageSettings.ConnectionString).DataSource;
        if (!isIsolatedSettingsDirectory)
        {
            var localAppData = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DiskChecker", "DiskChecker.db"));
            OtherDatabaseCandidates = new[] { inWorkingDirectory, besideExecutable, inAppData, localAppData }
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .Where(path => File.Exists(path) &&
                    !string.Equals(path, currentSource, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                .ToArray();
        }

        // Persist the chosen location before database creation; on failure a
        // subsequent process would otherwise be free to choose a different path.
        SaveDatabaseLocationOrThrow();
    }

    private void SaveDatabaseLocationOrThrow()
    {
        SaveSettingsToFile();
        if (!File.Exists(_settingsFilePath))
            throw new IOException($"Nelze uložit umístění databáze do {_settingsFilePath}.");
        using var doc = JsonDocument.Parse(File.ReadAllText(_settingsFilePath));
        if (!doc.RootElement.TryGetProperty("DatabaseConnectionString", out var stored) ||
            !string.Equals(stored.GetString(), _storedDatabaseConnectionString ?? _databaseStorageSettings.ConnectionString, StringComparison.Ordinal))
            throw new IOException($"Nepodařilo se bezpečně uložit vybranou databázi do {_settingsFilePath}.");
    }

    private void LoadSettingsFromFile()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var json = File.ReadAllText(_settingsFilePath);
                var doc = JsonSerializer.Deserialize<Dictionary<string, object>>(json);
                if (doc != null)
                {
                    // Restore all values exposed by the Settings UI, not only SMART
                    // and database settings. Prior setters changed these in memory only.
                    if (doc.TryGetValue("AutoCheckForUpdates", out var updates) && bool.TryParse(updates?.ToString(), out var update))
                        _autoCheckForUpdates = update;
                    if (doc.TryGetValue("RunAtStartup", out var startup) && bool.TryParse(startup?.ToString(), out var runStartup))
                        _runAtStartup = runStartup;
                    if (doc.TryGetValue("MinimizeToTray", out var tray) && bool.TryParse(tray?.ToString(), out var minimize))
                        _minimizeToTray = minimize;
                    if (doc.TryGetValue("AutoSaveInterval", out var interval) && int.TryParse(interval?.ToString(), out var autosave))
                        _autoSaveInterval = Math.Clamp(autosave, 0, 1440);
                    if (doc.TryGetValue("DefaultExportPath", out var exportPath))
                        _defaultExportPath = exportPath?.ToString() ?? string.Empty;
                    if (doc.TryGetValue("Language", out var language) && !string.IsNullOrWhiteSpace(language?.ToString()))
                        _language = language!.ToString()!;
                    if (doc.TryGetValue("ReportLanguage", out var reportLanguage))
                        _reportLanguage = NormalizeReportLanguage(reportLanguage?.ToString());
                    if (doc.TryGetValue("TuiTheme", out var tuiTheme))
                        _tuiTheme = NormalizeTuiTheme(tuiTheme?.ToString());
                    if (doc.TryGetValue("ChartAppearance", out var chartValue) && chartValue is JsonElement chartJson)
                    {
                        try { _chartAppearance = ChartAppearanceSettings.Normalize(chartJson.Deserialize<ChartAppearanceSettings>()); }
                        catch (JsonException) { _chartAppearance = ChartAppearanceSettings.Default; }
                    }
                    if (doc.TryGetValue("EnableLogging", out var logging) && bool.TryParse(logging?.ToString(), out var logs))
                        _enableLogging = logs;
                    if (doc.TryGetValue("LogLevel", out var logLevel) && !string.IsNullOrWhiteSpace(logLevel?.ToString()))
                        _logLevel = logLevel!.ToString()!;
                    if (doc.TryGetValue("SmartCacheTtlMinutes", out var ttlObj) && int.TryParse(ttlObj.ToString(), out var ttl))
                        _smartCacheTtlMinutes = Math.Max(1, ttl);
                    if (doc.TryGetValue("SmartProbeTimeoutSeconds", out var toObj) && int.TryParse(toObj.ToString(), out var to))
                        _smartProbeTimeoutSeconds = Math.Max(1, to);
                    if (doc.TryGetValue("SmartProbeParallelism", out var pObj) && int.TryParse(pObj.ToString(), out var p))
                        _smartProbeParallelism = Math.Max(0, p);
                    if (doc.TryGetValue("UsbRecoveryRetryCount", out var usbRetryObj) && int.TryParse(usbRetryObj?.ToString(), out var usbRetryCount))
                        _usbRecoveryRetryCount = Math.Clamp(usbRetryCount, 0, 10);
                    if (doc.TryGetValue("ReportRecipientEmail", out var recipientObj))
                        _reportRecipientEmail = recipientObj?.ToString()?.Trim() ?? string.Empty;
                    if (doc.TryGetValue("EmailSendOnlyForLongRunningTests", out var sendLongOnlyObj) && bool.TryParse(sendLongOnlyObj?.ToString(), out var sendLongOnly))
                        _emailSendOnlyForLongRunningTests = sendLongOnly;
                    if (doc.TryGetValue("EmailIncludeCertificateAttachment", out var includeAttachmentObj) && bool.TryParse(includeAttachmentObj?.ToString(), out var includeAttachment))
                        _emailIncludeCertificateAttachment = includeAttachment;
                    if (doc.TryGetValue("CertificatePath", out var certPathObj))
                        _certificatePath = string.IsNullOrWhiteSpace(certPathObj?.ToString()) ? null : certPathObj.ToString()!.Trim();
                    if (doc.TryGetValue("DatabaseProvider", out var dbProviderObj) &&
                        Enum.TryParse<DatabaseProviderKind>(dbProviderObj?.ToString(), true, out var dbProvider))
                    {
                        _databaseStorageSettings.Provider = dbProvider;
                        _hasStoredDatabaseSettings = true;
                    }
                    if (doc.TryGetValue("DatabaseConnectionString", out var dbConnectionObj) &&
                        !string.IsNullOrWhiteSpace(dbConnectionObj?.ToString()))
                    {
                        var rawConnection = dbConnectionObj!.ToString()!;
                        _hasStoredDatabaseSettings = true;
                        if (IsProtectedEnvelope(rawConnection))
                        {
                            var resolved = _secrets.Resolve(rawConnection, DatabaseSecretScope);
                            if (!resolved.Success || string.IsNullOrEmpty(resolved.Value))
                            {
                                _pendingSecretLoadError =
                                    "Chráněné připojení k databázi nelze dešifrovat: " +
                                    (resolved.ErrorMessage ?? "tajemství není dostupné") +
                                    " Aplikace nepřepne na jinou databázi; odemkněte systémovou klíčenku " +
                                    "nebo obnovte přístup k tajemství a spusťte aplikaci znovu.";
                                return;
                            }

                            _databaseStorageSettings.ConnectionString = resolved.Value;
                            _storedDatabaseConnectionString = rawConnection;
                        }
                        else
                        {
                            // Legacy plaintext connection string: migrate when the OS secret store is available.
                            _databaseStorageSettings.ConnectionString = rawConnection;
                            _storedDatabaseConnectionString = rawConnection;
                            if (ConnectionStringContainsSecret(rawConnection))
                            {
                                var migrated = _secrets.Protect(rawConnection, DatabaseSecretScope);
                                if (migrated.Success && !string.IsNullOrEmpty(migrated.ProtectedValue))
                                {
                                    _storedDatabaseConnectionString = migrated.ProtectedValue;
                                    _pendingDatabaseSecretMigration = true;
                                    SecretStorageWarning = null;
                                }
                                else
                                {
                                    SecretStorageWarning = migrated.ErrorMessage ??
                                        "Připojovací řetězec k databázi obsahuje tajemství a systémové úložiště není dostupné; " +
                                        "zůstal nechráněný. Nainstalujte/odemkněte systémovou klíčenku a uložte nastavení znovu.";
                                }
                            }
                        }
                    }
                    if (doc.TryGetValue("AnalysisWorkspaceMode", out var workspaceObj) &&
                        Enum.TryParse<AnalysisWorkspaceMode>(workspaceObj?.ToString(), true, out var workspace))
                        _analysisWorkspaceMode = workspace;
                }
            }
        }
        catch
        {
            // ignore and use defaults
        }
    }

    private void SaveSettingsToFile()
    {
        var dict = new Dictionary<string, object>
            {
                ["AutoCheckForUpdates"] = _autoCheckForUpdates,
                ["RunAtStartup"] = _runAtStartup,
                ["MinimizeToTray"] = _minimizeToTray,
                ["AutoSaveInterval"] = _autoSaveInterval,
                ["DefaultExportPath"] = _defaultExportPath,
                ["Language"] = _language,
                ["ReportLanguage"] = _reportLanguage,
                ["TuiTheme"] = _tuiTheme,
                ["ChartAppearance"] = _chartAppearance,
                ["EnableLogging"] = _enableLogging,
                ["LogLevel"] = _logLevel,
                ["SmartCacheTtlMinutes"] = _smartCacheTtlMinutes,
                ["SmartProbeTimeoutSeconds"] = _smartProbeTimeoutSeconds,
                ["SmartProbeParallelism"] = _smartProbeParallelism,
                ["UsbRecoveryRetryCount"] = _usbRecoveryRetryCount,
                ["ReportRecipientEmail"] = _reportRecipientEmail,
                ["EmailSendOnlyForLongRunningTests"] = _emailSendOnlyForLongRunningTests,
                ["EmailIncludeCertificateAttachment"] = _emailIncludeCertificateAttachment,
                ["CertificatePath"] = _certificatePath ?? string.Empty,
                ["DatabaseProvider"] = _databaseStorageSettings.Provider.ToString(),
                ["DatabaseConnectionString"] = _storedDatabaseConnectionString ?? _databaseStorageSettings.ConnectionString ?? string.Empty,
                ["AnalysisWorkspaceMode"] = _analysisWorkspaceMode.ToString()
            };
        var json = JsonSerializer.Serialize(dict, JsonOptions);
        // Write in the same directory, then replace in one move. Failure must
        // reach the caller: silent save failure is not a successful settings save.
        var tempPath = _settingsFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json);
            // JSON may contain database credentials. Replacing an existing
            // 0600 file with a new temporary file must not make it world-readable.
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
    
    public Task<bool> IsDiskLockedAsync(string diskPath)
    {
        if (string.IsNullOrEmpty(diskPath)) return Task.FromResult(false);
        return Task.FromResult(_lockedDisks.Any(p => DriveIdentityResolver.IsSameDiskIdentifier(p, diskPath)));
    }
    
    public Task LockDiskAsync(string diskPath)
    {
        if (string.IsNullOrEmpty(diskPath)) return Task.CompletedTask;
        var identifier = diskPath.Trim();
        if (identifier.Length == 0) return Task.CompletedTask;

        // Check if already locked by the same normalized identity.
        if (!_lockedDisks.Any(p => DriveIdentityResolver.IsSameDiskIdentifier(p, identifier)))
        {
            _lockedDisks.Add(identifier);
            SaveLockedDisksToFile();
        }
        return Task.CompletedTask;
    }
    
    public Task UnlockDiskAsync(string diskPath)
    {
        if (string.IsNullOrEmpty(diskPath)) return Task.CompletedTask;
        var identifier = diskPath.Trim();
        if (identifier.Length == 0) return Task.CompletedTask;

        _lockedDisks.RemoveAll(p => DriveIdentityResolver.IsSameDiskIdentifier(p, identifier));
        SaveLockedDisksToFile();
        return Task.CompletedTask;
    }
    
    private void LoadLockedDisksFromFile()
    {
        try
        {
            if (File.Exists(_lockedDisksFilePath))
            {
                var json = File.ReadAllText(_lockedDisksFilePath);
                var disks = JsonSerializer.Deserialize<List<string>>(json);
                if (disks != null)
                {
                    _lockedDisks = disks;
                }
            }
        }
        catch
        {
            _lockedDisks = new List<string>();
        }
        
        // Legacy Windows default: the system disk was locked by assuming disk 0.
        // On Linux this path does not exist and must never be injected.
        if (OperatingSystem.IsWindows())
        {
            var systemDiskPath = @"\\.\PhysicalDrive0";
            if (!_lockedDisks.Any(p => DriveIdentityResolver.IsSameDiskIdentifier(p, systemDiskPath)))
            {
                _lockedDisks.Insert(0, systemDiskPath);
            }
        }
    }
    
    private void SaveLockedDisksToFile()
    {
        try
        {
            var json = JsonSerializer.Serialize(_lockedDisks, JsonOptions);
            File.WriteAllText(_lockedDisksFilePath, json);
        }
        catch
        {
            // Ignore save errors
        }
    }
}
