using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>
/// Shared zero-fill and verification pass for backup/test/restore workflows.
/// The caller must verify the backup and physical target before calling.
/// Never format or partition a source whose original image must be restored.
/// </summary>
public static class SafeSanitizationPass
{
    public static async Task<SanitizationResult> RunAsync(IDiskSanitizationService service,
        string path, long capacity, IProgress<SanitizationProgress>? progress, CancellationToken ct,
        SanitizationTargetIdentity? expectedTarget = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ct.ThrowIfCancellationRequested();
        var result = await service.SanitizeDiskAsync(path, capacity, false, false,
            string.Empty, progress, ct, expectedTarget).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Success || result.ErrorsDetected != 0 ||
            result.BytesWritten != capacity || result.BytesRead != capacity ||
            result.PartitionCreated || result.Formatted)
            throw new IOException(result.ErrorMessage ??
                $"Sanitization was not fully verified: write {result.BytesWritten}/{capacity}, read {result.BytesRead}/{capacity}, errors {result.ErrorsDetected}.");
        return result;
    }
}
