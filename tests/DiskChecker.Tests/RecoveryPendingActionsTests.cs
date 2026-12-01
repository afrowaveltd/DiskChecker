using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class RecoveryPendingActionsTests
{
    [Fact]
    public void InspectionIsReadOnlyAndDiscardPreservesRunningRecentAndChangedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "DiskChecker-pending-" + Guid.NewGuid().ToString("N"));
        var recovery = Path.Combine(root, "Recovery");
        Directory.CreateDirectory(recovery);
        try
        {
            var eligible = CreateTerminal(recovery, true);
            var changed = CreateTerminal(recovery, true);
            var recent = CreateTerminal(recovery, false);
            var running = new LongTestRecoveryJournal(Drive(), directoryOverride: recovery);
            var inventory = RecoveryPendingActions.Inspect(recovery, root);
            Assert.Equal(4, inventory.RecordCount);
            Assert.Equal(2, inventory.DeletableCount);
            Assert.True(File.Exists(eligible.FilePath));
            File.SetLastWriteTimeUtc(changed.FilePath, DateTime.UtcNow);
            var result = RecoveryPendingActions.Discard(inventory);
            Assert.Equal(1, result.Deleted);
            Assert.False(File.Exists(eligible.FilePath));
            Assert.True(File.Exists(changed.FilePath));
            Assert.True(File.Exists(recent.FilePath));
            Assert.True(File.Exists(running.FilePath));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DiscardLeavesCommittedTelemetryAndNeverTouchesFilesOutsideInventory()
    {
        var root = Path.Combine(Path.GetTempPath(), "DiskChecker-pending-" + Guid.NewGuid().ToString("N"));
        var recovery = Path.Combine(root, "Recovery");
        Directory.CreateDirectory(recovery);
        try
        {
            var committed = Path.Combine(root, Guid.NewGuid().ToString("N") + ".dat");
            var pending = Path.Combine(root, "pending_" + Guid.NewGuid().ToString("N") + ".dat");
            File.WriteAllText(committed, "committed");
            File.WriteAllText(pending, "orphan");
            File.SetLastWriteTimeUtc(pending, DateTime.UtcNow.AddDays(-2));
            var inventory = RecoveryPendingActions.Inspect(recovery, root);
            Assert.Equal(1, inventory.PendingBinaryCount);
            Assert.Equal(1, inventory.DeletableCount);
            var newlyCreated = Path.Combine(root, "pending_" + Guid.NewGuid().ToString("N") + ".dat");
            File.WriteAllText(newlyCreated, "new");
            Assert.Equal(1, RecoveryPendingActions.Discard(inventory).Deleted);
            Assert.True(File.Exists(committed));
            Assert.False(File.Exists(pending));
            Assert.True(File.Exists(newlyCreated));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DamagedAndStaleInterruptedFilesCanBeArchivedOutsideRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(), "DiskChecker-pending-" + Guid.NewGuid().ToString("N"));
        var recovery = Path.Combine(root, "Recovery");
        var telemetry = Path.Combine(root, "Telemetry");
        var destination = Path.Combine(root, "Saved");
        Directory.CreateDirectory(recovery);
        Directory.CreateDirectory(telemetry);
        Directory.CreateDirectory(destination);
        try
        {
            var damaged = Path.Combine(recovery, "run_" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(damaged, "truncated");
            var interrupted = new LongTestRecoveryJournal(Drive(), directoryOverride: recovery);
            var binary = Path.Combine(telemetry, "pending_" + Guid.NewGuid().ToString("N") + ".dat");
            File.WriteAllText(binary, "raw evidence");
            foreach (var path in new[] { damaged, interrupted.FilePath, binary })
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            var inventory = RecoveryPendingActions.Inspect(recovery, telemetry);
            Assert.Equal(3, inventory.DeletableCount);
            Assert.Throws<ArgumentException>(() => RecoveryPendingActions.Archive(inventory, recovery));
            var result = RecoveryPendingActions.Archive(inventory, destination);
            Assert.Equal(3, result.Saved);
            Assert.Equal(0, result.Skipped);
            Assert.Equal("truncated", File.ReadAllText(Path.Combine(result.DirectoryPath, "Recovery", Path.GetFileName(damaged))));
            Assert.Equal("raw evidence", File.ReadAllText(Path.Combine(result.DirectoryPath, "Telemetry", Path.GetFileName(binary))));
            var remaining = RecoveryPendingActions.Inspect(recovery, telemetry);
            Assert.Equal(0, remaining.RecordCount + remaining.PendingBinaryCount);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ExplicitDiscardCanRemoveDamagedAndInterruptedEvidenceButNotNewFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "DiskChecker-pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var damaged = Path.Combine(root, "run_" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(damaged, "invalid");
            File.SetLastWriteTimeUtc(damaged, DateTime.UtcNow.AddDays(-2));
            var interrupted = new LongTestRecoveryJournal(Drive(), directoryOverride: root);
            File.SetLastWriteTimeUtc(interrupted.FilePath, DateTime.UtcNow.AddDays(-2));
            var active = new LongTestRecoveryJournal(Drive(), directoryOverride: root);
            var inventory = RecoveryPendingActions.Inspect(root, root);
            Assert.Equal(2, inventory.DeletableCount);
            Assert.Equal(2, RecoveryPendingActions.Discard(inventory).Deleted);
            Assert.True(File.Exists(active.FilePath));
            Assert.False(File.Exists(damaged));
            Assert.False(File.Exists(interrupted.FilePath));
        }
        finally { Directory.Delete(root, true); }
    }

    private static CoreDriveInfo Drive() => new()
    {
        Path = "/dev/nonexistent-recovery-dialog", Name = "Synthetic HDD",
        SerialNumber = "DIALOG-FIXTURE", TotalSize = 1000
    };

    private static LongTestRecoveryJournal CreateTerminal(string folder, bool aged)
    {
        var journal = new LongTestRecoveryJournal(Drive(), directoryOverride: folder);
        journal.RecordFailure("Synthetic interruption");
        if (aged)
        {
            var state = JsonSerializer.Deserialize<LongTestRecoverySnapshot>(File.ReadAllText(journal.FilePath))!;
            state.UpdatedAtUtc = DateTime.UtcNow.AddDays(-2);
            state.EndedAtUtc = state.UpdatedAtUtc;
            File.WriteAllText(journal.FilePath, JsonSerializer.Serialize(state));
            File.SetLastWriteTimeUtc(journal.FilePath, state.UpdatedAtUtc);
        }
        return journal;
    }
}
