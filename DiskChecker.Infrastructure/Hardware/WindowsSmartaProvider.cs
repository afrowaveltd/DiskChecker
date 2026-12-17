using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json;
using DiskChecker.Infrastructure.Configuration;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DiskChecker.Infrastructure.Hardware;

/// <summary>
/// SMART data provider for Windows systems using smartctl.
/// Based on LinuxSmartaProvider with Windows-specific paths.
/// </summary>
public class WindowsSmartaProvider : ISmartaProvider, IAdvancedSmartaProvider
{
    /// <inheritdoc />
    public bool LastOperationWasPermissionDenied { get; private set; }
    private readonly ILogger<WindowsSmartaProvider>? _logger;
    private readonly ConcurrentDictionary<string, (SmartaData Data, DateTime Timestamp)> _smartCache = new();
    private readonly ConcurrentDictionary<string, (string Output, DateTime Timestamp)> _jsonCache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _deviceLocks = new();
    private TimeSpan _cacheTtl = TimeSpan.FromMinutes(2); // Short TTL to detect disk swaps quickly
    private TimeSpan _probeTimeout = TimeSpan.FromSeconds(15);
    private long _cacheHits;
    private long _cacheMisses;

    // Static cache for smartctl path - shared across all instances
    private static string? s_cachedSmartctlPath;
    private static readonly object s_pathLock = new();

    // Windows smartctl paths (Cygwin/MSYS builds)
    private static readonly string[] SmartctlPaths = new[]
    {
        @"C:\Program Files\smartmontools\bin\smartctl.exe",
        @"C:\Program Files (x86)\smartmontools\bin\smartctl.exe",
        @"C:\ProgramData\chocolatey\bin\smartctl.exe",
        @"C:\tools\smartmontools\bin\smartctl.exe"
    };

    public WindowsSmartaProvider(ILogger<WindowsSmartaProvider>? logger = null)
    {
        _logger = logger;
    }

    public WindowsSmartaProvider(
        ILogger<WindowsSmartaProvider>? logger,
        IOptions<SmartaCacheOptions> cacheOptions)
    {
        _logger = logger;
        if (cacheOptions?.Value != null)
        {
            _cacheTtl = TimeSpan.FromMinutes(Math.Max(1, cacheOptions.Value.TtlMinutes));
        }
    }

    public Task SetCacheTtlMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        _cacheTtl = TimeSpan.FromMinutes(Math.Max(1, minutes));
        if (_logger != null && _logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("SMART cache TTL set to {Minutes} minutes", minutes);
        }
        return Task.CompletedTask;
    }

    public Task SetProbeTimeoutSecondsAsync(int seconds, CancellationToken cancellationToken = default)
    {
        _probeTimeout = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 600));
        return Task.CompletedTask;
    }

    // Sentinel value for "SMART not available" — cached so we don't retry every call
    private static readonly SmartaData NoSmartSentinel = new()
    {
        DeviceModel = "SMART_NOT_AVAILABLE",
        IsHealthy = false,
        IsSmartAvailable = false,
        IsFromCache = true
    };

    public async Task<SmartaData?> GetSmartaDataAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        if (_logger != null && _logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Getting SMART data for device: {DevicePath}", devicePath);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Check cache first. Negative entries expire quickly so a transient
        // USB bridge timeout does not hide SMART until restart.
        var cacheKey = NormalizeDeviceKey(devicePath);
        if (_smartCache.TryGetValue(cacheKey, out var cached))
        {
            var cachedIsNoSmart = ReferenceEquals(cached.Data, NoSmartSentinel);
            var ttl = cachedIsNoSmart ? TimeSpan.FromSeconds(30) : _cacheTtl;
            if ((DateTime.UtcNow - cached.Timestamp) < ttl)
            {
                Interlocked.Increment(ref _cacheHits);
                if (cachedIsNoSmart)
                    return null;
                cached.Data.IsFromCache = true;
                cached.Data.RetrievedAtUtc = cached.Timestamp;
                return cached.Data;
            }
        }

        Interlocked.Increment(ref _cacheMisses);

        // Use smartctl to get SMART data
        var result = await ExecuteSmartctlForSmartDataAsync(devicePath, cancellationToken);

        if (result != null)
        {
            result.IsFromCache = false;
            result.RetrievedAtUtc = DateTime.UtcNow;
            _smartCache[cacheKey] = (result, DateTime.UtcNow);
        }
        else if (!cancellationToken.IsCancellationRequested && !LastOperationWasPermissionDenied)
        {
            // Short negative cache for devices without SMART support. Never
            // cache cancellations or permission failures.
            _smartCache[cacheKey] = (NoSmartSentinel, DateTime.UtcNow);
        }

        return result;
    }

    public async Task<SmartaData?> GetFreshSmartaDataAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await ExecuteSmartctlForSmartDataAsync(devicePath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result != null)
        {
            result.IsFromCache = false;
            result.RetrievedAtUtc = DateTime.UtcNow;
        }
        // Do not read or populate the shared path-based cache.
        return result;
    }

    public async Task<SmartaData?> GetAdvancedSmartaDataAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        return await GetSmartaDataAsync(devicePath, cancellationToken);
    }

    public async Task<List<SmartaAttributeItem>> GetSmartAttributesAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteSmartctlJsonCachedAsync(devicePath, cancellationToken);
        if (execution == null || string.IsNullOrWhiteSpace(execution.Value.Output))
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
            {
                _logger.LogWarning("GetSmartAttributesAsync: No output from smartctl for {DevicePath}", devicePath);
            }
            return new List<SmartaAttributeItem>();
        }

        return SmartctlJsonParser.ParseAttributes(execution.Value.Output).ToList();
    }

    public async Task<bool> StartSelfTestAsync(string devicePath, SmartaSelfTestType testType, CancellationToken cancellationToken = default)
    {
        var smartTestArgument = testType switch
        {
            SmartaSelfTestType.Quick => "short",
            SmartaSelfTestType.Extended => "long",
            SmartaSelfTestType.Conveyance => "conveyance",
            SmartaSelfTestType.Selective => "selective",
            SmartaSelfTestType.Offline => "offline",
            SmartaSelfTestType.Abort => "abort",
            _ => "short"
        };

        var smartctlPath = FindSmartctlPath();
        if (string.IsNullOrEmpty(smartctlPath))
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError("smartctl not found. Cannot start self-test.");
            }
            return false;
        }

        // Detect device type and adjust arguments
        var deviceType = DetectDeviceType(devicePath);
        var devPath = ConvertToDevicePath(devicePath);
        var args = BuildSmartctlArgs($"-t {smartTestArgument}", devPath, deviceType);
        
        
        var psi = new ProcessStartInfo
        {
            FileName = smartctlPath,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        try
        {
            using var process = Process.Start(psi);
            if (process == null) return false;
            
            // Read output and wait for exit in parallel to avoid deadlock
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            
            var output = await outputTask;
            var error = await errorTask;
            if (_logger != null && _logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("smartctl self-test exit code: {ExitCode}, output: {Output}, error: {Error}", 
                    process.ExitCode, output, error);
            }
            
            // Exit codes: 0 = success, 4 = test already running or some other non-fatal condition
            if (process.ExitCode == 0 || process.ExitCode == 4)
            {
                return true;
            }
            
            // Check if the error indicates NVMe doesn't support the test
            if (error.Contains("Invalid Field in Command", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("Invalid Field in Command", StringComparison.OrdinalIgnoreCase))
            {
                if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                {
                    _logger.LogWarning("NVMe drive does not support this self-test type: {TestType}", smartTestArgument);
                }
                // Try with explicit NVMe device type
                args = BuildSmartctlArgs($"-t {smartTestArgument}", devPath, "nvme");
                psi.Arguments = args;
                
                using var process2 = Process.Start(psi);
                if (process2 == null) return false;
                
                await process2.WaitForExitAsync(cancellationToken);
                return process2.ExitCode == 0 || process2.ExitCode == 4;
            }
            
            return false;
        }
        catch (Exception ex)
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(ex, "Failed to start self-test for {DevicePath}", devicePath);
            }
            return false;
        }
    }
    
    /// <summary>
    /// Convert Windows PhysicalDrive path to smartctl Cygwin/MSYS format
    /// \\.\PhysicalDrive0 -> /dev/sda  (smartctl uses /dev/sdX format in Windows)
    /// Note: smartctl --scan returns /dev/sda, /dev/sdb, etc. on Windows
    /// </summary>
    private static string ConvertToDevicePath(string windowsPath)
    {
        if (string.IsNullOrWhiteSpace(windowsPath))
        {
            return "/dev/pd0";
        }

        if (windowsPath.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase))
        {
            return windowsPath.Trim();
        }

        // For smartctl on Windows, /dev/pdN maps directly to \\.\PhysicalDriveN.
        var match = Regex.Match(windowsPath, @"PHYSICALDRIVE(\d+)", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var physicalDriveNumber))
        {
            return $"/dev/pd{physicalDriveNumber}";
        }

        var digits = new string(windowsPath.Where(char.IsDigit).ToArray());
        if (int.TryParse(digits, out var fallbackNumber))
        {
            return $"/dev/pd{fallbackNumber}";
        }

        return "/dev/pd0";
    }
    
    private static string DetectDeviceType(string devicePath)
    {
        // On Windows, we need to query the device type via smartctl
        // For now, default to "auto" and let smartctl figure it out
        // NVMe detection is done in BuildSmartctlArgs if needed
        if (devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase))
            return "nvme";
        return "auto";
    }
    
    private static string BuildSmartctlArgs(string baseArgs, string devicePath, string deviceType)
    {
        return BuildSmartctlArgsForQuery(baseArgs, devicePath, deviceType);
    }

    public async Task<SmartaSelfTestStatus> GetSelfTestStatusAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteSmartctlJsonCachedAsync(devicePath, cancellationToken);
        if (execution == null || string.IsNullOrWhiteSpace(execution.Value.Output))
        {
            return SmartaSelfTestStatus.Unknown;
        }

        var result = SmartctlJsonParser.Parse(execution.Value.Output);
        var status = result?.CurrentSelfTest?.Status ?? SmartaSelfTestStatus.Unknown;
        return status;
    }

    public async Task<List<SmartaSelfTestEntry>> GetSelfTestLogAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteSmartctlJsonCachedAsync(devicePath, cancellationToken);
        if (execution == null || string.IsNullOrWhiteSpace(execution.Value.Output))
        {
            return new List<SmartaSelfTestEntry>();
        }

        return SmartctlJsonParser.ParseSelfTestLog(execution.Value.Output).ToList();
    }

    /// <inheritdoc />
    public async Task<string?> GetRawSmartctlOutputAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteSmartctlCommandAsync(devicePath, "-a", cancellationToken);
        if (execution == null)
            return null;
        var output = execution.Value.Output ?? string.Empty;
        var error = execution.Value.Error ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(error) && !error.Contains("smartctl", StringComparison.OrdinalIgnoreCase))
            output += "\n\n--- Errors ---\n" + error;
        return output;
    }

    public Task<List<SmartaMaintenanceAction>> GetSupportedMaintenanceActionsAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new List<SmartaMaintenanceAction>());
    }

    public Task<bool> ExecuteMaintenanceActionAsync(string devicePath, SmartaMaintenanceAction action, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(false);
    }

    /// <inheritdoc />
    public async Task<bool> IsSmartSupportedAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var cacheKey = NormalizeDeviceKey(devicePath);

        // Check if we already have a cached "no SMART" sentinel
        if (_smartCache.TryGetValue(cacheKey, out var cached))
        {
            var cachedIsNoSmart = ReferenceEquals(cached.Data, NoSmartSentinel);
            var ttl = cachedIsNoSmart ? TimeSpan.FromSeconds(30) : _cacheTtl;
            if ((DateTime.UtcNow - cached.Timestamp) < ttl)
            {
                if (cachedIsNoSmart)
                    return false;
                return true;
            }
        }

        // Not in cache — use a lightweight probe first to avoid the 15s timeout
        // that can happen with GetSmartaDataAsync on non-SMART devices.
        var supportsSmart = await ProbeSmartSupportLightweightAsync(devicePath, cancellationToken);
        
        if (supportsSmart == false)
        {
            // Cache the "no SMART" result so we don't retry.
            _smartCache[cacheKey] = (NoSmartSentinel, DateTime.UtcNow);
            return false;
        }
        
        if (supportsSmart == null)
        {
            // Lightweight probe timed out or was uncertain.
            // Do NOT cache the result — the device might have been swapped.
            // Try the full scan with a short timeout instead.
            var data = await GetSmartaDataAsync(devicePath, cancellationToken);
            return data != null;
        }
        
        // Lightweight probe says SMART is supported — do full check to populate cache
        var data2 = await GetSmartaDataAsync(devicePath, cancellationToken);
        return data2 != null;
    }

    /// <summary>
    /// Lightweight probe to check if a device supports SMART without doing a full scan.
    /// Uses smartctl -i (info only) which is much faster than smartctl -j -a.
    /// Returns true if SMART appears supported, false if definitely not, null if uncertain.
    /// </summary>
    private async Task<bool?> ProbeSmartSupportLightweightAsync(string devicePath, CancellationToken cancellationToken)
    {
        try
        {
            var smartctlPath = FindSmartctlPath();
            if (string.IsNullOrEmpty(smartctlPath))
                return null;

            var devPath = ConvertToDevicePath(devicePath);

            // Try smartctl -i (info only) with a short timeout
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            var psi = new ProcessStartInfo
            {
                FileName = smartctlPath,
                Arguments = $"-j -i {devPath}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null) return null;

            var outputTask = process.StandardOutput.ReadToEndAsync(linkedCts.Token);
            var errorTask = process.StandardError.ReadToEndAsync(linkedCts.Token);

            try
            {
                await process.WaitForExitAsync(linkedCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            var output = await outputTask;
            var error = await errorTask;

            // Exit code 0 or 1 with valid JSON containing model_name = SMART is supported
            if (process.ExitCode == 0 || process.ExitCode == 1)
            {
                try
                {
                    using var doc = JsonDocument.Parse(output);
                    var root = doc.RootElement;

                    // smartctl tells us directly when the device has no SMART support.
                    // This wins over any model_name, because USB bridges happily answer
                    // -i with a model name while exposing no SMART attributes at all.
                    if (root.TryGetProperty("smart_support", out var smartSupport) &&
                        smartSupport.ValueKind == JsonValueKind.Object &&
                        smartSupport.TryGetProperty("available", out var available) &&
                        available.ValueKind == JsonValueKind.False)
                    {
                        return false;
                    }

                    if (root.TryGetProperty("model_name", out var model) && model.ValueKind == JsonValueKind.String)
                    {
                        var modelStr = model.GetString();
                        if (!string.IsNullOrWhiteSpace(modelStr))
                            return true;
                    }
                    if (root.TryGetProperty("device", out var device) && device.ValueKind == JsonValueKind.Object)
                    {
                        if (device.TryGetProperty("model_name", out var devModel) && devModel.ValueKind == JsonValueKind.String)
                        {
                            var modelStr = devModel.GetString();
                            if (!string.IsNullOrWhiteSpace(modelStr))
                                return true;
                        }
                        if (device.TryGetProperty("type", out var devType) && devType.ValueKind == JsonValueKind.String)
                        {
                            var typeStr = devType.GetString();
                            if (typeStr?.Equals("nvme", StringComparison.OrdinalIgnoreCase) == true)
                                return true;
                        }
                    }
                }
                catch
                {
                    // JSON parse failed — uncertain
                }
            }

            // Exit code >= 2 with no model info = device doesn't support SMART
            if (process.ExitCode >= 2)
            {
                try
                {
                    using var doc = JsonDocument.Parse(output);
                    var root = doc.RootElement;
                    
                    bool hasModel = false;
                    if (root.TryGetProperty("model_name", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()))
                        hasModel = true;
                    if (root.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.Object &&
                        d.TryGetProperty("model_name", out var dm) && dm.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dm.GetString()))
                        hasModel = true;

                    if (!hasModel)
                        return false;
                }
                catch
                {
                    return false;
                }
            }

            return null; // Uncertain — caller should do full check
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public Task ClearSmartCacheAsync(CancellationToken cancellationToken = default)
    {
        _smartCache.Clear();
        _jsonCache.Clear();
        return Task.CompletedTask;
    }

    public Task RemoveSmartCacheForDeviceAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var key = NormalizeDeviceKey(devicePath);
        _smartCache.TryRemove(key, out _);
        _jsonCache.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task RemoveSmartCacheForSerialAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serialNumber)) return Task.CompletedTask;
        var key = NormalizeDeviceKey("SN:" + serialNumber);
        _smartCache.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<(int Hits, int Misses, int Items)> GetSmartCacheStatsAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult((Interlocked.Read(ref _cacheHits).CompareTo(0) >= 0 ? (int)Interlocked.Read(ref _cacheHits) : 0,
            Interlocked.Read(ref _cacheMisses).CompareTo(0) >= 0 ? (int)Interlocked.Read(ref _cacheMisses) : 0,
            _smartCache.Count));
    }

    public async Task<bool> IsDriveValidAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var drives = await ListDrivesAsync(cancellationToken);
        return drives.Any(d => d.Equals(devicePath, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<List<string>> ListDrivesAsync(CancellationToken cancellationToken = default)
    {
        var drives = new List<string>();

        var smartctlPath = await FindSmartctlPathAsync();
        
        if (!string.IsNullOrEmpty(smartctlPath))
        {
            try
            {
                // Use smartctl --scan for Windows
                var psi = new ProcessStartInfo
                {
                    FileName = smartctlPath,
                    Arguments = "--scan",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process == null) return drives;

                var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);

                // Parse output: /dev/pd0 -d ata # /dev/pd0, ATA device
                var lines = output.Split('\n');
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    // Extract device path
                    var parts = trimmed.Split(' ', '\t');
                    if (parts.Length > 0 && parts[0].StartsWith("/dev/", StringComparison.Ordinal))
                    {
                        drives.Add(parts[0]);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_logger != null && _logger.IsEnabled(LogLevel.Error))
                {
                    _logger.LogError(ex, "Failed to list drives via smartctl --scan");
                }
            }
        }

        // Fallback: Use WMI via PowerShell
        if (drives.Count == 0)
        {
            try
            {
                var tempScriptPath = Path.Combine(Path.GetTempPath(), $"list_drives_{Guid.NewGuid():N}.ps1");
                var script = @"Get-CimInstance Win32_DiskDrive | ForEach-Object { $_.DeviceID }";
                await File.WriteAllTextAsync(tempScriptPath, script, cancellationToken);
                
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tempScriptPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process != null)
                {
                    var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
                    await process.WaitForExitAsync(cancellationToken);
                    
                    foreach (var line in output.Split('\n'))
                    {
                        var trimmed = line.Trim();
                        if (!string.IsNullOrEmpty(trimmed))
                        {
                            drives.Add(trimmed);
                        }
                    }
                }
                
                try { if (File.Exists(tempScriptPath)) File.Delete(tempScriptPath); } catch { }
            }
            catch (Exception innerEx)
            {
                if (_logger != null && _logger.IsEnabled(LogLevel.Error))
                {
                    _logger.LogError(innerEx, "Failed to list drives via WMI");
                }
            }
        }

        return drives;
    }

    public async Task<string> GetDependencyInstructionsAsync(CancellationToken cancellationToken = default)
    {
        if (FindSmartctlPath() != null) return string.Empty;
        return "Nainstalujte: winget install smartmontools";
    }

    public Task<bool> TryInstallDependenciesAsync(CancellationToken cancellationToken = default)
    {
        // Cannot reliably auto-install on Windows without admin rights
        // Just return true if smartctl is already available
        return Task.FromResult(IsSmartctlAvailable());
    }

    public async Task<int?> GetTemperatureOnlyAsync(string devicePath, CancellationToken cancellationToken = default)
    {
        var data = await GetSmartaDataAsync(devicePath, cancellationToken);
        return data?.Temperature > 0 ? data.Temperature : null;
    }

    private async Task<SmartaData?> ExecuteSmartctlForSmartDataAsync(string devicePath, CancellationToken cancellationToken)
    {
        try
        {
            var execution = await ExecuteSmartctlCommandAsync(devicePath, "-j -a", cancellationToken);
            
            
            if (execution == null)
            {
                return null;
            }
            
            
            if (execution.Value.ExitCode != 0 && execution.Value.ExitCode != 1)
            {
                if (execution.Value.ExitCode >= 2)
                {
                }
            }
            
            if (string.IsNullOrWhiteSpace(execution.Value.Output))
            {
                return null;
            }

            var result = SmartctlJsonParser.Parse(execution.Value.Output);
            if (result == null)
            {
                return null;
            }

            // smartctl explicitly reported that the device does not expose SMART at all
            // (USB flash drives, USB-SATA bridges without passthrough, RAID controllers...).
            // There is nothing to grade, so return null; the caller caches NoSmartSentinel
            // and the UI must show N/A instead of a made-up grade.
            if (result.SmartAvailable == false)
            {
                return null;
            }
            
            // CRITICAL FIX: If smartctl exited with error (exit code >= 2) and the parsed
            // model name is empty, the device does NOT support SMART. Return null so that
            // the NoSmartSentinel gets cached and we never try to query this device again.
            // This prevents device contention on non-SMART disks (e.g., USB flash drives)
            // where smartctl hangs or returns garbage, then the sanitization service fails
            // with "device is being used by another process".
            if (execution.Value.ExitCode >= 2 && string.IsNullOrWhiteSpace(result.DeviceModel))
            {
                return null;
            }
            
            return SmartctlJsonParser.ToSmartaData(result);
        }
        catch (Exception ex)
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(ex, "Failed to get SMART data for {DevicePath}", devicePath);
            }
            return null;
        }
    }

    /// <summary>
    /// Device type probes to try when SMART access fails. Max 3 attempts total.
    /// First attempt is always "auto", then specific bridge types.
    /// </summary>
    private static readonly string[] DeviceTypeProbes = { "auto", "nvme", "sat", "scsi", "usbjmicron", "usbprolific" };
    private const int MaxDeviceTypeProbes = 3;

    private async Task<(int ExitCode, string Output, string Error)?> ExecuteSmartctlCommandAsync(string devicePath, string arguments, CancellationToken cancellationToken)
    {
        var key = NormalizeDeviceKey(devicePath);
        var gate = _deviceLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var result = await ExecuteSmartctlCommandCoreAsync(devicePath, arguments, cancellationToken);
            if (arguments == "-j -a" && result is { } value && !string.IsNullOrWhiteSpace(value.Output))
                _jsonCache[key] = (value.Output, DateTime.UtcNow);
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(int ExitCode, string Output, string Error)?> ExecuteSmartctlJsonCachedAsync(string devicePath, CancellationToken cancellationToken)
    {
        var key = NormalizeDeviceKey(devicePath);
        if (_jsonCache.TryGetValue(key, out var cached) && (DateTime.UtcNow - cached.Timestamp) < _cacheTtl)
            return (0, cached.Output, string.Empty);
        return await ExecuteSmartctlCommandAsync(devicePath, "-j -a", cancellationToken);
    }

    private async Task<(int ExitCode, string Output, string Error)?> ExecuteSmartctlCommandCoreAsync(string devicePath, string arguments, CancellationToken cancellationToken)
    {
        try
        {
            // Find smartctl path
            var smartctlPath = FindSmartctlPath();
            if (string.IsNullOrEmpty(smartctlPath))
            {
                if (_logger != null && _logger.IsEnabled(LogLevel.Error))
                {
                    _logger.LogError("smartctl is not available. Please install smartmontools.");
                }
                return null;
            }

            // Convert Windows path to Cygwin/MSYS format
            var devPath = ConvertToDevicePath(devicePath);
            
            // Try multiple device types (max 3 probes)
            for (int probeIndex = 0; probeIndex < Math.Min(DeviceTypeProbes.Length, MaxDeviceTypeProbes); probeIndex++)
            {
                var deviceType = DeviceTypeProbes[probeIndex];
                var args = BuildSmartctlArgsForQuery(arguments, devPath, deviceType);
                
                if (probeIndex > 0 && _logger != null && _logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("SMART retry {Attempt}/{Max}: trying device type '{DeviceType}' for {DevicePath}",
                        probeIndex + 1, MaxDeviceTypeProbes, deviceType, devicePath);
                }
                
                var psi = new ProcessStartInfo
                {
                    FileName = smartctlPath,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    continue;
                }

                // Read output and wait for exit in parallel to avoid deadlock
                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                
                // Use a shorter timeout for retries
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(probeIndex == 0
                    ? _probeTimeout
                    : TimeSpan.FromSeconds(Math.Min(8, _probeTimeout.TotalSeconds)));
                
                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    if (_logger != null && _logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.LogDebug("smartctl timeout for device type '{DeviceType}' on {DevicePath}", deviceType, devicePath);
                    }
                    continue;
                }
                
                var output = await outputTask;
                var error = await errorTask;

                if (_logger != null && _logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("smartctl {Args} exit code: {ExitCode}", args, process.ExitCode);
                }
                
                // Success: exit code 0 or 1 (1 = SMART warnings but data available)
                if (process.ExitCode == 0 || process.ExitCode == 1)
                {
                    return (process.ExitCode, output, error);
                }
                
                // If we got some output even with error code, it might be usable
                if (!string.IsNullOrWhiteSpace(output) && output.Contains("smartctl", StringComparison.OrdinalIgnoreCase))
                {
                    // Check if output contains actual SMART data despite non-zero exit code
                    if (output.Contains("SMART", StringComparison.OrdinalIgnoreCase) || 
                        output.Contains("Device Model", StringComparison.OrdinalIgnoreCase) ||
                        output.Contains("User Capacity", StringComparison.OrdinalIgnoreCase))
                    {
                        return (process.ExitCode, output, error);
                    }
                }
                
                // If this was the last probe, return whatever we got
                if (probeIndex >= Math.Min(DeviceTypeProbes.Length, MaxDeviceTypeProbes) - 1)
                {
                    return (process.ExitCode, output, error);
                }
                
                // Brief delay before next probe
                await Task.Delay(300, cancellationToken);
            }
            
            return null;
        }
        catch (Exception ex)
        {
            if (_logger != null && _logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(ex, "Failed to execute smartctl for {DevicePath}", devicePath);
            }
            return null;
        }
    }
    
    private static string BuildSmartctlArgsForQuery(string baseArgs, string devicePath, string deviceType)
    {
        if (string.IsNullOrWhiteSpace(deviceType) || deviceType.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseArgs} {devicePath}";
        }

        return $"-d {deviceType} {baseArgs} {devicePath}";
    }

    private static string? FindSmartctlPath()
    {
        // Check static cache first
        lock (s_pathLock)
        {
            if (s_cachedSmartctlPath != null && File.Exists(s_cachedSmartctlPath))
                return s_cachedSmartctlPath;
        }

        // Check known paths
        foreach (var path in SmartctlPaths)
        {
            if (File.Exists(path))
            {
                lock (s_pathLock)
                {
                    s_cachedSmartctlPath = path;
                }
                return path;
            }
        }

        var pathFromEnvironment = FindSmartctlPathInPath();
        if (!string.IsNullOrEmpty(pathFromEnvironment))
        {
            return pathFromEnvironment;
        }

        return null;
    }

    private static async Task<string?> FindSmartctlPathAsync()
    {
        // Check static cache first
        lock (s_pathLock)
        {
            if (s_cachedSmartctlPath != null && File.Exists(s_cachedSmartctlPath))
                return s_cachedSmartctlPath;
        }

        // Check known paths synchronously first (faster)
        foreach (var path in SmartctlPaths)
        {
            if (File.Exists(path))
            {
                lock (s_pathLock)
                {
                    s_cachedSmartctlPath = path;
                }
                return path;
            }
        }

        var pathFromEnvironment = FindSmartctlPathInPath();
        if (!string.IsNullOrEmpty(pathFromEnvironment))
        {
            return pathFromEnvironment;
        }

        // Try 'where' command as fallback
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "where",
                Arguments = "smartctl",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null) return null;
            
            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken: default);
            await process.WaitForExitAsync();
            
            if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                var path = output.Trim().Split('\n')[0].Trim();
                if (File.Exists(path))
                {
                    lock (s_pathLock)
                    {
                        s_cachedSmartctlPath = path;
                    }
                    return path;
                }
            }
        }
        catch
        {
            // Ignore errors from 'where'
        }

        return null;
    }

    private static string? FindSmartctlPathInPath()
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable))
        {
            return null;
        }

        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, "smartctl.exe");
                if (File.Exists(candidate))
                {
                    lock (s_pathLock)
                    {
                        s_cachedSmartctlPath = candidate;
                    }
                    return candidate;
                }
            }
            catch
            {
                // Ignore invalid PATH entries.
            }
        }

        return null;
    }

    private static bool IsSmartctlAvailable()
    {
        return FindSmartctlPath() != null;
    }

    private static string NormalizeDeviceKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        return key.Trim().ToLowerInvariant();
    }
}






