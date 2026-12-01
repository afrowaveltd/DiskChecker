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

/// <summary>Saved evidence outside the startup inventory; skipped originals remain.</summary>
public sealed record RecoveryArchiveResult(string DirectoryPath, int Saved, int Skipped);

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
            // Invalid JSON and interrupted runs are also disposable evidence.
            // Only a short grace period protects a possibly active writer.
            var cutoff = entry.Snapshot?.State == LongTestRecoveryState.Running
                ? now.AddMinutes(-10) : now.AddMinutes(-2);
            if (stamp.LastWriteUtc <= cutoff) deletable.Add(stamp);
        }

        var binary = Directory.Exists(telemetry)
            ? Directory.EnumerateFiles(telemetry, "pending_*.dat").Take(MaxBinary).ToArray()
            : Array.Empty<string>();
        // Keep telemetry referenced by a currently protected journal. Stale
        // or damaged evidence must not permanently block explicit cleanup.
        var protectedNames = entries.Where(e => !deletable.Any(f => f.Path == e.FilePath))
            .Select(e => Path.GetFileName(e.Snapshot?.PendingTelemetryPath))
            .Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in binary)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!name.StartsWith("pending_", StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[8..], "N", out _) ||
                protectedNames.Contains(Path.GetFileName(path))) continue;
            var stamp = RecoveryFileStamp.Read(path);
            if (stamp != null && stamp.LastWriteUtc <= now.AddMinutes(-2))
                deletable.Add(stamp);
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

    /// <summary>
    /// Copy the confirmed evidence to a unique folder, flush the copies before
    /// deleting originals, and retain every source whose export fails.
    /// No measurement is inserted into the database.
    /// </summary>
    public static RecoveryArchiveResult Archive(RecoveryPendingInventory inventory, string destinationDirectory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        var destination = Path.GetFullPath(destinationDirectory);
        if (IsInside(destination, inventory.RecoveryDirectory) || IsInside(destination, inventory.TelemetryDirectory))
            throw new ArgumentException("Choose a folder outside DiskChecker recovery and telemetry storage.", nameof(destinationDirectory));

        var current = Inspect(inventory.RecoveryDirectory, inventory.TelemetryDirectory);
        var folder = Path.Combine(destination, "DiskChecker-Recovery-" +
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var saved = 0;
        foreach (var candidate in inventory.Deletable)
        {
            if (!current.Deletable.Contains(candidate) || !candidate.IsUnchanged()) continue;
            var category = string.Equals(Path.GetDirectoryName(candidate.Path), inventory.RecoveryDirectory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && Path.GetFileName(candidate.Path).StartsWith("run_", StringComparison.Ordinal)
                ? "Recovery" : "Telemetry";
            var targetFolder = Path.Combine(folder, category);
            var target = Path.Combine(targetFolder, Path.GetFileName(candidate.Path));
            var copied = false;
            try
            {
                Directory.CreateDirectory(targetFolder);
                using (var source = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    if (source.Length != candidate.Length || !candidate.IsUnchanged()) continue;
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    source.CopyTo(output);
                    output.Flush(flushToDisk: true);
                    if (output.Length != candidate.Length) throw new IOException("Incomplete recovery copy.");
                    copied = true;
                }
                if (!candidate.IsUnchanged()) continue;
                File.Delete(candidate.Path);
                saved++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                if (!copied)
                {
                    try { File.Delete(target); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        return new(folder, saved, inventory.DeletableCount - saved);
    }

    private static bool IsInside(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
