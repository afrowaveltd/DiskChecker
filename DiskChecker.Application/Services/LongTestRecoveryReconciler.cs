using System.Text.Json;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiskChecker.Application.Services;

/// <summary>
/// One bounded, safe startup reconciliation pass. Only explicitly finalized
/// sanitization or absolute destructive result snapshots can be imported into the *existing* database.
/// In-progress/checkpoint-only runs are NEVER restarted or treated as passed.
/// </summary>
public sealed class LongTestRecoveryReconciler
{
    private readonly DiskCheckerDbContext _database;
    private readonly DiskCardTestService _cards;
    private readonly ICertificateGenerator _certificateGenerator;
    private readonly IDiskCardRepository _repository;

    /// <summary>Create an application recovery reconciler for one DI scope.</summary>
    public LongTestRecoveryReconciler(DiskCheckerDbContext database,
        DiskCardTestService cards, ICertificateGenerator certificateGenerator,
        IDiskCardRepository repository)
    {
        _database = database;
        _cards = cards;
        _certificateGenerator = certificateGenerator;
        _repository = repository;
    }

    /// <summary>
    /// Reconcile terminal checkpoint files (at most 100 per pass). A valid
    /// captured success result is necessary, but never sufficient, to infer
    /// a completed test from a progress percent. No physical device is opened.
    /// </summary>
    public async Task<LongTestRecoverySummary> ReconcileAsync(
        string? recoveryDirectoryOverride = null,
        CancellationToken cancellationToken = default)
        => await ReconcileEntriesAsync(LongTestRecoveryJournal.Inspect(recoveryDirectoryOverride, maxFiles: 100),
            recoveryDirectoryOverride == null, false, cancellationToken);

    /// <summary>Import only the unchanged records displayed in the confirmed recovery dialog.</summary>
    public async Task<LongTestRecoverySummary> ReconcileSelectedAsync(
        RecoveryPendingInventory inventory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var entries = inventory.GetUnchangedEntries();
        var summary = await ReconcileEntriesAsync(entries, false, true, cancellationToken);
        var changed = inventory.RecordCount - entries.Count;
        summary.Found += changed;
        summary.Unresolved += changed;
        // Pending binary files with no verified result cannot be imported.
        summary.PendingBinaryArchives = inventory.PendingBinaryCount;
        return summary;
    }

    private async Task<LongTestRecoverySummary> ReconcileEntriesAsync(
        IReadOnlyList<LongTestRecoveryEntry> entries, bool inventoryDefaultBinary, bool exclusiveStartup,
        CancellationToken cancellationToken)
    {
        var summary = new LongTestRecoverySummary();
        foreach(var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            summary.Found++;

            if(entry.Snapshot == null || entry.ValidationError != null)
            {
                summary.Unresolved++;
                continue; // Malformed evidence is never deleted.
            }

            var snapshot = entry.Snapshot;
            if(!IsImportCandidate(snapshot, exclusiveStartup))
            {
                summary.Unresolved++;
                continue;
            }

            try
            {
                var journal = LongTestRecoveryJournal.ReopenCompleted(entry);
                var absolute = snapshot.TestKind == "AbsoluteDestructive";
                var testType = absolute ? TestType.AbsoluteDestructive : TestType.Sanitization;
                var session = await _database.TestSessions.AsNoTracking().AsSplitQuery()
                    .FirstOrDefaultAsync(s => s.SessionId == snapshot.RunId,
                        cancellationToken);

                if(session != null && session.TestType != testType)
                {
                    summary.Unresolved++;
                    continue; // ID collision/inconsistent data, never silently merge.
                }

                if(session == null || absolute)
                {
                    var alreadySaved = session != null;
                    // Reconstruct the historical disk identity from the exact
                    // checkpoint, not by looking up an arbitrary currently
                    // connected PhysicalDriveN or /dev/sdX.
                    var drive = new CoreDriveInfo
                    {
                        Path = snapshot.DevicePath,
                        Name = snapshot.ModelName,
                        Model = snapshot.ModelName,
                        SerialNumber = snapshot.SerialNumber,
                        FirmwareVersion = snapshot.FirmwareVersion,
                        TotalSize = snapshot.DeviceCapacityBytes,
                        BusType = snapshot.BusType,
                        IsRemovable = snapshot.IsRemovable,
                        IsSolidState = snapshot.IsSolidState,
                        IsRotational = snapshot.IsRotational,
                        IsPhysical = true
                    };
                    if (absolute)
                    {
                        // The captured terminal record is authoritative, never
                        // reconstructed from a percentage or an old phase marker.
                        session = await _cards.SaveAbsoluteDestructiveAsync(
                            drive, snapshot.FinalAbsoluteSession!, cancellationToken);
                    }
                    else
                    {
                        var smart = string.IsNullOrWhiteSpace(snapshot.BorrowedSmartProvenance)
                            ? snapshot.SmartBefore : null;
                        var card = await _cards.GetOrCreateCardAsync(drive, smart, cancellationToken);
                        session = await _cards.SaveSanitizationAsync(
                            card, snapshot.FinalSanitizationResult!,
                            snapshot.WriteSamples, snapshot.ReadSamples,
                            snapshot.SmartBefore, snapshot.SmartAfter,
                            snapshot.BorrowedSmartProvenance, snapshot.RunId,
                            cancellationToken);
                    }
                    if (alreadySaved) summary.AlreadyInDatabase++;
                    else summary.Imported++;
                }
                else
                {
                    summary.AlreadyInDatabase++;
                }

                // This explicit state is written only after a DB commit (or an
                // independent exact-GUID lookup above); it does not modify
                // the original physical operation's result.
                journal.MarkDatabaseSaved(snapshot.RunId);

                // Preserve detailed zoom samples. Move only the exact pending
                // telemetry referenced by this journal, never an arbitrary
                // pending_*.dat from a different test or an active writer.
                if(journal.RequiresTelemetryConfirmation &&
                   !DiskTelemetryArchive.Exists(snapshot.RunId))
                {
                    if(!DiskTelemetryArchive.TryRecoverPending(
                        journal.PendingTelemetryPath!, snapshot.RunId))
                    {
                        summary.Unresolved++;
                        continue;
                    }
                }

                int? certId = null;
                string? pdfPath = null;

                if(absolute ? session.Status == TestStatus.Completed : snapshot.FinalSanitizationResult!.Success)
                {
                    var existingCert = await _database.DiskCertificates.AsNoTracking()
                        .FirstOrDefaultAsync(c => c.TestSessionId == session.Id,
                            cancellationToken);
                    if(existingCert != null)
                    {
                        // The old PDF path is not always stored in SQLite.
                        // Do not generate duplicate certificate records/PDFs
                        // or erase evidence without a verified output path.
                        if(snapshot.CertificateId != existingCert.Id ||
                           string.IsNullOrWhiteSpace(snapshot.PdfPath) ||
                           !File.Exists(snapshot.PdfPath))
                        {
                            summary.Unresolved++;
                            continue;
                        }
                        certId = existingCert.Id;
                        pdfPath = snapshot.PdfPath;
                    }
                    else
                    {
                        var savedSession = await _database.TestSessions
                            .AsNoTracking().AsSplitQuery()
                            .Include(s => s.WriteSamples)
                            .Include(s => s.ReadSamples)
                            .FirstAsync(s => s.SessionId == snapshot.RunId,
                                cancellationToken);
                        var savedCard = await _database.DiskCards.AsNoTracking()
                            .FirstAsync(c => c.Id == savedSession.DiskCardId,
                                cancellationToken);
                        var certificate = await _certificateGenerator
                            .GenerateCertificateAsync(savedSession, savedCard);
                        certificate.TestSessionId = savedSession.Id;
                        if (absolute)
                        {
                            // Preserve the measured assessment instead of
                            // silently substituting a later scoring policy.
                            certificate.Grade = savedSession.Grade;
                            certificate.Score = savedSession.Score;
                            certificate.SanitizationPerformed = true;
                            certificate.SanitizationMethod = "Zero-fill + verify (2×)";
                            certificate.Notes = savedSession.Notes;
                        }
                        certificate = await _repository.CreateCertificateAsync(certificate);
                        certId = certificate.Id;
                        pdfPath = await _certificateGenerator.GeneratePdfAsync(certificate);
                        if(!File.Exists(pdfPath))
                            throw new IOException("Certificate PDF was not found after generation.");
                    }
                }

                if(!await _cards.IsRecoveryRunDurableAsync(
                     snapshot.RunId, testType, certId, cancellationToken))
                {
                    summary.Unresolved++;
                    continue;
                }

                journal.MarkArtifactsSaved(certId, pdfPath);
                if(journal.DeleteAfterVerification(id => id == snapshot.RunId))
                    summary.Cleaned++;
                else
                    summary.Unresolved++;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or
                InvalidDataException or JsonException or DbUpdateException or
                InvalidOperationException or ArgumentException or NotSupportedException)
            {
                // A full DB, inaccessible PDF output or an uncertain old
                // checkpoint must NEVER prevent the app from starting, nor
                // cause evidence deletion or an implicit destructive retry.
                summary.Unresolved++;
                summary.LastIssue = ex.Message;
            }
        }
        // Legacy or unassociated high-resolution archives do not contain
        // enough identity data to insert a completed test automatically.
        // Inventory only: warn, never delete or guess a destination session.
        if(inventoryDefaultBinary)
        {
            try
            {
                var folder = DiskTelemetryArchive.ArchiveDirectory;
                if(Directory.Exists(folder))
                {
                    summary.PendingBinaryArchives = Directory
                        .EnumerateFiles(folder, "pending_*.dat").Take(1_000).Count();
                    summary.Unresolved += summary.PendingBinaryArchives;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                summary.Unresolved++;
                summary.LastIssue = ex.Message;
            }
        }
        return summary;
    }

    /// <summary>
    /// A new-format terminal result and a stable serial are required.
    /// The record must have aged at least two minutes to avoid racing
    /// another live DiskChecker instance finishing its own DB writes.
    /// </summary>
    public static bool IsAutomaticImportCandidate(LongTestRecoverySnapshot snapshot) =>
        IsImportCandidate(snapshot, false);

    /// <summary>For explicit startup import while holding the machine-wide instance guard.</summary>
    public static bool IsExclusiveStartupImportCandidate(LongTestRecoverySnapshot snapshot) =>
        IsImportCandidate(snapshot, true);

    private static bool IsImportCandidate(LongTestRecoverySnapshot snapshot, bool exclusiveStartup)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if(snapshot.FormatVersion != 1 ||
           snapshot.RunId == Guid.Empty ||
           snapshot.State == LongTestRecoveryState.Running ||
           snapshot.EndedAtUtc == null ||
           (!exclusiveStartup && snapshot.UpdatedAtUtc > DateTime.UtcNow.AddMinutes(-2)))
            return false;
        if (snapshot.TestKind == "Sanitization")
        {
            if (snapshot.FinalSanitizationResult == null) return false;
        }
        else if (snapshot.TestKind == "AbsoluteDestructive")
        {
            var session = snapshot.FinalAbsoluteSession;
            if (session == null || session.SessionId != snapshot.RunId ||
                session.Id != 0 || session.DiskCard != null ||
                session.TestType != TestType.AbsoluteDestructive ||
                session.StartedAt == default || session.CompletedAt == null ||
                session.Status is not (TestStatus.Completed or TestStatus.Failed))
                return false;
            // Do not import older metadata-only records or malformed phase data.
            try
            {
                var evidence = new DiskCertificate { TestSessionId = session.Id, DiskCardId = session.DiskCardId };
                AbsoluteCertificateDetails.Hydrate(evidence, session);
                if (evidence.AbsoluteDetails is not { First: not null, Second: not null } phases ||
                    phases.Seeks.Count != 3 || phases.Seeks.Any(s => s == null))
                    return false;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }
        else return false;
        var serial = snapshot.SerialNumber?.Trim();
        return !string.IsNullOrWhiteSpace(serial) &&
               serial.Length >= 4 &&
               serial.Any(c => c != '0') &&
               !new[] { "unknown", "n/a", "none", "null", "nosn", "00000000", "to be filled by o.e.m." }
                  .Contains(serial.ToLowerInvariant(), StringComparer.Ordinal);
    }
}

/// <summary>Outcome of one read-safe startup reconciliation scan.</summary>
public sealed class LongTestRecoverySummary
{
    public int Found { get; set; }
    public int Imported { get; set; }
    public int AlreadyInDatabase { get; set; }
    public int Cleaned { get; set; }
    public int Unresolved { get; set; }
    public int PendingBinaryArchives { get; set; }
    public string? LastIssue { get; set; }
}
