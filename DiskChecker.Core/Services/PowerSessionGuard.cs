using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.Core.Services;

/// <summary>Outcome of trying to start non-critical power/sleep management for a test.</summary>
public sealed record PowerSessionStartResult(IPowerManagementSession? Session, string? WarningMessage);

/// <summary>
/// Starts and stops power management sessions without allowing an unavailable or failed
/// OS sleep inhibitor to abort a destructive test silently. Failures are returned as a
/// clear, detailed warning so callers can inform the user and continue or cancel consciously.
/// </summary>
public static class PowerSessionGuard
{
    public static async Task<PowerSessionStartResult> TryStartAsync(
        IPowerManagementService service, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        try
        {
            var session = await service.BeginTestSessionAsync(cancellationToken).ConfigureAwait(false);
            if (session == null)
            {
                return new PowerSessionStartResult(null,
                    "Poskytovatel správy napájení nevrátil relaci; uspání zařízení nebylo potvrzeno jako blokované.");
            }

            var warning = string.IsNullOrWhiteSpace(session.WarningMessage) ? null : session.WarningMessage;
            return new PowerSessionStartResult(session, warning);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PowerSessionStartResult(null,
                "Správu napájení se nepodařilo spustit: " + Describe(ex) +
                ". Test může být ovlivněn uspáním zařízení.");
        }
    }

    /// <summary>Restores and disposes a session; never throws to the workflow.</summary>
    public static async Task<string?> TryStopAsync(IPowerManagementSession? session)
    {
        if (session == null) return null;
        var warnings = new List<string>();
        try
        {
            await session.RestoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            warnings.Add("Obnovení nastavení napájení selhalo: " + Describe(ex));
        }
        finally
        {
            try
            {
                session.Dispose();
            }
            catch (Exception ex)
            {
                warnings.Add("Uvolnění relace správy napájení selhalo: " + Describe(ex));
            }
        }

        return warnings.Count == 0 ? null : string.Join("; ", warnings);
    }

    /// <summary>Formats an exception with its type, message and inner causes even when Message is empty.</summary>
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var builder = new StringBuilder();
        var current = exception;
        var depth = 0;
        while (current != null && depth < 5)
        {
            if (depth > 0) builder.Append(" -> ");
            builder.Append(current.GetType().Name);
            if (!string.IsNullOrWhiteSpace(current.Message))
                builder.Append(": ").Append(current.Message.Trim());
            current = current.InnerException;
            depth++;
        }

        return builder.ToString();
    }
}
