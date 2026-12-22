using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Starts and stops the OS sleep-prevention session shared by TUI destructive workflows.
/// Failure is non-fatal and surfaced as a clear warning, matching the desktop view models.
/// </summary>
public static class TuiPowerSession
{
    public static async Task<(IPowerManagementSession? Session, string? StatusMessage)> StartAsync(
        TuiContext context,
        CancellationToken cancellationToken,
        Action<string, string>? showWarning = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var service = context.GetService<IPowerManagementService>();
        if (service == null)
            return (null, null);

        var started = await PowerSessionGuard.TryStartAsync(service, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(started.WarningMessage))
        {
            string message = context.L("DestructiveTest.PowerManagementFailed", started.WarningMessage);
            (showWarning ?? context.Dialogs.Warning)(
                context.L("DestructiveTest.PowerManagementWarning"), message);
            return (started.Session, message);
        }

        return (started.Session, started.Session != null
            ? context.L("DestructiveTest.Status.PowerActive")
            : null);
    }

    public static async Task<string?> StopAsync(TuiContext context, IPowerManagementSession? session)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? warning = await PowerSessionGuard.TryStopAsync(session).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(warning)
            ? null
            : context.L("DestructiveTest.Status.PowerRestoreError", warning);
    }
}
