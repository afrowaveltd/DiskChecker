using System;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.Core.Services;

/// <summary>One sanitization pass, with independent monotonic byte counters.</summary>
public sealed class SanitizationPassCounters(long capacity)
{
    public long Capacity { get; } = Math.Max(0, capacity);
    public long Written { get; private set; }
    public long Read { get; private set; }

    public bool Observe(SanitizationProgress progress)
    {
        var bytes = Math.Clamp(progress.BytesProcessed, 0, Capacity);
        if (progress.IsReadVerifyPhase)
            Read = Math.Max(Read, bytes);
        else if (progress.IsWritePhase)
            Written = Math.Max(Written, bytes);
        else
            return false;
        return true;
    }

    public void ObserveResult(SanitizationResult result)
    {
        Written = Math.Max(Written, Math.Clamp(result.BytesWritten, 0, Capacity));
        Read = Math.Max(Read, Math.Clamp(result.BytesRead, 0, Capacity));
    }
}
