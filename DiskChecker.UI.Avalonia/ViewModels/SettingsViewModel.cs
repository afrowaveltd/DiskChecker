using Avalonia.Collections;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using System.Threading.Tasks;

namespace DiskChecker.UI.Avalonia.ViewModels
{
    public partial class SettingsViewModel : ViewModelBase, INavigationActivity
    {
        private readonly ISettingsService _settingsService;
        private readonly IEmailSettingsService _emailSettingsService;
        private readonly IEmailSender _emailSender;
        private readonly ISmartaProvider? _smartaProvider;
        private string _smtpHost = string.Empty;
        private int _smtpPort = 587;
        private bool _smtpUseTls = true;
        private bool _smtpAllowInsecure;
        private string _smtpUserName = string.Empty;
        private string _smtpPassword = string.Empty;
        private bool _clearStoredSmtpPassword;
        private bool _hasStoredSmtpPassword;
        private string _smtpFromName = "DiskChecker";
        private string _smtpFromAddress = string.Empty;
        private readonly IDialogService _dialogService;
        private readonly IBackupService _backupService;
        private readonly LocaleService _localizationService;
        private readonly IDiskCacheService _diskCacheService;
        private readonly INavigationService _navigationService;
        private bool _emailSendOnlyForLongRunningTests;
        private bool _emailIncludeCertificateAttachment;
        private int _usbRecoveryRetryCount;
        private string _databaseSize = "N/A";
        private string _lastBackupText = "—";
        private bool _isEmailAttachmentAvailable;
        
        private bool _isSaving;
        private string _statusMessage = string.Empty;
        private bool _isLoadingBackups;
        private ObservableCollection<IBackupService.BackupInfo> _availableBackups = new();
        private string _reportRecipientEmail = string.Empty;
        private string _databaseProvider = DatabaseProviderKind.Sqlite.ToString();
        private string _databaseConnectionString = DatabaseStorageSettings.Default.ConnectionString!;
        
        // Nastavení aplikace
        public sealed record ChartPaletteColor(string Hex, IBrush Brush);

        public partial class ChartStyleEditor : ObservableObject
        {
            private static readonly string[] PaletteHexes =
            {
                "#FF5A5A", "#8A3A3A", "#45D97B", "#2F6B47", "#329BEB",
                "#FFB300", "#AB47BC", "#26C6DA", "#9E9E9E", "#111111"
            };

            public IReadOnlyList<ChartPaletteColor> PaletteColors { get; } =
                PaletteHexes.Select(hex => new ChartPaletteColor(hex, new SolidColorBrush(ParseColor(hex)))).ToList();

            [ObservableProperty] private string _color = "#000000";
            [ObservableProperty] private string _width = "2";
            [ObservableProperty] private int _patternIndex;
            [ObservableProperty] private ChartPaletteColor? _selectedPaletteColor;

            public IBrush PreviewBrush => new SolidColorBrush(ParseColor(Color));
            public double PreviewThickness =>
                (double.TryParse(Width, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.CurrentCulture, out var width) ||
                 double.TryParse(Width, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out width)) && double.IsFinite(width)
                ? Math.Clamp(width, 1d, 8d)
                : 2d;
            public AvaloniaList<double> PreviewDashArray => PatternIndex switch
            {
                1 => new AvaloniaList<double> { 6, 4 },
                2 => new AvaloniaList<double> { 1, 3 },
                _ => new AvaloniaList<double>()
            };

            public void Load(ChartLineStyle style)
            {
                Color = style.Color;
                Width = style.Width.ToString(System.Globalization.CultureInfo.CurrentCulture);
                PatternIndex = (int)style.Pattern;
            }

            public ChartLineStyle Read()
            {
                if (!double.TryParse(Width, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.CurrentCulture, out var width))
                    width = double.NaN;
                return new ChartLineStyle(Color?.Trim() ?? "", width, (ChartLinePattern)PatternIndex);
            }

            partial void OnColorChanged(string value)
            {
                var match = PaletteColors.FirstOrDefault(option => string.Equals(
                    option.Hex, value?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (!ReferenceEquals(_selectedPaletteColor, match))
                {
                    _selectedPaletteColor = match;
                    OnPropertyChanged(nameof(SelectedPaletteColor));
                }
                OnPropertyChanged(nameof(PreviewBrush));
            }

            partial void OnSelectedPaletteColorChanged(ChartPaletteColor? value)
            {
                if (value != null && !string.Equals(Color, value.Hex, StringComparison.OrdinalIgnoreCase))
                    Color = value.Hex;
            }

            partial void OnWidthChanged(string value) => OnPropertyChanged(nameof(PreviewThickness));
            partial void OnPatternIndexChanged(int value) => OnPropertyChanged(nameof(PreviewDashArray));

            private static Color ParseColor(string? hex)
            {
                try { return global::Avalonia.Media.Color.Parse(string.IsNullOrWhiteSpace(hex) ? "#808080" : hex.Trim()); }
                catch { return global::Avalonia.Media.Color.Parse("#808080"); }
            }
        }

        public ChartStyleEditor ActiveWriteStyle { get; } = new();
        public ChartStyleEditor PreviousWriteStyle { get; } = new();
        public ChartStyleEditor ActiveReadStyle { get; } = new();
        public ChartStyleEditor PreviousReadStyle { get; } = new();
        public ChartStyleEditor SeekStyle { get; } = new();
        public string[] ChartPatternNames => new[] { L.Get("Settings.ChartSolid"), L.Get("Settings.ChartDashed"), L.Get("Settings.ChartDotted") };
        public IRelayCommand ResetChartAppearanceCommand { get; }

        private void LoadChartAppearance(ChartAppearanceSettings style)
        {
            ActiveWriteStyle.Load(style.ActiveWrite);
            PreviousWriteStyle.Load(style.PreviousWrite);
            ActiveReadStyle.Load(style.ActiveRead);
            PreviousReadStyle.Load(style.PreviousRead);
            SeekStyle.Load(style.Seek);
        }

        private ChartAppearanceSettings ReadChartAppearance() => new(
            ActiveWriteStyle.Read(), PreviousWriteStyle.Read(), ActiveReadStyle.Read(), PreviousReadStyle.Read(), SeekStyle.Read());

        private bool _autoCheckForUpdates;
        private bool _runAtStartup;
        private bool _minimizeToTray;
        private int _autoSaveInterval;
        private string _defaultExportPath = string.Empty;
        private string _certificatePath = string.Empty;
        private string _language = string.Empty;
        private string _reportLanguage = "follow";
        private bool _enableLogging;
        private string _logLevel = "Information";
        // Exposed SMART probe settings for UI
        private int _smartCacheTtlMinutes;
        private int _smartProbeTimeoutSeconds;
        private int _smartProbeParallelismValue;

        public SettingsViewModel(ISettingsService settingsService, IDialogService dialogService, IBackupService backupService, LocaleService localizationService, IDiskCacheService diskCacheService, INavigationService navigationService, IEmailSettingsService emailSettingsService, IEmailSender emailSender, ISmartaProvider? smartaProvider = null)
        {
            _smartaProvider = smartaProvider;
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
            _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
            _diskCacheService = diskCacheService ?? throw new ArgumentNullException(nameof(diskCacheService));
            _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
            _emailSettingsService = emailSettingsService ?? throw new ArgumentNullException(nameof(emailSettingsService));
            _emailSender = emailSender ?? throw new ArgumentNullException(nameof(emailSender));
            
            ResetChartAppearanceCommand = new RelayCommand(() => LoadChartAppearance(ChartAppearanceSettings.Default));
            LoadChartAppearance(ChartAppearanceSettings.Default);
            SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync, () => !IsSaving);
            ResetSettingsCommand = new AsyncRelayCommand(ResetSettingsAsync, () => !IsSaving);
            BrowseExportPathCommand = new AsyncRelayCommand(BrowseExportPathAsync);
            BrowseCertificatePathCommand = new AsyncRelayCommand(BrowseCertificatePathAsync);
            CreateBackupCommand = new AsyncRelayCommand(CreateBackupAsync, () => !IsSaving && CanUseSqliteBackup);
            RestoreBackupCommand = new AsyncRelayCommand(RestoreBackupAsync, () => !IsSaving && CanUseSqliteBackup && SelectedBackup != null);
            RefreshBackupsCommand = new AsyncRelayCommand(RefreshBackupsAsync);
            SetLanguageCommand = new RelayCommand<string>(SetLanguage);
            TestDatabaseConnectionCommand = new AsyncRelayCommand(TestDatabaseConnectionAsync, () => !IsSaving);
            TestSmtpCommand = new AsyncRelayCommand(TestSmtpAsync, () => !IsSaving && IsEmailAttachmentAvailable);
            GoBackCommand = new RelayCommand(() => _navigationService.NavigateTo<DiskSelectionViewModel>());
            OpenDataFolderCommand = new AsyncRelayCommand(OpenDataFolderAsync);
            ClearCacheCommand = new RelayCommand(ClearCache);
        NavigateToExportImportCommand = new RelayCommand(NavigateToExportImport);

            // Populate available languages discovered from Locales/*.json + languages.json
            foreach (var language in _localizationService.GetAvailableLanguages())
                AvailableLanguages.Add(LanguageItem.From(language));
            if (AvailableLanguages.Count == 0)
            {
                AvailableLanguages.Add(new LanguageItem { Code = "cs", Name = "Čeština", Flag = "🇨🇿" });
                AvailableLanguages.Add(new LanguageItem { Code = "en", Name = "English", Flag = "🇬🇧" });
            }
            
            SettingsLoadTask = LoadSettingsAsync();
            _ = RefreshBackupsAsync();
        }

        /// <summary>
        /// Background initial settings load started by the constructor. Saving waits for it
        /// so a fast Save cannot persist defaults before persisted values have been read.
        /// Exposed internally for deterministic tests.
        /// </summary>
        internal Task SettingsLoadTask { get; private set; } = Task.CompletedTask;

        public bool AutoCheckForUpdates
        {
            get => _autoCheckForUpdates;
            set => SetProperty(ref _autoCheckForUpdates, value);
        }

        public bool RunAtStartup
        {
            get => _runAtStartup;
            set => SetProperty(ref _runAtStartup, value);
        }

        public bool MinimizeToTray
        {
            get => _minimizeToTray;
            set => SetProperty(ref _minimizeToTray, value);
        }

        public int AutoSaveInterval
        {
            get => _autoSaveInterval;
            set => SetProperty(ref _autoSaveInterval, value);
        }

        public string DefaultExportPath
        {
            get => _defaultExportPath;
            set => SetProperty(ref _defaultExportPath, value);
        }

        /// <summary>Base directory for generated PDFs; blank uses the built-in default.</summary>
        public string CertificatePath
        {
            get => _certificatePath;
            set => SetProperty(ref _certificatePath, value);
        }

        public string Language
        {
            get => _language;
            set
            {
                if (SetProperty(ref _language, value))
                    OnPropertyChanged(nameof(SelectedLanguageItem));
            }
        }

        /// <summary>Selected language item for the ComboBox; keeps the code-based Language in sync.</summary>
        public LanguageItem? SelectedLanguageItem
        {
            get => AvailableLanguages.FirstOrDefault(item =>
                string.Equals(item.Code, Language, StringComparison.OrdinalIgnoreCase));
            set
            {
                if (value != null && !string.Equals(Language, value.Code, StringComparison.OrdinalIgnoreCase))
                    Language = value.Code;
            }
        }

        /// <summary>Language used by certificate exports and previews.</summary>
        public string ReportLanguage
        {
            get => _reportLanguage;
            set => SetProperty(ref _reportLanguage, value);
        }

        public string[] AvailableReportLanguages { get; } = new[] { "follow", "cs", "en" };
        public string[] AvailableLogLevels { get; } = new[] { "Trace", "Debug", "Information", "Warning", "Error", "Critical" };

        public bool EnableLogging
        {
            get => _enableLogging;
            set => SetProperty(ref _enableLogging, value);
        }

        public string LogLevel
        {
            get => _logLevel;
            set => SetProperty(ref _logLevel, value);
        }

        public int SmartCacheTtlMinutes
        {
            get => _smartCacheTtlMinutes;
            set => SetProperty(ref _smartCacheTtlMinutes, value);
        }

        public int SmartProbeTimeoutSeconds
        {
            get => _smartProbeTimeoutSeconds;
            set => SetProperty(ref _smartProbeTimeoutSeconds, value);
        }

        public int SmartProbeParallelism
        {
            get => _smartProbeParallelismValue;
            set => SetProperty(ref _smartProbeParallelismValue, value);
        }

        /// <summary>Prevents leaving during database backup/restore and settings mutations.</summary>
        public bool IsNavigationBlocked => IsSaving;

        public bool IsSaving
        {
            get => _isSaving;
            set
            {
                if (SetProperty(ref _isSaving, value))
                {
                    SaveSettingsCommand.NotifyCanExecuteChanged();
                    ResetSettingsCommand.NotifyCanExecuteChanged();
                    TestDatabaseConnectionCommand.NotifyCanExecuteChanged();
                    CreateBackupCommand.NotifyCanExecuteChanged();
                    RestoreBackupCommand.NotifyCanExecuteChanged();
                    TestSmtpCommand.NotifyCanExecuteChanged();
                    OnPropertyChanged(nameof(IsNavigationBlocked));
                }
            }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public bool IsLoadingBackups
        {
            get => _isLoadingBackups;
            set => SetProperty(ref _isLoadingBackups, value);
        }

        public ObservableCollection<IBackupService.BackupInfo> AvailableBackups
        {
            get => _availableBackups;
            set => SetProperty(ref _availableBackups, value);
        }

        private IBackupService.BackupInfo? _selectedBackup;
        public IBackupService.BackupInfo? SelectedBackup
        {
            get => _selectedBackup;
            set
            {
                if (SetProperty(ref _selectedBackup, value))
                {
                    RestoreBackupCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string DefaultBackupDirectory => _backupService.GetDefaultBackupDirectory();
        /// <summary>The ZIP backup service supports only the active SQLite database.</summary>
        public bool CanUseSqliteBackup => (_settingsService as DiskChecker.Application.Services.SettingsService)?
            .StartupDatabaseStorageSettings.Provider == DatabaseProviderKind.Sqlite;
        public bool EmailSendOnlyForLongRunningTests
        {
            get => _emailSendOnlyForLongRunningTests;
            set => SetProperty(ref _emailSendOnlyForLongRunningTests, value);
        }
        public bool IsEmailAttachmentAvailable
        {
            get => _isEmailAttachmentAvailable;
            private set
            {
                if (SetProperty(ref _isEmailAttachmentAvailable, value))
                    TestSmtpCommand.NotifyCanExecuteChanged();
            }
        }

        // The password is never loaded into a UI-bound property.
        // Empty input preserves the existing secret unless ClearStoredSmtpPassword is checked.
        public string SmtpHost { get => _smtpHost; set => SetProperty(ref _smtpHost, value); }
        public int SmtpPort { get => _smtpPort; set => SetProperty(ref _smtpPort, value); }
        public bool SmtpUseTls { get => _smtpUseTls; set => SetProperty(ref _smtpUseTls, value); }
        public bool SmtpAllowInsecure { get => _smtpAllowInsecure; set => SetProperty(ref _smtpAllowInsecure, value); }
        public string SmtpUserName { get => _smtpUserName; set => SetProperty(ref _smtpUserName, value); }
        public string SmtpPassword { get => _smtpPassword; set => SetProperty(ref _smtpPassword, value); }
        public bool ClearStoredSmtpPassword { get => _clearStoredSmtpPassword; set => SetProperty(ref _clearStoredSmtpPassword, value); }
        public bool HasStoredSmtpPassword { get => _hasStoredSmtpPassword; private set => SetProperty(ref _hasStoredSmtpPassword, value); }
        public string SmtpFromName { get => _smtpFromName; set => SetProperty(ref _smtpFromName, value); }
        public string SmtpFromAddress { get => _smtpFromAddress; set => SetProperty(ref _smtpFromAddress, value); }

        public bool EmailIncludeCertificateAttachment
        {
            get => _emailIncludeCertificateAttachment;
            set => SetProperty(ref _emailIncludeCertificateAttachment, value);
        }
        public int UsbRecoveryRetryCount
        {
            get => _usbRecoveryRetryCount;
            set => SetProperty(ref _usbRecoveryRetryCount, value);
        }
        public string DatabaseSize
        {
            get => _databaseSize;
            private set => SetProperty(ref _databaseSize, value);
        }
        public string LastBackupText
        {
            get => _lastBackupText;
            private set => SetProperty(ref _lastBackupText, value);
        }

        public IAsyncRelayCommand SaveSettingsCommand { get; }
        public IAsyncRelayCommand ResetSettingsCommand { get; }
        public IAsyncRelayCommand BrowseExportPathCommand { get; }
        public IAsyncRelayCommand BrowseCertificatePathCommand { get; }
        public IAsyncRelayCommand CreateBackupCommand { get; }
        public IAsyncRelayCommand RestoreBackupCommand { get; }
        public IAsyncRelayCommand RefreshBackupsCommand { get; }
        public IRelayCommand<string> SetLanguageCommand { get; }
        public IRelayCommand GoBackCommand { get; }
        public IAsyncRelayCommand OpenDataFolderCommand { get; }
        public IAsyncRelayCommand TestSmtpCommand { get; }
        public IRelayCommand ClearCacheCommand { get; }
        public IAsyncRelayCommand TestDatabaseConnectionCommand { get; }
    public IRelayCommand NavigateToExportImportCommand { get; }

        public ObservableCollection<LanguageItem> AvailableLanguages { get; } = new();
        public ObservableCollection<string> AvailableDatabaseProviders { get; } = new(Enum.GetNames<DatabaseProviderKind>());

        public string ReportRecipientEmail
        {
            get => _reportRecipientEmail;
            set => SetProperty(ref _reportRecipientEmail, value);
        }

        public string DatabaseProvider
        {
            get => _databaseProvider;
            set => SetProperty(ref _databaseProvider, value);
        }

        public string DatabaseConnectionString
        {
            get => _databaseConnectionString;
            set => SetProperty(ref _databaseConnectionString, value);
        }

        private async Task LoadSettingsAsync()
        {
            var smtpSecretWarning = string.Empty;
            try
            {
                StatusMessage = L.Get("Status.LoadingSettings");
                
                // Načteme nastavení ze služby
                AutoCheckForUpdates = await _settingsService.GetAutoCheckForUpdatesAsync();
                RunAtStartup = await _settingsService.GetRunAtStartupAsync();
                MinimizeToTray = await _settingsService.GetMinimizeToTrayAsync();
                AutoSaveInterval = await _settingsService.GetAutoSaveIntervalAsync();
                DefaultExportPath = await _settingsService.GetDefaultExportPathAsync();
                CertificatePath = await _settingsService.GetCertificatePathAsync() ?? string.Empty;
                Language = await _settingsService.GetLanguageAsync();
                var reportLanguage = await _settingsService.GetReportLanguageAsync();
                ReportLanguage = reportLanguage is "cs" or "en" ? reportLanguage : "follow";
                LoadChartAppearance(ChartAppearanceSettings.Normalize(await _settingsService.GetChartAppearanceAsync()));
                EnableLogging = await _settingsService.GetEnableLoggingAsync();
                var logLevel = await _settingsService.GetLogLevelAsync();
                LogLevel = AvailableLogLevels.Contains(logLevel, StringComparer.OrdinalIgnoreCase)
                    ? AvailableLogLevels.First(level => string.Equals(level, logLevel, StringComparison.OrdinalIgnoreCase))
                    : "Information";
                ReportRecipientEmail = await _settingsService.GetReportRecipientEmailAsync();
                EmailSendOnlyForLongRunningTests = await _settingsService.GetEmailSendOnlyForLongRunningTestsAsync();
                EmailIncludeCertificateAttachment = await _settingsService.GetEmailIncludeCertificateAttachmentAsync();
                // This is the actual source consumed by TestCompletionNotificationService.
                // The legacy general settings flag alone did not affect attachments.
                try
                {
                    var smtp = await _emailSettingsService.GetAsync();
                    EmailIncludeCertificateAttachment = smtp.IncludeCertificateAttachment;
                    SmtpHost = smtp.Host;
                    SmtpPort = smtp.Port;
                    SmtpUseTls = smtp.UseSsl;
                    SmtpAllowInsecure = smtp.AllowInsecureSmtp;
                    SmtpUserName = smtp.UserName;
                    SmtpPassword = string.Empty;
                    ClearStoredSmtpPassword = false;
                    HasStoredSmtpPassword = !string.IsNullOrEmpty(smtp.Password);
                    SmtpFromName = smtp.FromName;
                    SmtpFromAddress = smtp.FromAddress;
                    IsEmailAttachmentAvailable = true;
                    smtpSecretWarning = smtp.SecretStorageWarning ?? string.Empty;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Microsoft.EntityFrameworkCore.DbUpdateException or System.Data.Common.DbException or IOException)
                {
                    // The main Settings panel must remain editable if SMTP
                    // storage is unavailable. Disable its unsupported toggle.
                    IsEmailAttachmentAvailable = false;
                }
                UsbRecoveryRetryCount = await _settingsService.GetUsbRecoveryRetryCountAsync();
                var dbSettings = await _settingsService.GetDatabaseStorageSettingsAsync();
                DatabaseProvider = dbSettings.Provider.ToString();
                DatabaseConnectionString = dbSettings.ConnectionString ?? DatabaseStorageSettings.Default.ConnectionString!;
                // SMART probe persisted settings
                var ttl = await _settingsService.GetSmartCacheTtlMinutesAsync();
                var timeout = await _settingsService.GetSmartProbeTimeoutSecondsAsync();
                var parallel = await _settingsService.GetSmartProbeParallelismAsync();

                SmartCacheTtlMinutes = ttl;
                SmartProbeTimeoutSeconds = timeout;
                SmartProbeParallelism = parallel;
                if (!string.IsNullOrWhiteSpace(Language) &&
                    !string.Equals(_localizationService.CurrentLocale, Language, StringComparison.OrdinalIgnoreCase))
                    _localizationService.SetLocale(Language);

                var concreteSettings = _settingsService as DiskChecker.Application.Services.SettingsService;
                var dbLocationWarning = concreteSettings?.OtherDatabaseCandidates;
                var active = concreteSettings?.StartupDatabaseStorageSettings ?? dbSettings;
                // Display only the currently active local SQLite file, not a pending backend.
                DatabaseSize = GetActiveDatabaseSize(active);
                // Never display non-SQLite connection strings here: they may include credentials.
                var activeDescription = active.Provider == DatabaseProviderKind.Sqlite
                    ? active.ConnectionString ?? L.Get("Settings.NoDatabasePath")
                    : active.Provider.ToString();
                var pendingChanges = active.Provider != dbSettings.Provider ||
                    !string.Equals(active.ConnectionString, dbSettings.ConnectionString, StringComparison.Ordinal);
                var databaseMessage = L.Get("Settings.DatabaseActive", activeDescription) +
                    (pendingChanges ? L.Get("Settings.DatabaseRestartRequired") : "");
                var secretWarning = concreteSettings?.SecretStorageWarning;
                StatusMessage = (dbLocationWarning is { Count: > 0 }
                    ? L.Get("Settings.DatabaseOtherFound", databaseMessage, string.Join("; ", dbLocationWarning))
                    : databaseMessage) +
                    (string.IsNullOrEmpty(secretWarning) ? "" : " " + secretWarning) +
                    (string.IsNullOrEmpty(smtpSecretWarning) ? "" : " " + smtpSecretWarning) +
                    (IsEmailAttachmentAvailable ? "" : " " + L.Get("Settings.EmailSettingsUnavailable"));
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.LoadErrorStatus", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), string.Format(L.Get("Common.SettingsLoadFailed"), ex.Message));
            }
        }

        private async Task SaveSettingsAsync() => await SaveSettingsCoreAsync();

        private async Task<bool> SaveSettingsCoreAsync()
        {
            try
            {
                await SettingsLoadTask;
                IsSaving = true;
                StatusMessage = L.Get("Settings.Saving");
                
                var chartAppearance = ReadChartAppearance();
                if (!chartAppearance.IsValid)
                    throw new InvalidOperationException(L.Get("Settings.ChartInvalidStyle"));

                if (AutoSaveInterval is < 0 or > 1440 ||
                    SmartCacheTtlMinutes is < 1 or > 1440 ||
                    SmartProbeTimeoutSeconds is < 1 or > 300 ||
                    UsbRecoveryRetryCount is < 0 or > 10)
                    throw new InvalidOperationException(L.Get("Settings.InvalidNumberRange"));
                if (IsEmailAttachmentAvailable)
                {
                    if (SmtpPort is < 1 or > 65535)
                        throw new InvalidOperationException(L.Get("Settings.SmtpInvalidPort"));
                    if (!SmtpUseTls && !SmtpAllowInsecure)
                        throw new InvalidOperationException(L.Get("Settings.SmtpInsecurePermissionRequired"));
                }

                // Validate the output directory before saving any settings. In Windows UAC
                // credential elevation, MyDocuments belongs to the administrator, not the
                // interactive tester. The operator must be able to select their own folder.
                string? certificateRoot = null;
                if (!string.IsNullOrWhiteSpace(CertificatePath))
                {
                    if (!Path.IsPathFullyQualified(CertificatePath.Trim()))
                        throw new InvalidOperationException(L.Get("Settings.CertificatePathAbsolute"));
                    certificateRoot = Path.GetFullPath(CertificatePath.Trim());
                    if (!Directory.Exists(certificateRoot))
                        throw new DirectoryNotFoundException(L.Get("Settings.CertificatePathMissing"));

                    // Verify the real PDF target is writable, not just the parent folder.
                    var pdfDirectory = Path.Combine(certificateRoot, "Certificates");
                    Directory.CreateDirectory(pdfDirectory);
                    var probe = Path.Combine(pdfDirectory, $".diskchecker-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                    }
                    finally
                    {
                        if (File.Exists(probe)) File.Delete(probe);
                    }
                }

                // Uložíme nastavení do služby
                await _settingsService.SetAutoCheckForUpdatesAsync(AutoCheckForUpdates);
                await _settingsService.SetRunAtStartupAsync(RunAtStartup);
                await _settingsService.SetMinimizeToTrayAsync(MinimizeToTray);
                await _settingsService.SetAutoSaveIntervalAsync(AutoSaveInterval);
                await _settingsService.SetDefaultExportPathAsync(DefaultExportPath);
                await _settingsService.SetCertificatePathAsync(certificateRoot);
                await _settingsService.SetLanguageAsync(Language);
                await _settingsService.SetReportLanguageAsync(ReportLanguage);
                await _settingsService.SetChartAppearanceAsync(chartAppearance);
                await _settingsService.SetEnableLoggingAsync(EnableLogging);
                await _settingsService.SetLogLevelAsync(LogLevel);
                await _settingsService.SetReportRecipientEmailAsync(ReportRecipientEmail);
                await _settingsService.SetEmailSendOnlyForLongRunningTestsAsync(EmailSendOnlyForLongRunningTests);
                if (IsEmailAttachmentAvailable)
                {
                    var smtp = await _emailSettingsService.GetAsync();
                    smtp.Host = SmtpHost.Trim();
                    smtp.Port = SmtpPort;
                    smtp.UseSsl = SmtpUseTls;
                    smtp.AllowInsecureSmtp = SmtpAllowInsecure;
                    smtp.UserName = SmtpUserName.Trim();
                    smtp.FromName = SmtpFromName.Trim();
                    smtp.FromAddress = SmtpFromAddress.Trim();
                    smtp.IncludeCertificateAttachment = EmailIncludeCertificateAttachment;
                    if (ClearStoredSmtpPassword) smtp.Password = string.Empty;
                    else if (!string.IsNullOrEmpty(SmtpPassword)) smtp.Password = SmtpPassword;
                    await _emailSettingsService.SaveAsync(smtp);
                    HasStoredSmtpPassword = !string.IsNullOrEmpty(smtp.Password);
                    SmtpPassword = string.Empty;
                    ClearStoredSmtpPassword = false;
                    await _settingsService.SetEmailIncludeCertificateAttachmentAsync(EmailIncludeCertificateAttachment);
                }
                await _settingsService.SetUsbRecoveryRetryCountAsync(UsbRecoveryRetryCount);
                var providerKind = Enum.TryParse<DatabaseProviderKind>(DatabaseProvider, ignoreCase: true, out var parsedProvider)
                    ? parsedProvider
                    : DatabaseProviderKind.Sqlite;
                await _settingsService.SetDatabaseStorageSettingsAsync(new DatabaseStorageSettings
                {
                    Provider = providerKind,
                    ConnectionString = DatabaseConnectionString
                });
                // Persist SMART probe settings
                await _settingsService.SetSmartCacheTtlMinutesAsync(SmartCacheTtlMinutes);
                await _settingsService.SetSmartProbeTimeoutSecondsAsync(SmartProbeTimeoutSeconds);
                await _settingsService.SetSmartProbeParallelismAsync(SmartProbeParallelism);
                await ApplySmartRuntimeSettingsAsync();
                if (!string.IsNullOrWhiteSpace(Language) &&
                    !string.Equals(_localizationService.CurrentLocale, Language, StringComparison.OrdinalIgnoreCase))
                    _localizationService.SetLocale(Language);

                StatusMessage = L.Get("Settings.Saved");
                return true;
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.SaveErrorStatus", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), string.Format(L.Get("Common.SettingsSaveFailed"), ex.Message));
                return false;
            }
            finally
            {
                IsSaving = false;
            }
        }

        private async Task TestSmtpAsync()
        {
            if (!IsEmailAttachmentAvailable) return;
            // The test uses the same persisted server settings and the same
            // sender as automatic completion emails; no simulated success.
            if (!await SaveSettingsCoreAsync()) return;
            IsSaving = true;
            try
            {
                if (string.IsNullOrWhiteSpace(ReportRecipientEmail))
                    throw new InvalidOperationException(L.Get("Settings.SmtpRecipientRequired"));
                StatusMessage = L.Get("Settings.SmtpSendingTest");
                await _emailSender.SendAsync(new EmailMessage
                {
                    ToAddress = ReportRecipientEmail.Trim(),
                    Subject = L.Get("Settings.SmtpTestSubject"),
                    TextBody = L.Get("Settings.SmtpTestBody")
                });
                StatusMessage = L.Get("Settings.SmtpTestAccepted");
                await _dialogService.ShowSuccessAsync(L.Get("Settings.SmtpTestTitle"), StatusMessage);
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.SmtpTestFailed") + ": " + ex.Message;
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), StatusMessage);
            }
            finally
            {
                IsSaving = false;
            }
        }

        private async Task ApplySmartRuntimeSettingsAsync()
        {
            if (_smartaProvider is not IAdvancedSmartaProvider advanced)
                return;
            await advanced.SetCacheTtlMinutesAsync(SmartCacheTtlMinutes);
            await advanced.SetProbeTimeoutSecondsAsync(SmartProbeTimeoutSeconds);
        }

        private async Task ResetSettingsAsync()
        {
            try
            {
                var confirmation = await _dialogService.ShowConfirmationAsync(
                    L.Get("Common.Confirmation"), 
                    L.Get("Settings.ResetConfirmMessage"));
                
                if (confirmation)
                {
                    IsSaving = true;
                    StatusMessage = L.Get("Settings.Resetting");

                    // General settings and notification recipient are reset.
                    // SMTP server credentials reside in a separate DB-backed
                    // service and are intentionally preserved.
                    await _settingsService.ResetToDefaultsAsync();
                    await LoadSettingsAsync();
                    await ApplySmartRuntimeSettingsAsync();

                    StatusMessage = L.Get("Settings.ResetDone");
                }
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.ResetErrorStatus", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Settings.ResetFailedDetail", ex.Message));
            }
            finally
            {
                IsSaving = false;
            }
        }

        private async Task BrowseExportPathAsync()
        {
            try
            {
                StatusMessage = L.Get("Settings.SelectExportFolder");
                var folders = await _dialogService.PickFoldersAsync(L.Get("Settings.SelectExportFolder"), false);
                if (folders.Count == 0)
                {
                    StatusMessage = L.Get("Settings.ExportSelectionCancelled");
                    return;
                }
                DefaultExportPath = folders[0];
                StatusMessage = L.Get("Settings.ExportFolderSelected");
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.FolderPickError", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Settings.FolderPickFailed", ex.Message));
            }
        }

        private async Task BrowseCertificatePathAsync()
        {
            try
            {
                var folders = await _dialogService.PickFoldersAsync(L.Get("Settings.CertificatePathBrowse"), false);
                if (folders.Count == 0) return; // Cancel does not change saved or draft value.
                CertificatePath = folders[0];
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), ex.Message);
            }
        }

        private async Task TestDatabaseConnectionAsync()
        {
            try
            {
                IsSaving = true;
                StatusMessage = L.Get("Settings.TestingDatabase");

                var providerKind = Enum.TryParse<DatabaseProviderKind>(DatabaseProvider, ignoreCase: true, out var parsedProvider)
                    ? parsedProvider
                    : DatabaseProviderKind.Sqlite;

                var optionsBuilder = new DbContextOptionsBuilder<DiskCheckerDbContext>();
                DatabaseProviderConfiguration.Configure(optionsBuilder, new DatabaseStorageSettings
                {
                    Provider = providerKind,
                    ConnectionString = DatabaseConnectionString
                });

                await using var context = new DiskCheckerDbContext(optionsBuilder.Options);
                var canConnect = await context.Database.CanConnectAsync();
                StatusMessage = canConnect
                    ? L.Get("Settings.DatabaseConnectionOk")
                    : L.Get("Tui.Settings.ConnectionFailed");
            }
            catch(Exception ex)
            {
                StatusMessage = L.Get("Settings.DatabaseTestFailed", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Database"), StatusMessage);
            }
            finally
            {
                IsSaving = false;
            }
        }

        private async Task CreateBackupAsync()
        {
            try
            {
                IsSaving = true;
                StatusMessage = L.Get("Settings.CreatingBackup");
                
                var backupPath = await _backupService.CreateBackupAsync(string.Empty);
                
                StatusMessage = L.Get("Settings.BackupCreatedStatus", Path.GetFileName(backupPath));
                await _dialogService.ShowMessageAsync(L.Get("Common.BackupCreated"), L.Get("Settings.BackupCreatedMsg", backupPath));
                
                await RefreshBackupsAsync();
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.BackupCreateFailed", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Settings.BackupCreateFailedDetail", ex.Message));
            }
            finally
            {
                IsSaving = false;
            }
        }

        private async Task RestoreBackupAsync()
        {
            if (SelectedBackup == null) return;

            try
            {
                var confirmation = await _dialogService.ShowConfirmationAsync(
                    L.Get("Settings.RestoreFromBackup"),
                    string.Format(L.Get("Settings.RestoreConfirmMessage"), SelectedBackup.FileName, SelectedBackup.CreatedAt.ToString("dd.MM.yyyy HH:mm")));
                
                if (confirmation)
                {
                    IsSaving = true;
                    StatusMessage = L.Get("Settings.RestoringBackup");
                    
                    await _backupService.RestoreBackupAsync(SelectedBackup.FilePath);
                    
                    StatusMessage = L.Get("Settings.BackupRestoredStatus");
                    await _dialogService.ShowMessageAsync(L.Get("Common.RestoreCompleted"), L.Get("Settings.RestoreCompletedMsg"));
                }
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.BackupRestoreFailedStatus", ex.Message);
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), L.Get("Settings.BackupRestoreFailedDetail", ex.Message));
            }
            finally
            {
                IsSaving = false;
            }
        }

        private async Task RefreshBackupsAsync()
        {
            try
            {
                IsLoadingBackups = true;
                var backups = await _backupService.GetAvailableBackupsAsync();
                var ordered = backups.OrderByDescending(b => b.CreatedAt).ToList();
                var oldSelection = SelectedBackup?.FilePath;
                AvailableBackups = new ObservableCollection<IBackupService.BackupInfo>(ordered);
                // Explicit user choice is mandatory; never auto-restore the newest backup.
                SelectedBackup = ordered.FirstOrDefault(b => b.FilePath == oldSelection);
                LastBackupText = ordered.Count == 0 ? "—" :
                    ordered[0].CreatedAt.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
            }
            catch (Exception ex)
            {
                StatusMessage = L.Get("Settings.LoadBackupsError", ex.Message);
            }
            finally
            {
                IsLoadingBackups = false;
            }
        }

        private static string GetActiveDatabaseSize(DatabaseStorageSettings settings)
        {
            if (settings.Provider != DatabaseProviderKind.Sqlite ||
                string.IsNullOrWhiteSpace(settings.ConnectionString))
                return "N/A";
            try
            {
                var path = new SqliteConnectionStringBuilder(settings.ConnectionString).DataSource;
                if (!File.Exists(path)) return "N/A";
                // SQLite may keep a substantial amount of data in its live
                // write-ahead log. Showing only DiskChecker.db underreports
                // actual local disk use.
                long total = new FileInfo(path).Length;
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    if (File.Exists(path + suffix))
                        total += new FileInfo(path + suffix).Length;
                }
                return $"{total / 1048576d:F1} MiB";
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                return "N/A";
            }
        }

        private void ClearCache()
        {
            // Only invalidate the 30-second in-memory disk discovery cache.
            // Never delete history, telemetry or any persisted database files.
            _diskCacheService.ClearCache();
            StatusMessage = L.Get("Settings.CacheCleared");
        }

        private async Task OpenDataFolderAsync()
        {
            try
            {
                var path = (_settingsService as DiskChecker.Application.Services.SettingsService)?.SettingsFilePath;
                var folder = !string.IsNullOrWhiteSpace(path)
                    ? Path.GetDirectoryName(path)
                    : _backupService.GetDefaultBackupDirectory();
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    throw new DirectoryNotFoundException(folder);
                await Task.Run(() => DocumentLauncher.OpenFolder(folder));
                StatusMessage = L.Get("Settings.DataFolderOpened");
            }
            catch (Exception ex)
            {
                StatusMessage = ex.Message;
                await _dialogService.ShowErrorAsync(L.Get("Common.Error"), ex.Message);
            }
        }

        private void NavigateToExportImport()
        {
            var navService = App.GetService<INavigationService>();
            navService?.NavigateTo<ExportImportViewModel>();
        }

        private void SetLanguage(string? locale)
        {
            if (string.IsNullOrWhiteSpace(locale)) return;
            _localizationService.SetLocale(locale);
            Language = locale;
            StatusMessage = L.Get("Settings.LanguageChanged", locale);
        }
    }
}
