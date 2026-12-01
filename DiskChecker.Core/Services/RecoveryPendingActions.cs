using System.IO;

namespace DiskChecker.Core.Services;

/// <summary>Read-only snapshot of recovery files displayed to the user.</summary>
public sealed class RecoveryPendingInventory
{
    internal RecoveryPendingInventory(string recovery, string telemetry,
        IReadOnlyList<LongTestRecoveryEntry> entries, IReadOnlyList<RecoveryFileStamp> files,
        IReadOnlyList<RecoveryFileStamp> deletable, int pendingCount)
    {
        RecoveryDirectory = recovery;
        TelemetryDirectory = telemetry;
        Entries = entries;
        Files = files;
        Deletable = deletable;
        PendingBinaryCount = pendingCount;
    }

    internal string RecoveryDirectory { get; }
    internal string TelemetryDirectory { get; }
    internal IReadOnlyList<LongTestRecoveryEntry> Entries { get; }
    internal IReadOnlyList<RecoveryFileStamp> Files { get; }
    internal IReadOnlyList<RecoveryFileStamp> Deletable { get; }
    public int RecordCount => Entries.Count;
    public int PendingBinaryCount { get; }
    public int DeletableCount => Deletable.Count;
    public int ProtectedCount => RecordCount + PendingBinaryCount - DeletableCount;

    /// <summary>Only unchanged records from the displayed inventory can be imported.</summary>
    public IReadOnlyList<LongTestRecoveryEntry> GetUnchangedEntries() =>
        Entries.Where(e => Files.Any(f => f.Path == e.FilePath && f.IsUnchanged())).ToArray();
}

internal sealed record RecoveryFileStamp(string Path, long Length, DateTime LastWriteUtc)
{
    internal static RecoveryFileStamp? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            return new(path, info.Length, info.LastWriteTimeUtc);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal bool IsUnchanged() => Equals(Read(Path));
}

/// <summary>Result of an explicit discard; skipped files are retained.</summary>
public sealed record RecoveryDiscardResult(int Deleted, int Skipped);

/// <summary>
/// Inventory and explicitly requested deletion of stale recovery artifacts only.
/// Never touches committed telemetry, database rows, backups, PDFs or raw disks.
/// </summary>
public static class RecoveryPendingActions
{
    private const int MaxRecords = 100;
    private const int MaxBinary = 1000;

    public static RecoveryPendingInventory Inspect(string? recoveryDirectory = null, string? telemetryDirectory = null)
    {
        var recovery = Path.GetFullPath(recoveryDirectory ?? LongTestRecoveryJournal.RecoveryDirectory);
        var telemetry = Path.GetFullPath(telemetryDirectory ?? DiskTelemetryArchive.ArchiveDirectory);
        var entries = LongTestRecoveryJournal.Inspect(recovery, MaxRecords);
        var files = new List<RecoveryFileStamp>();
        var deletable = new List<RecoveryFileStamp>();
        var now = DateTime.UtcNow;
        foreach (var entry in entries)
        {
            var stamp = RecoveryFileStamp.Read(entry.FilePath);
            if (stamp == null) continue;
            files.Add(stamp);
            if (entry.ValidationError == null && entry.Snapshot is { } snapshot &&
                snapshot.State is LongTestRecoveryState.Completed or LongTestRecoveryState.Failed or
                    LongTestRecoveryState.Cancelled or LongTestRecoveryState.DatabaseSaved or LongTestRecoveryState.ArtifactsSaved &&
                snapshot.EndedAtUtc.HasValue && snapshot.UpdatedAtUtc <= now.AddMinutes(-2) &&
                stamp.LastWriteUtc <= now.AddMinutes(-2))
                deletable.Add(stamp);
        }

        // Old orphan binary files may be discarded, but not if a running,
        // unreadable, truncated or linked journal may still own them.
        var binary = Directory.Exists(telemetry)
            ? Directory.EnumerateFiles(telemetry, "pending_*.dat").Take(MaxBinary).ToArray()
            : Array.Empty<string>();
        var allReferencesKnown = entries.Count < MaxRecords &&
            entries.All(e => e.ValidationError == null && e.Snapshot != null &&
                e.Snapshot.State != LongTestRecoveryState.Running);
        if (allReferencesKnown)
        {
            var linkedNames = entries.Select(e => Path.GetFileName(e.Snapshot!.PendingTelemetryPath))
                .Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in binary)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (!name.StartsWith("pending_", StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name[8..], "N", out _) ||
                    linkedNames.Contains(Path.GetFileName(path))) continue;
                var stamp = RecoveryFileStamp.Read(path);
                if (stamp != null && stamp.LastWriteUtc <= now.AddDays(-1))
                    deletable.Add(stamp);
            }
        }
        return new(recovery, telemetry, entries, files, deletable, binary.Length);
    }

    /// <summary>
    /// Delete only files in the previously shown, explicitly confirmed inventory
    /// that remain unchanged and eligible on reinspection. Live file handles
    /// and newly appeared records are never discarded.
    /// </summary>
    public static RecoveryDiscardResult Discard(RecoveryPendingInventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var current = Inspect(inventory.RecoveryDirectory, inventory.TelemetryDirectory);
        var deleted = 0;
        foreach (var candidate in inventory.Deletable)
        {
            if (!current.Deletable.Contains(candidate) || !candidate.IsUnchanged()) continue;
            try
            {
                using (var stream = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    if (stream.Length != candidate.Length || !candidate.IsUnchanged()) continue;
                }
                if (!candidate.IsUnchanged()) continue;
                File.Delete(candidate.Path);
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new(deleted, inventory.DeletableCount - deleted);
    }
}
