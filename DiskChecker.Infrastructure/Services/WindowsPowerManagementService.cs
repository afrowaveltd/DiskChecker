using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace DiskChecker.Infrastructure.Services;

/// <summary>
/// Windows implementation of power management. Only suppresses sleep/display-off via
/// <c>SetThreadExecutionState</c> for the lifetime of an active test session; it does not
/// persistently rewrite power schemes or disk timeout settings.
/// </summary>
public class WindowsPowerManagementService : IPowerManagementService
{
    private readonly ILogger<WindowsPowerManagementService>? _logger;

    public WindowsPowerManagementService(ILogger<WindowsPowerManagementService>? logger = null)
    {
        _logger = logger;
    }

    public bool IsAvailable => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public Task<IPowerManagementSession> BeginTestSessionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
        {
            throw new PlatformNotSupportedException("Windows power management is only available on Windows.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IPowerManagementSession>(new WindowsPowerSession(_logger));
    }
}

/// <summary>
/// One test-scoped sleep-prevention session. Optional process-priority boosting is
/// best-effort; failure of sleep prevention yields a non-fatal <see cref="WarningMessage"/>
/// so the destructive workflow can inform the user instead of aborting with a generic error.
/// </summary>
internal sealed class WindowsPowerSession : IPowerManagementSession
{
    internal const uint EsContinuous = 0x80000000;
    internal const uint EsDisplayRequired = 0x00000002;
    internal const uint EsSystemRequired = 0x00000001;

    internal delegate uint SetExecutionStateDelegate(uint flags);

    private readonly ILogger? _logger;
    private readonly SetExecutionStateDelegate _setExecutionState;
    private readonly Func<ProcessPriorityClass?> _readPriority;
    private readonly Action<ProcessPriorityClass> _writePriority;
    private ProcessPriorityClass? _previousPriority;
    private bool _disposed;
    private bool _restoring;
    private bool _sleepPrevented;

    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public bool IsActive { get; private set; }
    public string? WarningMessage { get; private set; }

    public WindowsPowerSession(ILogger? logger = null)
        : this(logger, RealSetExecutionState, ReadCurrentPriority, WriteCurrentPriority)
    {
    }

    internal WindowsPowerSession(
        ILogger? logger,
        SetExecutionStateDelegate setExecutionState,
        Func<ProcessPriorityClass?> readPriority,
        Action<ProcessPriorityClass> writePriority)
    {
        _logger = logger;
        _setExecutionState = setExecutionState ?? throw new ArgumentNullException(nameof(setExecutionState));
        _readPriority = readPriority ?? throw new ArgumentNullException(nameof(readPriority));
        _writePriority = writePriority ?? throw new ArgumentNullException(nameof(writePriority));

        try
        {
            _previousPriority = _readPriority();
            if (_previousPriority.HasValue)
            {
                try
                {
                    _writePriority(ProcessPriorityClass.High);
                    _logger?.LogInformation("[PowerMgmt] Set process priority to High");
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "[PowerMgmt] Failed to set process priority");
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[PowerMgmt] Could not read current process priority");
            _previousPriority = null;
        }

        try
        {
            var previous = _setExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired);
            if (previous == 0)
            {
                var error = Marshal.GetLastWin32Error();
                var message = error != 0
                    ? new Win32Exception(error).Message
                    : "SetThreadExecutionState returned 0";
                WarningMessage =
                    $"Windows sleep prevention failed: {message} (SetThreadExecutionState).";
                if (_logger != null && _logger.IsEnabled(LogLevel.Warning))
                    _logger.LogWarning("[PowerMgmt] {Warning}", WarningMessage);
            }
            else
            {
                _sleepPrevented = true;
                if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation(
                        "[PowerMgmt] Prevented sleep and display off (session {SessionId})", SessionId);
                }
            }
        }
        catch (Exception ex)
        {
            WarningMessage = $"Windows sleep prevention failed: {ex.GetType().Name}: {ex.Message}.";
            _logger?.LogWarning(ex, "[PowerMgmt] Failed to enable sleep prevention");
        }

        IsActive = _sleepPrevented || _previousPriority.HasValue;
    }

    public async Task RestoreAsync()
    {
        if (_disposed || !IsActive || _restoring)
        {
            return;
        }

        _restoring = true;
        try
        {
            await Task.Run(() =>
            {
                if (_sleepPrevented)
                {
                    try
                    {
                        _ = _setExecutionState(EsContinuous);
                        if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                        {
                            _logger.LogInformation(
                                "[PowerMgmt] Restored execution state (session {SessionId})", SessionId);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "[PowerMgmt] Failed to restore execution state");
                    }
                }

                if (_previousPriority.HasValue)
                {
                    try
                    {
                        _writePriority(_previousPriority.Value);
                        if (_logger != null && _logger.IsEnabled(LogLevel.Information))
                        {
                            _logger.LogInformation(
                                "[PowerMgmt] Restored process priority to {Priority}", _previousPriority.Value);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "[PowerMgmt] Failed to restore process priority");
                    }
                }

                _sleepPrevented = false;
                IsActive = false;
            }).ConfigureAwait(false);
        }
        finally
        {
            _restoring = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            RestoreAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[PowerMgmt] Error restoring power settings during dispose");
        }
        finally
        {
            _disposed = true;
        }

        GC.SuppressFinalize(this);
    }

    ~WindowsPowerSession()
    {
        Dispose();
    }

    private static uint RealSetExecutionState(uint flags)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        return SetThreadExecutionState(flags);
    }

    private static ProcessPriorityClass? ReadCurrentPriority()
    {
        using var process = Process.GetCurrentProcess();
        return process.PriorityClass;
    }

    private static void WriteCurrentPriority(ProcessPriorityClass priority)
    {
        using var process = Process.GetCurrentProcess();
        process.PriorityClass = priority;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
