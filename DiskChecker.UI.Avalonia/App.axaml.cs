using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using System.Linq;
using Avalonia.Markup.Xaml;
using DiskChecker.UI.Avalonia.ViewModels;
using DiskChecker.UI.Avalonia.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.Core.Interfaces;
using DiskChecker.Infrastructure.Hardware;
using DiskChecker.Infrastructure.Configuration;
using DiskChecker.Infrastructure.Hardware.Sanitization;
using DiskChecker.Infrastructure.Persistence;
using DiskChecker.Infrastructure.Services;
using DiskChecker.Application.Services;
using DiskChecker.Core;
using DiskChecker.Core.Models;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.UI.Avalonia;

public partial class App : global::Avalonia.Application
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private ServiceProvider? _serviceProvider;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public static T? GetService<T>()
        where T : class
    {
        if (Current is App app && app._serviceProvider is IServiceProvider serviceProvider)
        {
            return serviceProvider.GetService<T>();
        }
        return null;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Avoid duplicate validations
            DisableAvaloniaDataAnnotationValidation();

            // Sleep prevention is managed per active test by IPowerManagementService
            // (BeginTestSessionAsync / IDisposable session), never for the whole app lifetime.
            desktop.Exit += (_, _) => DisableSleepPrevention();
            
            // Setup dependency injection
            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();
            
            // Create main window with DI; database initialization runs asynchronously after
            // the window is shown and reports a visible error instead of blocking startup.
            var mainWindow = new MainWindow();
            desktop.MainWindow = mainWindow;

            mainWindow.Opened += async (_, _) => await InitializeAndStartAsync(mainWindow);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAndStartAsync(MainWindow mainWindow)
    {
        var provider = _serviceProvider!;
        try
        {
            var startup = provider.GetRequiredService<DatabaseStartupService>();
            var result = await startup.InitializeAsync();
            if (!result.Success)
            {
                var dialogs = provider.GetRequiredService<IDialogService>();
                var locale = provider.GetRequiredService<LocaleService>();
                await dialogs.ShowErrorAsync(locale.Get("Common.Error"),
                    locale.Get("Startup.DatabaseError", result.ErrorDetail ?? string.Empty));
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    desktop.Shutdown(1);
                }
                return;
            }

            mainWindow.DataContext = provider.GetRequiredService<MainWindowViewModel>();

            // Read-only inventory at startup. Import and discard are explicit
            // user decisions; neither can reopen a disk or restart raw I/O.
            await HandleRecoveryInspectionAsync();
        }
        catch (Exception ex)
        {
            try
            {
                var dialogs = provider.GetRequiredService<IDialogService>();
                var locale = provider.GetRequiredService<LocaleService>();
                await dialogs.ShowErrorAsync(locale.Get("Common.Error"),
                    locale.Get("Startup.DatabaseError", ex.Message));
            }
            catch
            {
                System.Diagnostics.Trace.TraceError("Startup initialization failed: " + ex.Message);
            }
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown(1);
            }
        }
    }

    private async Task HandleRecoveryInspectionAsync()
    {
        var provider0 = _serviceProvider!;
            try
            {
                using var recoveryScope = provider0.CreateScope();
                var provider = recoveryScope.ServiceProvider;
                var dialogs = provider.GetRequiredService<IDialogService>();
                var locale = provider.GetRequiredService<LocaleService>();
                var inventory = await Task.Run(() => DiskChecker.Core.Services.RecoveryPendingActions.Inspect());
                if (inventory.RecordCount == 0 && inventory.PendingBinaryCount == 0) return;
                var canImport = inventory.GetUnchangedEntries().Any(e =>
                    e.ValidationError == null && e.Snapshot != null &&
                    LongTestRecoveryReconciler.IsExclusiveStartupImportCandidate(e.Snapshot));
                var choice = canImport
                    ? await dialogs.ShowRecoveryChoiceAsync(locale.Get("PendingRecovery.Title"),
                        locale.Get("PendingRecovery.Message", inventory.RecordCount, inventory.PendingBinaryCount))
                    : await dialogs.ShowRecoveryArchiveChoiceAsync(locale.Get("PendingRecovery.Title"),
                        locale.Get("PendingRecovery.Unimportable", inventory.RecordCount + inventory.PendingBinaryCount));

                if (choice == RecoveryChoice.Import)
                {
                    var reconciler = provider.GetRequiredService<LongTestRecoveryReconciler>();
                    var recovered = await reconciler.ReconcileSelectedAsync(inventory);
                    inventory = await Task.Run(() => DiskChecker.Core.Services.RecoveryPendingActions.Inspect());
                    var message = locale.Get("PendingRecovery.Imported", recovered.Imported,
                        recovered.AlreadyInDatabase, inventory.RecordCount + inventory.PendingBinaryCount);
                    if (!string.IsNullOrWhiteSpace(recovered.LastIssue))
                        message += Environment.NewLine + recovered.LastIssue;
                    if (inventory.RecordCount + inventory.PendingBinaryCount == 0)
                    {
                        await dialogs.ShowInfoAsync(locale.Get("PendingRecovery.Title"), message);
                        return;
                    }
                    choice = await dialogs.ShowRecoveryArchiveChoiceAsync(locale.Get("PendingRecovery.Title"),
                        message + Environment.NewLine + Environment.NewLine +
                        locale.Get("PendingRecovery.Unimportable", inventory.RecordCount + inventory.PendingBinaryCount));
                }

                if (choice == RecoveryChoice.Archive)
                {
                    var folders = await dialogs.PickFoldersAsync(locale.Get("PendingRecovery.ChooseFolder"), false);
                    if (folders.Count == 0) return;
                    var archived = await Task.Run(() => DiskChecker.Core.Services.RecoveryPendingActions.Archive(inventory, folders[0]));
                    await dialogs.ShowInfoAsync(locale.Get("PendingRecovery.Title"),
                        locale.Get("PendingRecovery.Archived", archived.Saved, archived.Skipped, archived.DirectoryPath));
                }
                else if (choice == RecoveryChoice.Delete)
                {
                    if (inventory.DeletableCount == 0)
                    {
                        await dialogs.ShowWarningAsync(locale.Get("PendingRecovery.Title"), locale.Get("PendingRecovery.NothingDeletable"));
                        return;
                    }
                    if (!await dialogs.ShowDangerConfirmationAsync(locale.Get("PendingRecovery.Title"),
                            locale.Get("PendingRecovery.ConfirmDelete", inventory.DeletableCount))) return;
                    var discarded = await Task.Run(() => DiskChecker.Core.Services.RecoveryPendingActions.Discard(inventory));
                    var remaining = await Task.Run(() => DiskChecker.Core.Services.RecoveryPendingActions.Inspect());
                    await dialogs.ShowInfoAsync(locale.Get("PendingRecovery.Title"), locale.Get("PendingRecovery.Deleted",
                        discarded.Deleted, discarded.Skipped, remaining.RecordCount + remaining.PendingBinaryCount));
                }
            }
            catch (Exception ex)
            {
                // Recovery must never prevent startup or erase evidence
                // after an exception.
                System.Diagnostics.Trace.TraceWarning("Recovery action failed: " + ex.Message);
                try
                {
                    await provider0.GetRequiredService<IDialogService>()
                        .ShowWarningAsync("DiskChecker – recovery", ex.Message);
                }
                catch
                {
                    // Startup error dialog was already unavailable; keep evidence intact.
                }
            }
    }

    /// <summary>
    /// Prevents system sleep while the application is running on Windows.
    /// </summary>
    private static void EnableSleepPrevention()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        _ = SetThreadExecutionState(EsContinuous | EsSystemRequired);
    }

    /// <summary>
    /// Restores default system sleep behavior on Windows.
    /// </summary>
    private static void DisableSleepPrevention()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        _ = SetThreadExecutionState(EsContinuous);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private void DisableAvaloniaDataAnnotationValidation()
    {
    }
    
    private void ConfigureServices(IServiceCollection services)
    {
        // Logging: the file provider honours the persisted EnableLogging/LogLevel live.
        var startupSettings = new SettingsService();
        services.AddLogging(config =>
        {
            config.SetMinimumLevel(LogLevel.Trace);
            config.AddProvider(new DiskChecker.Application.Logging.FileLoggerProvider(
                startupSettings.LogDirectory,
                () => startupSettings.LoggingEnabled,
                () => startupSettings.LogLevelName));
        });

        // Core services
        services.AddCoreServices();
        services.AddSingleton<DatabaseStartupService>();
        services.AddSingleton<DiskChecker.Core.Interfaces.ISecretProtector,
            DiskChecker.Infrastructure.Security.SystemSecretProtector>();

        // Select exactly one DB at startup. Editing the setting while the app is
        // running must not redirect newly-created DbContext scopes to another DB.
        var activeDatabase = startupSettings.GetDatabaseStorageSettingsAsync().GetAwaiter().GetResult();
        services.AddSingleton(startupSettings);
        services.AddDbContext<DiskCheckerDbContext>(options =>
            DatabaseProviderConfiguration.Configure(options, activeDatabase));

        // Application services
        // HistoryService depends on DbContext (scoped). Register the concrete service as scoped
        // and expose it via the UI-facing IHistoryService interface using a factory to avoid
        // requiring the application service to implement the UI interface directly.
        services.AddScoped<DiskChecker.Application.Services.HistoryService>();
        services.AddScoped<DiskChecker.Application.Services.TestHistoryService>();
        services.AddScoped<IHistoryService, HistoryServiceAdapter>();
        // Registered above as the single startup settings instance.
        services.AddScoped<SmartCheckService>();
        services.AddScoped<DiskCardTestService>();
        services.AddScoped<LongTestRecoveryReconciler>();
        services.AddScoped<EmailSettingsService>();
        services.AddScoped<IEmailSettingsService, EmailSettingsService>();
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddScoped<TestCompletionNotificationService>();
        
        // Certificate services
        services.AddScoped<CertificateExportService>();
        
        // Infrastructure and application surface test components
        services.AddSingleton<DiskChecker.Infrastructure.Hardware.SurfaceTestExecutorFactory>();
        services.AddScoped<SurfaceTestPersistenceService>();
        services.AddScoped<SafeDestructiveResultPersistenceService>();
        services.AddScoped<ISurfaceTestService, SurfaceTestService>();
        // Register analysis/reporting components
        services.AddSingleton<TestReportAnalysisService>(sp =>
            new TestReportAnalysisService(sp.GetService<ILocaleProvider>()));
        services.AddScoped<ITestAnalysisDataService, TestAnalysisDataService>();


        // Seek test components
        services.AddSingleton<ISeekTestExecutor, SeekTestExecutor>();
        services.AddSingleton<SeekTestService>();
        
        // Navigation service
        services.AddSingleton<INavigationService, NavigationService>();
        
        // Dialog service
        services.AddSingleton<IDialogService, DialogService>();
        
        // Backup service
        services.AddSingleton<IBackupService, BackupService>();
        
        // Data export/import service
        services.AddScoped<IDataExportImportService, DataExportImportService>();
        
        // Settings service interface
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<SettingsService>());
        
        // Selected disk service for sharing between views
        services.AddSingleton<ISelectedDiskService, SelectedDiskService>();
        
        // Disk cache service to avoid reloading disks on navigation
        services.AddSingleton<IDiskCacheService, DiskCacheService>();
        services.AddSingleton<DestructiveTargetGuard>();
        services.AddSingleton<LocaleService>();
        services.AddSingleton<ILocaleProvider>(sp => sp.GetRequiredService<LocaleService>());
        
        // Shared state for full report preview/print
        services.AddSingleton<ReportDocumentState>();

        // Power Management Service for preventing sleep/power-down during tests
        services.AddSingleton<IPowerManagementService, PowerManagementService>();

        // Platform-specific
        // Load configuration (optional appsettings.json) and bind SMART cache options
        // Load simple appsettings.json (optional) to configure SMART cache TTL without
        // pulling in the full Microsoft.Configuration extensions at runtime.
        var ttl = 10;
        try
        {
            var settingsPath = System.IO.Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (System.IO.File.Exists(settingsPath))
            {
                using var fs = System.IO.File.OpenRead(settingsPath);
                using var doc = System.Text.Json.JsonDocument.Parse(fs);
                if (doc.RootElement.TryGetProperty("SmartaCacheOptions", out var section) &&
                    section.TryGetProperty("TtlMinutes", out var ttlProp) && ttlProp.ValueKind == System.Text.Json.JsonValueKind.Number)
                {
                    var v = ttlProp.GetInt32();
                    if (v > 0) ttl = v;
                }
            }
        }
        catch { /* ignore config parse errors, use default */ }

        services.Configure<SmartaCacheOptions>(opt => opt.TtlMinutes = ttl);
        // Fallback default if not configured
        services.PostConfigure<SmartaCacheOptions>(opt => { if (opt.TtlMinutes <= 0) opt.TtlMinutes = 10; });
        
        // Platform-specific SMART provider and disk detection
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            services.AddSingleton<IDiskDetectionService>(sp =>
            {
                var smartaProvider = sp.GetRequiredService<ISmartaProvider>();
                return new LinuxDiskDetectionService(smartaProvider);
            });
            services.AddSingleton<ISmartaProvider>(sp =>
            {
                var provider = new LinuxSmartaProvider(sp.GetService<ILogger<LinuxSmartaProvider>>());
                SmartProviderSettings.ApplyPersisted(provider, sp.GetRequiredService<ISettingsService>());
                return provider;
            });
            services.AddSingleton<IDiskSanitizationService, LinuxDiskSanitizationService>();
        }
        else
        {
            services.AddSingleton<IDiskDetectionService>(sp =>
            {
                var smartaProvider = sp.GetRequiredService<ISmartaProvider>();
                return new DiskDetectionService(smartaProvider);
            });
            services.AddSingleton<ISmartaProvider>(sp =>
            {
                var options = sp.GetService<Microsoft.Extensions.Options.IOptions<SmartaCacheOptions>>()
                    ?? Microsoft.Extensions.Options.Options.Create(new SmartaCacheOptions());
                var provider = new WindowsSmartaProvider(sp.GetService<ILogger<WindowsSmartaProvider>>(), options);
                SmartProviderSettings.ApplyPersisted(provider, sp.GetRequiredService<ISettingsService>());
                return provider;
            });
            services.AddSingleton<IDiskSanitizationService, WindowsDiskSanitizationService>();
        }
        
        // Infrastructure services
        services.AddScoped<DiskCardRepository>();
        services.AddScoped<CertificateGenerator>();
        services.AddScoped<MetricsCollector>();
        services.AddScoped<DiskComparisonService>();
        
        // Interfaces
        services.AddScoped<IDiskCardRepository, DiskCardRepository>();
        services.AddScoped<IDiskComparisonService, DiskComparisonService>();
        services.AddScoped<ICertificateGenerator, CertificateGenerator>();
        services.AddScoped<IMetricsCollector>(provider => provider.GetRequiredService<MetricsCollector>());
        services.AddTransient<IDiskTemperatureMonitor, DiskTemperatureMonitor>();
        
        // View models - existing
        services.AddSingleton<MainWindowViewModel>();
        services.AddTransient<DiskSelectionViewModel>();
        services.AddTransient<SurfaceTestViewModel>();
        services.AddTransient<SmartCheckViewModel>();
        services.AddTransient<AnalysisViewModel>();
        services.AddTransient<ReportViewModel>();
        services.AddTransient<FullReportViewerViewModel>();
        services.AddTransient<HistoryViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<ExportImportViewModel>();
        
        // View models - new
        services.AddTransient<DiskCardsViewModel>();
        services.AddTransient<DiskCardDetailViewModel>();
        services.AddTransient<CertificateViewModel>();
        services.AddTransient<CertificateBrowserViewModel>();
        services.AddTransient<BackupViewModel>();
        services.AddTransient<RestoreViewModel>();
        services.AddTransient<DiskComparisonViewModel>();
        services.AddTransient<SeekTestViewModel>();
        services.AddTransient<AbsoluteDestructiveTestViewModel>();
        services.AddTransient<SafeDestructiveTestViewModel>();
    }
}

