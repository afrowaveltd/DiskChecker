using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>
/// Append-only, disk-backed high-resolution throughput log. Twenty fixed-size
/// records are written per block. The block headers form a small on-disk index:
/// a reader skips blocks outside the requested progress range without loading
/// the full test into RAM. Files are named after the persisted session GUID.
/// </summary>
/// <summary>
/// Point-in-time condition of the disk-backed sanitization telemetry store.
/// Pending files might belong to another live instance; none are deleted.
/// </summary>
public sealed record TelemetryStorageInspection(
    string DirectoryPath,
    bool IsWritable,
    int PendingCount,
    int OlderThanOneDayCount,
    long PendingBytes,
    long? AvailableFreeBytes,
    bool ScanLimitReached,
    string? Failure);

public sealed class DiskTelemetryArchive : IDisposable
{
    private const int Magic = 0x31544344;       // DCT1
    private const int BlockMagic = 0x314B4C42;  // BLK1
    private const int Version = 1;
    private const int BlockCapacity = 20;
    private const int RecordBytes = 42; // ticks, elapsed, percent, bytes, speed, stall, phase
    private const int BlockHeaderBytes = 25;

    private readonly object _gate = new();
    private readonly Stream _stream;
    private readonly BinaryWriter _writer;
    private readonly string _temporaryPath;
    private readonly List<SpeedSample> _pending = new(BlockCapacity);
    private byte _pendingPhase;
    private bool _disposed;
    private bool _faulted;

    public static string ArchiveDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DiskChecker", "Telemetry");

    /// <summary>Current pending binary telemetry path, required for post-crash reconciliation.</summary>
    public string PendingFilePath => _temporaryPath;

    public static string GetSessionPath(Guid sessionGuid) =>
        Path.Combine(ArchiveDirectory, sessionGuid.ToString("N") + ".dat");

    public static bool Exists(Guid sessionGuid) => File.Exists(GetSessionPath(sessionGuid));

    /// <summary>
    /// Verify that the actual telemetry folder accepts a durable small write,
    /// and inventory old pending_*.dat files without altering them. Designed to
    /// run before any long destructive test.
    /// </summary>
    public static TelemetryStorageInspection InspectStorage(
        string? directoryOverride = null, DateTime? utcNow = null)
    {
        var directory = directoryOverride ?? ArchiveDirectory;
        var pending = 0;
        var old = 0;
        long totalBytes = 0;
        long? freeBytes = null;
        const int maxInventory = 10_000;
        var reachedLimit = false;
        var probePath = Path.Combine(directory, ".write_probe_" + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            Directory.CreateDirectory(directory);
            foreach (var name in Directory.EnumerateFiles(directory, "pending_*.dat"))
            {
                if (pending >= maxInventory)
                {
                    reachedLimit = true;
                    break;
                }

                try
                {
                    var info = new FileInfo(name);
                    totalBytes = checked(totalBytes + info.Length);
                    if (info.LastWriteTimeUtc < (utcNow ?? DateTime.UtcNow).AddDays(-1))
                        old++;
                    pending++;
                }
                catch (FileNotFoundException)
                {
                    // Another process may have just committed this archive.
                }
            }

            // On Unix DriveInfo queries the filesystem of the supplied path.
            // Using "/" here would inspect the wrong volume for /home or /mnt.
            var fullDirectory = Path.GetFullPath(directory);
            var root = OperatingSystem.IsWindows() ? Path.GetPathRoot(fullDirectory) : fullDirectory;
            if (!string.IsNullOrWhiteSpace(root))
            {
                var volume = new DriveInfo(root);
                if (volume.IsReady)
                    freeBytes = volume.AvailableFreeSpace;
            }

            // Write and flush to the telemetry volume, not to a system TEMP
            // folder. DeleteOnClose avoids leaving a fake pending archive.
            using (var stream = new FileStream(
                probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.DeleteOnClose))
            {
                stream.Write(new byte[4096]);
                stream.Flush(flushToDisk: true);
            }

            if (freeBytes is < 128L * 1024 * 1024)
                return new(directory, false, pending, old, totalBytes, freeBytes,
                    reachedLimit, "Telemetry volume has less than 128 MiB free.");

            return new(directory, true, pending, old, totalBytes, freeBytes,
                reachedLimit, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            return new(directory, false, pending, old, totalBytes, freeBytes,
                reachedLimit, ex.Message);
        }
        finally
        {
            // Only our own temporary probe can be removed; pending test data
            // and committed session archives are NEVER modified here.
            try
            {
                if (File.Exists(probePath))
                    File.Delete(probePath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Reattach a closed pending binary archive after a verified database commit.
    /// Refuses arbitrary paths, damaged headers, active writers and overwrite.
    /// It NEVER deletes an existing destination or retries physical disk I/O.
    /// </summary>
    public static bool TryRecoverPending(string pendingPath, Guid sessionGuid)
    {
        if(sessionGuid == Guid.Empty || string.IsNullOrWhiteSpace(pendingPath))
            return false;
        var full = Path.GetFullPath(pendingPath);
        var telemetryDir = Path.GetFullPath(ArchiveDirectory);
        if(!string.Equals(Path.GetDirectoryName(full), telemetryDir,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
           !Path.GetFileName(full).StartsWith("pending_", StringComparison.Ordinal) ||
           !full.EndsWith(".dat", StringComparison.Ordinal))
            return false;
        var target = GetSessionPath(sessionGuid);
        if(File.Exists(target)) return !File.Exists(full);
        if(!File.Exists(full)) return false;

        // FileShare.None is intentionally required: never move a still-live
        // writer's pending telemetry, even during another application instance.
        using(var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.None))
        using(var reader = new BinaryReader(stream))
        {
            if(stream.Length < 16 ||
               reader.ReadInt32() != Magic ||
               reader.ReadInt32() != Version ||
               reader.ReadInt32() != BlockCapacity ||
               reader.ReadInt32() != RecordBytes)
                return false;

            // A valid header alone does not prove an interrupted write left
            // a structurally complete archive. Retain damaged pending files.
            while (stream.Position < stream.Length)
            {
                if (stream.Length - stream.Position < BlockHeaderBytes ||
                    reader.ReadInt32() != BlockMagic)
                    return false;
                byte phase = reader.ReadByte();
                int count = reader.ReadInt32();
                double min = reader.ReadDouble();
                double max = reader.ReadDouble();
                if (phase is not (1 or 2) || count < 1 || count > BlockCapacity ||
                    !double.IsFinite(min) || !double.IsFinite(max) || min > max ||
                    stream.Length - stream.Position < count * RecordBytes)
                    return false;
                stream.Seek(count * RecordBytes, SeekOrigin.Current);
            }
        }
        File.Move(full, target, overwrite: false);
        return File.Exists(target);
    }

    public DiskTelemetryArchive() : this(CreatePendingStream()) { }

    private static (string Path, Stream Stream) CreatePendingStream()
    {
        Directory.CreateDirectory(ArchiveDirectory);
        var path = Path.Combine(ArchiveDirectory, "pending_" + Guid.NewGuid().ToString("N") + ".dat");
        return (path, new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 32 * 1024));
    }

    internal DiskTelemetryArchive((string Path, Stream Stream) pending)
    {
        _temporaryPath = pending.Path;
        _stream = pending.Stream;
        _writer = new BinaryWriter(_stream, System.Text.Encoding.UTF8, leaveOpen: true);
        try
        {
            _writer.Write(Magic);
            _writer.Write(Version);
            _writer.Write(BlockCapacity);
            _writer.Write(RecordBytes);
        }
        catch
        {
            try { _stream.Dispose(); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Append(SpeedSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faulted)
                throw new IOException("Telemetry archive has already failed.");
            try
            {
                var phase = EncodePhase(sample.Phase);
                if (_pending.Count > 0 && (phase != _pendingPhase || _pending.Count == BlockCapacity))
                    FlushBlock();

                _pendingPhase = phase;
                _pending.Add(sample);
                if (_pending.Count == BlockCapacity)
                    FlushBlock();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _faulted = true;
                throw;
            }
        }
    }

    public void Complete(Guid sessionGuid)
    {
        if (sessionGuid == Guid.Empty)
            throw new ArgumentException("A persisted session GUID is required.", nameof(sessionGuid));
        Dispose();
        if (_faulted)
            throw new IOException("Incomplete telemetry cannot be published as a completed archive.");
        File.Move(_temporaryPath, GetSessionPath(sessionGuid), overwrite: false);
    }

    private void FlushBlock()
    {
        if (_pending.Count == 0)
            return;

        _writer.Write(BlockMagic);
        _writer.Write(_pendingPhase);
        _writer.Write(_pending.Count);
        _writer.Write(_pending.Min(s => s.ProgressPercent));
        _writer.Write(_pending.Max(s => s.ProgressPercent));
        foreach (var sample in _pending)
        {
            _writer.Write(sample.Timestamp.ToBinary());
            _writer.Write(sample.Elapsed?.TotalMilliseconds ?? double.NaN);
            _writer.Write(sample.ProgressPercent);
            _writer.Write(sample.BytesProcessed);
            _writer.Write(sample.SpeedMBps);
            _writer.Write(sample.IsStalled);
            _writer.Write(_pendingPhase);
        }
        _pending.Clear();
        _writer.Flush();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            // Never retry a possibly half-written block. Close the underlying
            // stream even when the final buffered write fails (e.g. ENOSPC).
            Exception? failure = null;
            try
            {
                if (!_faulted)
                    FlushBlock();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _faulted = true;
                failure = ex;
            }
            finally
            {
                try { _writer.Dispose(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _faulted = true;
                    failure ??= ex;
                }
                finally
                {
                    try { _stream.Dispose(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _faulted = true;
                        failure ??= ex;
                    }
                }
            }
            if (failure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// Query only requested progress blocks. A small extremum-aware buffer
    /// caps returned data while preserving sharp dips and their neighbors.
    /// </summary>
    public static List<TestTelemetrySample> Read(
        Guid sessionGuid, double startPercent = 0, double endPercent = 100,
        int bucketsPerPhase = 4000 / ProgressSpeedSampleBuffer.SamplesPerBucket)
    {
        var path = GetSessionPath(sessionGuid);
        if (!File.Exists(path))
            return new List<TestTelemetrySample>();

        var start = Math.Clamp(Math.Min(startPercent, endPercent), 0d, 100d);
        var end = Math.Clamp(Math.Max(startPercent, endPercent), 0d, 100d);
        // Use the entire bucket budget inside the selected zoom window,
        // rather than allocating only 2% of it when zooming from 25–27%.
        var windowEnd = end > start ? end : Math.Min(100d, start + 1e-9);
        var windowStart = windowEnd > start ? start : Math.Max(0d, end - 1e-9);
        var write = new ProgressSpeedSampleBuffer(bucketsPerPhase, windowStart, windowEnd);
        var read = new ProgressSpeedSampleBuffer(bucketsPerPhase, windowStart, windowEnd);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 32 * 1024);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 16 || reader.ReadInt32() != Magic ||
            reader.ReadInt32() != Version || reader.ReadInt32() != BlockCapacity ||
            reader.ReadInt32() != RecordBytes)
            throw new InvalidDataException("Unknown or damaged DiskChecker telemetry archive.");

        while (stream.Position + BlockHeaderBytes <= stream.Length)
        {
            var marker = reader.ReadInt32();
            if (marker != BlockMagic)
                break;
            var phase = reader.ReadByte();
            var count = reader.ReadInt32();
            var blockMin = reader.ReadDouble();
            var blockMax = reader.ReadDouble();
            if (count < 1 || count > BlockCapacity || stream.Position + count * RecordBytes > stream.Length)
                break; // Interrupted write: ignore the incomplete trailing block.

            if (blockMax < start || blockMin > end)
            {
                stream.Seek(count * RecordBytes, SeekOrigin.Current);
                continue;
            }

            for (var i = 0; i < count; i++)
            {
                var timestamp = DateTime.FromBinary(reader.ReadInt64());
                var elapsed = reader.ReadDouble();
                var percent = reader.ReadDouble();
                var bytes = reader.ReadInt64();
                var speed = reader.ReadDouble();
                var stalled = reader.ReadBoolean();
                var recordPhase = reader.ReadByte();
                if (percent < start || percent > end)
                    continue;

                var sample = new SpeedSample
                {
                    Timestamp = timestamp,
                    Elapsed = double.IsFinite(elapsed) ? TimeSpan.FromMilliseconds(elapsed) : null,
                    ProgressPercent = percent,
                    BytesProcessed = bytes,
                    SpeedMBps = speed,
                    IsStalled = stalled,
                    Phase = recordPhase == 1 ? "Write" : "Read"
                };
                (recordPhase == 1 ? write : read).Add(sample);
            }
        }

        var result = new List<TestTelemetrySample>(write.Count + read.Count);
        AppendPhase(write, TelemetrySamplePhase.Write, result);
        AppendPhase(read, TelemetrySamplePhase.Read, result);
        return result;
    }

    private static void AppendPhase(ProgressSpeedSampleBuffer source,
        TelemetrySamplePhase phase, List<TestTelemetrySample> output)
    {
        for (var i = 0; i < source.Count; i++)
        {
            var s = source.Samples[i];
            output.Add(new TestTelemetrySample
            {
                Phase = phase,
                SequenceIndex = i,
                TimestampUtc = s.Timestamp,
                ElapsedMs = s.Elapsed?.TotalMilliseconds,
                ProgressPercent = s.ProgressPercent,
                BytesProcessed = s.BytesProcessed,
                SpeedMBps = s.SpeedMBps,
                IsStalled = s.IsStalled
            });
        }
    }

    private static byte EncodePhase(string? phase) =>
        string.Equals(phase, "Read", StringComparison.OrdinalIgnoreCase) ? (byte)2 : (byte)1;
}
