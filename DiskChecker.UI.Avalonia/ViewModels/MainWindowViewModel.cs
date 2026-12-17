using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Core.Services;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiskChecker.Core.Interfaces;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.Services;

namespace DiskChecker.UI.Avalonia.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private readonly LocaleService _localeService;
    private ViewModelBase? _currentContent;
    private INotifyPropertyChanged? _currentContentNotifier;
    private string _statusMessage = string.Empty;
    private string _diskBarcodeQuery = string.Empty;
    private Type? _currentViewModelType;
    
    // System info properties
    private string _osName = string.Empty;
    private string _kernelVersion = "";
    private string _cpuInfo = string.Empty;
    private string _ramInfo = string.Empty;
    private string _runtimeInfo = ".NET 10";
    private string _appVersion = "v1.0.0";
    private bool _isLinux;
    private bool _isWindows;
    
    // Theme properties
    private bool _isDarkTheme;

    public MainWindowViewModel(INavigationService navigationService, ISettingsService settingsService, LocaleService localeService)
        : base(localeService)
    {
        _navigationService = navigationService;
        _settingsService = settingsService;
        _localeService = localeService ?? throw new ArgumentNullException(nameof(localeService));
        _navigationService.Navigated += OnNavigated;
        

        
        // Load theme preference
        _ = LoadThemePreferenceAsync();
        
        // Load available languages
        RefreshAvailableLanguages();
        
        // Load language preference
        _ = LoadLanguagePreferenceAsync();
        
        // Load system information
        LoadSystemInfo();
        
        // Navigate to initial view
        _navigationService.NavigateTo<DiskSelectionViewModel>();
    }
    
    protected override void OnLocaleChanged()
    {
        base.OnLocaleChanged();
        // Refresh language names in the current locale
        RefreshAvailableLanguages();
        OnPropertyChanged(nameof(CurrentLanguageFlag));
    }
    
    private void RefreshAvailableLanguages()
    {
        var selectedCode = _currentLanguageItem?.Code ?? _currentLanguage;
        AvailableLanguages.Clear();
        foreach (var language in _localeService.GetAvailableLanguages())
            AvailableLanguages.Add(LanguageItem.From(language));
        if (AvailableLanguages.Count == 0)
        {
            AvailableLanguages.Add(new LanguageItem { Code = "cs", Name = "Čeština", Flag = "🇨🇿" });
            AvailableLanguages.Add(new LanguageItem { Code = "en", Name = "English", Flag = "🇬🇧" });
        }

        // Keep the selected item pointing at the refreshed instance without re-saving.
        var selected = AvailableLanguages.FirstOrDefault(item =>
            string.Equals(item.Code, selectedCode, StringComparison.OrdinalIgnoreCase));
        if (selected != null)
        {
            _currentLanguageItem = selected;
            OnPropertyChanged(nameof(CurrentLanguageItem));
        }
    }
    
    public ObservableCollection<LanguageItem> AvailableLanguages { get; } = new();
    
    private LanguageItem? _currentLanguageItem;
    public LanguageItem? CurrentLanguageItem
    {
        get => _currentLanguageItem;
        set
        {
            if (value != null && SetProperty(ref _currentLanguageItem, value))
            {
                _localeService.SetLocale(value.Code);
                _ = SaveLanguagePreferenceAsync(value.Code);
                OnPropertyChanged(nameof(CurrentLanguageFlag));
                // Close menu after selection
                IsLanguageMenuOpen = false;
            }
        }
    }
    
    public string CurrentLanguageFlag
    {
        get
        {
            return _currentLanguageItem?.Flag ?? LanguageItem.FlagFor(_currentLanguage);
        }
    }
    
    private string _currentLanguage = "cs";
    
    private bool _isLanguageMenuOpen;
    public bool IsLanguageMenuOpen
    {
        get => _isLanguageMenuOpen;
        set => SetProperty(ref _isLanguageMenuOpen, value);
    }
    
    [RelayCommand]
    private void ToggleLanguageMenu()
    {
        IsLanguageMenuOpen = !IsLanguageMenuOpen;
    }
    
    private async System.Threading.Tasks.Task SaveLanguagePreferenceAsync(string locale)
    {
        await _settingsService.SetLanguageAsync(locale);
    }
    
    private async System.Threading.Tasks.Task LoadThemePreferenceAsync()
    {
        _isDarkTheme = await _settingsService.GetIsDarkThemeAsync();
        ApplyTheme();
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
    }
    
    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                _ = SaveThemePreferenceAsync(value);
                ApplyTheme();
                OnPropertyChanged(nameof(IsLightTheme));
            }
        }
    }
    
    public bool IsLightTheme => !_isDarkTheme;
    
    // Icon opacities for smooth transition
    public double LightIconOpacity => IsDarkTheme ? 0.4 : 1.0;
    public double DarkIconOpacity => IsDarkTheme ? 1.0 : 0.4;
    
    private async System.Threading.Tasks.Task SaveThemePreferenceAsync(bool isDark)
    {
        await _settingsService.SetIsDarkThemeAsync(isDark);
        StatusMessage = isDark ? _localeService.Get("MainWindow.Theme.DarkActivated") : _localeService.Get("MainWindow.Theme.LightActivated");
    }
    
    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !_isDarkTheme;
    }
    
    private void ApplyTheme()
    {
        var app = global::Avalonia.Application.Current;
        if (app != null)
        {
            app.RequestedThemeVariant = _isDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
            
            // Update our custom brush resources dynamically
            UpdateThemeResources(app.Resources, _isDarkTheme);
        }
        OnPropertyChanged(nameof(LightIconOpacity));
        OnPropertyChanged(nameof(DarkIconOpacity));
        OnPropertyChanged(nameof(IsLightTheme));
    }
    
    private void UpdateThemeResources(global::Avalonia.Controls.IResourceDictionary resources, bool isDark)
    {
        // Define light and dark color values
        var colors = isDark ? new Dictionary<string, string>
        {
            // Dark Theme Colors
            ["ThemeBackgroundBrush"] = "#0D1117",
            ["ThemeSecondaryBackgroundBrush"] = "#161B22",
            ["ThemeCardBackgroundBrush"] = "#21262D",
            ["ThemePanelBackgroundBrush"] = "#161B22",
            ["ThemeBorderBrush"] = "#30363D",
            ["ThemeBorderLightBrush"] = "#21262D",
            ["ThemePrimaryBrush"] = "#58A6FF",
            ["ThemePrimaryHoverBrush"] = "#79B8FF",
            ["ThemePrimaryLightBrush"] = "#388BFD20",
            ["ThemeTextPrimaryBrush"] = "#F0F6FC",
            ["ThemeTextSecondaryBrush"] = "#C9D1D9",
            ["ThemeTextMutedBrush"] = "#8B949E",
            ["ThemeNavActiveBrush"] = "#58A6FF",
            ["ThemeNavInactiveTextBrush"] = "#C9D1D9",
            ["ThemeHeaderGradient1"] = "#0D419D",
            ["ThemeHeaderGradient2"] = "#196C2E",
            ["ThemeSuccessBrush"] = "#3FB950",
            ["ThemeWarningBrush"] = "#D29922",
            ["ThemeDangerBrush"] = "#F85149",
            ["ThemeGraphBackgroundBrush"] = "#0A0F18",
        } : new Dictionary<string, string>
        {
            // Light Theme Colors
            ["ThemeBackgroundBrush"] = "#FFFFFF",
            ["ThemeSecondaryBackgroundBrush"] = "#F8F9FA",
            ["ThemeCardBackgroundBrush"] = "#FFFFFF",
            ["ThemePanelBackgroundBrush"] = "#F0F2F5",
            ["ThemeBorderBrush"] = "#DEE2E6",
            ["ThemeBorderLightBrush"] = "#E9ECEF",
            ["ThemePrimaryBrush"] = "#004B93",
            ["ThemePrimaryHoverBrush"] = "#003B7A",
            ["ThemePrimaryLightBrush"] = "#E3F2FD",
            ["ThemeTextPrimaryBrush"] = "#1A1A1A",
            ["ThemeTextSecondaryBrush"] = "#495057",
            ["ThemeTextMutedBrush"] = "#6C757D",
            ["ThemeNavActiveBrush"] = "#004B93",
            ["ThemeNavInactiveTextBrush"] = "#495057",
            ["ThemeHeaderGradient1"] = "#1F6FEB",
            ["ThemeHeaderGradient2"] = "#238636",
            ["ThemeSuccessBrush"] = "#27AE60",
            ["ThemeWarningBrush"] = "#F39C12",
            ["ThemeDangerBrush"] = "#E74C3C",
            ["ThemeGraphBackgroundBrush"] = "#FFFFFF",
        };
        
        foreach (var kvp in colors)
        {
            if (Color.TryParse(kvp.Value, out var color))
            {
                resources[kvp.Key] = new SolidColorBrush(color);
            }
        }
    }

    private async System.Threading.Tasks.Task LoadLanguagePreferenceAsync()
    {
        var lang = await _settingsService.GetLanguageAsync();
        if (!string.IsNullOrEmpty(lang))
        {
            _currentLanguage = lang;
            _localeService.SetLocale(lang);
            // Find matching LanguageItem
            CurrentLanguageItem = AvailableLanguages.FirstOrDefault(li => li.Code == lang);
            OnPropertyChanged(nameof(CurrentLanguageFlag));
        }
    }
    
    private void LoadSystemInfo()
    {
        try
        {
            // Detect OS
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                IsLinux = true;
                IsWindows = false;
                OsName = "Linux";
                
                // Get Linux distribution info
                _ = GetLinuxSystemInfo();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                IsLinux = false;
                IsWindows = true;
                OsName = "Windows";
                
                // Get Windows version
                _ = GetWindowsSystemInfo();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                IsLinux = false;
                IsWindows = false;
                OsName = "macOS";
                KernelVersion = Environment.OSVersion.Version.ToString();
            }
            else
            {
                OsName = RuntimeInformation.OSDescription;
                KernelVersion = RuntimeInformation.FrameworkDescription;
            }
            
            // Get CPU info (works on all platforms)
            CpuInfo = GetCpuInfo();
            
            // Get RAM info
            RamInfo = GetRamInfo();
            
            // Runtime info
            RuntimeInfo = ".NET 10";
            
            // App version
            AppVersion = $"v{GetAppVersion()}";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error loading system info: {ex.Message}");
            OsName = L.Get("Main.UnknownOs");
            KernelVersion = "";
            CpuInfo = "N/A";
            RamInfo = "N/A";
        }
    }
    
    private async System.Threading.Tasks.Task GetLinuxSystemInfo()
    {
        try
        {
            // Get kernel version
            var kernelVersion = await ExecuteCommandAsync("uname", "-r");
            KernelVersion = !string.IsNullOrEmpty(kernelVersion) ? kernelVersion.Trim() : "Linux";
            
            // Get distribution name
            var distroInfo = await ExecuteCommandAsync("cat", "/etc/os-release");
            if (!string.IsNullOrEmpty(distroInfo))
            {
                foreach (var line in distroInfo.Split('\n'))
                {
                    if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                    {
                        var name = line.Substring("PRETTY_NAME=".Length).Trim('"');
                        if (!string.IsNullOrEmpty(name))
                        {
                            OsName = name.Length > 30 ? name.Substring(0, 27) + "..." : name;
                        }
                        break;
                    }
                }
            }
        }
        catch
        {
            KernelVersion = "Linux";
        }
    }
    
    private async System.Threading.Tasks.Task GetWindowsSystemInfo()
    {
        try
        {
            // Get Windows version
            var versionOutput = await ExecuteCommandAsync("powershell", 
                "-NoProfile -Command \"[System.Environment]::OSVersion.Version.ToString()\"");
            
            if (!string.IsNullOrEmpty(versionOutput))
            {
                var version = versionOutput.Trim();
                
                // Try to get friendly name
                var buildNumber = version.Split('.');
                if (buildNumber.Length >= 2)
                {
                    var major = int.Parse(buildNumber[0]);
                    var minor = buildNumber.Length > 1 ? int.Parse(buildNumber[1]) : 0;
                    
                    OsName = major switch
                    {
                        10 => "Windows 10/11",
                        6 => minor switch
                        {
                            3 => "Windows 8.1",
                            2 => "Windows 8",
                            1 => "Windows 7",
                            _ => "Windows"
                        },
                        _ => "Windows"
                    };
                }
                
                KernelVersion = $"Build {version}";
            }
        }
        catch
        {
            OsName = "Windows";
            KernelVersion = "";
        }
    }
    
    private static async System.Threading.Tasks.Task<string?> ExecuteCommandAsync(string command, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = command,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            
            using var process = Process.Start(psi);
            if (process == null) return null;
            
            // Read stdout and stderr concurrently with process exit to avoid pipe deadlock.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            
            var output = await outputTask;
            _ = await errorTask;
            
            return output;
        }
        catch
        {
            return null;
        }
    }
    
    private static string GetCpuInfo()
    {
        try
        {
            var cpuCount = Environment.ProcessorCount;
            var cpuCores = $"{cpuCount} jader";
            
            // Try to get CPU name on Linux
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                try
                {
                    if (System.IO.File.Exists("/proc/cpuinfo"))
                    {
                        var cpuInfo = System.IO.File.ReadAllLines("/proc/cpuinfo");
                        foreach (var line in cpuInfo)
                        {
                            if (line.StartsWith("model name", StringComparison.Ordinal))
                            {
                                var name = line.Split(':')[1].Trim();
                                // Shorten the name if too long
                                if (name.Length > 25)
                                {
                                    name = name.Substring(0, 22) + "...";
                                }
                                return $"{name} ({cpuCores})";
                            }
                        }
                    }
                }
                catch { }
            }
            
            return cpuCores;
        }
        catch
        {
            return "N/A";
        }
    }
    
    private static string GetRamInfo()
    {
        try
        {
            // Use GC to get memory info
            var totalMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            var totalGb = totalMemory / (1024.0 * 1024.0 * 1024.0);
            
            // Try to get system memory on Linux
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                try
                {
                    if (System.IO.File.Exists("/proc/meminfo"))
                    {
                        var memInfo = System.IO.File.ReadAllLines("/proc/meminfo");
                        foreach (var line in memInfo)
                        {
                            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                            {
                                var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 2 && long.TryParse(parts[1], out var memKb))
                                {
                                    var memGb = memKb / (1024.0 * 1024.0);
                                    return $"{memGb:F1} GB RAM";
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            
            return totalGb > 0 ? $"{totalGb:F1} GB RAM" : "N/A";
        }
        catch
        {
            return "N/A";
        }
    }
    
    private static string GetAppVersion()
    {
        try
        {
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            var version = assembly.GetName().Version;
            return version != null ? $"{version.Major}.{version.Minor}.{version.Build}" : "1.0.0";
        }
        catch
        {
            return "1.0.0";
        }
    }

    public ViewModelBase? CurrentContent
    {
        get => _currentContent;
        set => SetProperty(ref _currentContent, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Always-visible entry for keyboard-wedge barcode scanners or typed serials.</summary>
    public string DiskBarcodeQuery
    {
        get => _diskBarcodeQuery;
        set => SetProperty(ref _diskBarcodeQuery, value);
    }

    [RelayCommand]
    private async Task SearchDiskBarcodeAsync()
    {
        if (!GuardNavigation())
            return;
        string code = DiskBarcodeQuery.Trim();
        if (code.Length == 0)
            return;

        try
        {
            var repository = App.GetService<IDiskCardRepository>();
            var selection = App.GetService<ISelectedDiskService>();
            if (repository == null || selection == null)
            {
                StatusMessage = _localeService.Get("DiskBarcode.NotFound");
                return;
            }

            var matches = DiskBarcode.FindMatches(await repository.GetAllAsync(), code);
            if (matches.Count == 0)
            {
                StatusMessage = _localeService.Get("DiskBarcode.NotFound");
                return;
            }
            if (matches.Count != 1)
            {
                StatusMessage = _localeService.Get("DiskBarcode.Ambiguous");
                return;
            }

            var card = matches[0];
            // SelectedDisk setter clears contextual IDs even when set to null.
            // Clear physical selection FIRST, then assign the authoritative card.
            selection.SelectedDisk = null;
            selection.SelectedDiskCardId = card.Id;
            selection.SelectedDiskDisplayName = card.ModelName;
            selection.SelectedTestSessionId = null;
            selection.SelectedCertificateId = null;
            _navigationService.NavigateTo<DiskCardDetailViewModel>();
            DiskBarcodeQuery = string.Empty;
            StatusMessage = $"{card.ModelName} — {card.SerialNumber}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"{_localeService.Get("Common.Error")}: {ex.Message}";
        }
    }
    
    /// <summary>
    /// Operating system name (e.g., "Windows 10", "Ubuntu 22.04").
    /// </summary>
    public string OsName
    {
        get => _osName;
        set => SetProperty(ref _osName, value);
    }
    
    /// <summary>
    /// Kernel version (Linux kernel version or Windows build number).
    /// </summary>
    public string KernelVersion
    {
        get => _kernelVersion;
        set => SetProperty(ref _kernelVersion, value);
    }
    
    /// <summary>
    /// CPU information (model name and core count).
    /// </summary>
    public string CpuInfo
    {
        get => _cpuInfo;
        set => SetProperty(ref _cpuInfo, value);
    }
    
    /// <summary>
    /// RAM information (total memory).
    /// </summary>
    public string RamInfo
    {
        get => _ramInfo;
        set => SetProperty(ref _ramInfo, value);
    }
    
    /// <summary>
    /// Runtime information (.NET version).
    /// </summary>
    public string RuntimeInfo
    {
        get => _runtimeInfo;
        set => SetProperty(ref _runtimeInfo, value);
    }
    
    /// <summary>
    /// Application version string.
    /// </summary>
    public string AppVersion
    {
        get => _appVersion;
        set => SetProperty(ref _appVersion, value);
    }
    
    /// <summary>
    /// Whether the current OS is Linux.
    /// </summary>
    public bool IsLinux
    {
        get => _isLinux;
        set => SetProperty(ref _isLinux, value);
    }
    
    /// <summary>
    /// Whether the current OS is Windows.
    /// </summary>
    public bool IsWindows
    {
        get => _isWindows;
        set => SetProperty(ref _isWindows, value);
    }

    // Properties for active navigation button tracking
    public bool IsOnDiskSelection => _currentViewModelType == typeof(DiskSelectionViewModel);
    public bool IsOnDiskCards => _currentViewModelType == typeof(DiskCardsViewModel);
    public bool IsOnSurfaceTest => _currentViewModelType == typeof(SurfaceTestViewModel);
    public bool IsOnSmartCheck => _currentViewModelType == typeof(SmartCheckViewModel);
    public bool IsOnSeekTest => _currentViewModelType == typeof(SeekTestViewModel);
    public bool IsOnAbsoluteDestructiveTest => _currentViewModelType == typeof(AbsoluteDestructiveTestViewModel);
    public bool IsOnSafeDestructiveTest => _currentViewModelType == typeof(SafeDestructiveTestViewModel);
    public bool IsOnAnalysis => _currentViewModelType == typeof(AnalysisViewModel);
    public bool IsOnDiskComparison => _currentViewModelType == typeof(DiskComparisonViewModel);
    public bool IsOnReport => _currentViewModelType == typeof(ReportViewModel);
    public bool IsOnHistory => _currentViewModelType == typeof(HistoryViewModel);
    public bool IsOnCertificateBrowser => _currentViewModelType == typeof(CertificateBrowserViewModel);
    public bool IsOnBackup => _currentViewModelType == typeof(BackupViewModel);
    public bool IsOnRestore => _currentViewModelType == typeof(RestoreViewModel);
    public bool IsOnSettings => _currentViewModelType == typeof(SettingsViewModel);
    public bool IsOnExportImport => _currentViewModelType == typeof(ExportImportViewModel);

    /// <summary>
    /// Disables top navigation while an operation that owns a disk handle is running.
    /// This prevents leaving a view while a test/backup/restore task continues in the background.
    /// </summary>
    public bool CanNavigateFromCurrentView => !IsNavigationLocked();

    private bool IsNavigationLocked() =>
        CurrentContent is INavigationActivity { IsNavigationBlocked: true };

    /// <summary>Protect active disk operations from accidental window close.</summary>
    internal bool TryClose()
    {
        if (!IsNavigationLocked())
            return true;

        StatusMessage = _localeService.Get("Common.CloseBlocked");
        return false;
    }

    private bool GuardNavigation()
    {
        if (CanNavigateFromCurrentView)
            return true;

        StatusMessage = _localeService.Get("Common.NavigationBlocked");
        return false;
    }

    private void NavigateSafely<TViewModel>(string statusMessage) where TViewModel : ViewModelBase
    {
        if (!GuardNavigation())
            return;

        _navigationService.NavigateTo<TViewModel>();
        StatusMessage = statusMessage;
    }

    [RelayCommand]
    private void NavigateToCertificateBrowser() => NavigateSafely<CertificateBrowserViewModel>(L.Get("Main.Navigating.CertificateBrowser"));

    [RelayCommand]
    private void NavigateToBackup() => NavigateSafely<BackupViewModel>(L.Get("Main.Navigating.Backup"));

    [RelayCommand]
    private void NavigateToRestore() => NavigateSafely<RestoreViewModel>(L.Get("Main.Navigating.Restore"));

    [RelayCommand]
    private void NavigateToDiskSelection() => NavigateSafely<DiskSelectionViewModel>(L.Get("Main.Navigating.DiskSelection"));

    [RelayCommand]
    private void NavigateToDiskCards() => NavigateSafely<DiskCardsViewModel>(L.Get("Main.Navigating.DiskCards"));

    [RelayCommand]
    private void NavigateToSurfaceTest() => NavigateSafely<SurfaceTestViewModel>(L.Get("Main.Navigating.SurfaceTest"));

    [RelayCommand]
    private void NavigateToSmartCheck() => NavigateSafely<SmartCheckViewModel>(L.Get("Main.Navigating.SmartCheck"));

    [RelayCommand]
    private void NavigateToSeekTest() => NavigateSafely<SeekTestViewModel>(L.Get("Main.Navigating.SeekTest"));

    [RelayCommand]
    private void NavigateToAbsoluteDestructiveTest() => NavigateSafely<AbsoluteDestructiveTestViewModel>(L.Get("Main.Navigating.AbsoluteDestructiveTest"));

    [RelayCommand]
    private void NavigateToSafeDestructiveTest() => NavigateSafely<SafeDestructiveTestViewModel>(L.Get("Main.Navigating.SafeDestructiveTest"));

    [RelayCommand]
    private void NavigateToAnalysis() => NavigateSafely<AnalysisViewModel>(L.Get("Main.Navigating.Analysis"));

    [RelayCommand]
    private void NavigateToDiskComparison() => NavigateSafely<DiskComparisonViewModel>(L.Get("Main.Navigating.DiskComparison"));

    [RelayCommand]
    private void NavigateToReport() => NavigateSafely<ReportViewModel>(L.Get("Main.Navigating.Report"));

    [RelayCommand]
    private void NavigateToHistory() => NavigateSafely<HistoryViewModel>(L.Get("Main.Navigating.History"));

    [RelayCommand]
    private void NavigateToSettings() => NavigateSafely<SettingsViewModel>(L.Get("Main.Navigating.Settings"));

    [RelayCommand]
    private void NavigateToExportImport() => NavigateSafely<ExportImportViewModel>(L.Get("Main.Navigating.ExportImport"));

    private void OnNavigated(object? sender, AppNavigationEventArgs e)
    {
        // Close language menu when navigating
        IsLanguageMenuOpen = false;
        
        if (_currentContentNotifier != null)
            _currentContentNotifier.PropertyChanged -= OnCurrentContentPropertyChanged;

        CurrentContent = e.ViewModel;
        _currentContentNotifier = e.ViewModel as INotifyPropertyChanged;
        if (_currentContentNotifier != null)
            _currentContentNotifier.PropertyChanged += OnCurrentContentPropertyChanged;

        _currentViewModelType = e.ViewModel?.GetType();
        
        // Notify all IsOn* properties changed
        OnPropertyChanged(nameof(IsOnDiskSelection));
        OnPropertyChanged(nameof(IsOnDiskCards));
        OnPropertyChanged(nameof(IsOnSurfaceTest));
        OnPropertyChanged(nameof(IsOnSmartCheck));
        OnPropertyChanged(nameof(IsOnSeekTest));
        OnPropertyChanged(nameof(IsOnAbsoluteDestructiveTest));
        OnPropertyChanged(nameof(IsOnSafeDestructiveTest));
        OnPropertyChanged(nameof(IsOnAnalysis));
        OnPropertyChanged(nameof(IsOnDiskComparison));
        OnPropertyChanged(nameof(IsOnReport));
        OnPropertyChanged(nameof(IsOnHistory));
        OnPropertyChanged(nameof(IsOnCertificateBrowser));
        OnPropertyChanged(nameof(IsOnBackup));
        OnPropertyChanged(nameof(IsOnRestore));
        OnPropertyChanged(nameof(IsOnSettings));
        OnPropertyChanged(nameof(IsOnExportImport));
        OnPropertyChanged(nameof(CanNavigateFromCurrentView));
    }

    private void OnCurrentContentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "StatusMessage" && sender is { } source)
        {
            if (source.GetType().GetProperty("StatusMessage")?.GetValue(source) is string message &&
                !string.IsNullOrWhiteSpace(message) &&
                !string.Equals(StatusMessage, message, StringComparison.Ordinal))
            {
                StatusMessage = message;
            }
            return;
        }

        if (e.PropertyName is nameof(SurfaceTestViewModel.IsTesting)
            or nameof(SeekTestViewModel.IsTesting)
            or nameof(AbsoluteDestructiveTestViewModel.IsTesting)
            or nameof(SafeDestructiveTestViewModel.Phase)
            or nameof(BackupViewModel.Phase)
            or nameof(INavigationActivity.IsNavigationBlocked)
            or nameof(RestoreViewModel.Phase))
        {
            OnPropertyChanged(nameof(CanNavigateFromCurrentView));
        }
    }
}

