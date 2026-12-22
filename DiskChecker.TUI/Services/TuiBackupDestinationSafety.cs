using System.Diagnostics;
using System.Text.Json;
using DiskChecker.Infrastructure.Hardware;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Ensures a backup target volume is backed by storage independent of the source disk.
/// For regular-file sources (offline images, tests, virtual disks) any target is allowed;
/// for physical devices the mapping must be known and must not include the source disk.
/// Unknown or unavailable topology is rejected fail-closed.
/// </summary>
public static class TuiBackupDestinationSafety
{
    /// <summary>True when <paramref name="sourcePath"/> is a raw block device path.</summary>
    public static bool IsBlockDeviceSource(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return false;
        return sourcePath.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase) ||
               sourcePath.StartsWith("/dev/", StringComparison.Ordinal);
    }

    /// <summary>True when <paramref name="root"/> may safely receive a backup of <paramref name="sourcePath"/>.</summary>
    public static bool IsIndependent(string? sourcePath, string root)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(root))
            return false;
        if (!IsBlockDeviceSource(sourcePath))
            return true;
        string volumeRoot = NormalizeVolumeRoot(root);
        if (OperatingSystem.IsWindows())
            return WindowsBackupVolumeSafety.IsIndependentVolume(sourcePath, WindowsBackupVolumeSafety.GetDiskNumbers(volumeRoot));
        if (OperatingSystem.IsLinux())
            return IsIndependentLinux(sourcePath, volumeRoot);
        return false;
    }

    /// <summary>Maps a directory or file path to its containing volume/mount root.</summary>
    public static string NormalizeVolumeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;
        try
        {
            if (OperatingSystem.IsWindows())
                return Path.GetPathRoot(Path.GetFullPath(path)) ?? path;
            string full = Path.GetFullPath(path);
            string best = "/";
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady)
                        continue;
                    string root = drive.RootDirectory.FullName;
                    string candidate = root == "/" ? "/" : root.TrimEnd('/');
                    string normalizedFull = full == "/" ? "/" : full.TrimEnd('/');
                    bool matches = candidate == "/"
                        ? true
                        : normalizedFull.Equals(candidate, StringComparison.Ordinal) ||
                          normalizedFull.StartsWith(candidate + "/", StringComparison.Ordinal);
                    if (matches && candidate.Length > best.Length)
                        best = candidate;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // Skip volumes that vanished during enumeration.
                }
            }
            return best;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    /// <summary>Pure Windows disk-number check, exposed for tests.</summary>
    public static bool IsIndependentForDiskNumbers(string? sourcePath, IReadOnlyCollection<uint>? diskNumbers) =>
        WindowsBackupVolumeSafety.IsIndependentVolume(sourcePath, diskNumbers);

    /// <summary>
    /// Parses <c>lsblk --json</c> topology and returns mount points on disks other than the
    /// source. An unknown source yields an empty list (fail-closed).
    /// </summary>
    public static IReadOnlyList<string> GetIndependentLinuxMountPoints(string lsblkJson, string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(lsblkJson))
            return Array.Empty<string>();
        using var document = JsonDocument.Parse(lsblkJson);
        if (!document.RootElement.TryGetProperty("blockdevices", out var devices) ||
            devices.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        var roots = devices.EnumerateArray().ToArray();
        var sourceRoots = roots.Where(device => ContainsSource(device, sourcePath)).ToArray();
        if (!string.IsNullOrWhiteSpace(sourcePath) && sourceRoots.Length == 0)
            return Array.Empty<string>();

        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in sourceRoots)
            CollectDeviceIds(root, excluded);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var mounts = new List<string>();
        foreach (var device in roots)
        {
            if (Text(device, "type") == "disk")
                Visit(device);
        }
        return mounts;

        void Visit(JsonElement device)
        {
            var type = Text(device, "type");
            var kernelPath = Text(device, "kname");
            if (type is "loop" or "rom" or "ram" ||
                kernelPath.StartsWith("/dev/zram", StringComparison.Ordinal) ||
                kernelPath.StartsWith("/dev/ram", StringComparison.Ordinal))
                return;

            var id = DeviceId(device);
            var fs = Text(device, "fstype");
            if (!excluded.Contains(id) && !ReadOnly(device) &&
                !string.IsNullOrEmpty(fs) &&
                fs is not ("squashfs" or "erofs" or "iso9660" or "udf" or "swap") &&
                device.TryGetProperty("mountpoints", out var points) && points.ValueKind == JsonValueKind.Array)
            {
                var mount = points.EnumerateArray()
                    .Where(point => point.ValueKind == JsonValueKind.String)
                    .Select(point => point.GetString()!)
                    .Where(point => point.StartsWith('/') &&
                                    !point.StartsWith("/snap/", StringComparison.Ordinal) &&
                                    !point.StartsWith("/var/lib/snapd/", StringComparison.Ordinal))
                    .OrderBy(point => point.Length).ThenBy(point => point, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (mount != null && seen.Add(id))
                    mounts.Add(mount);
            }
            foreach (var child in Children(device))
                Visit(child);
        }
    }

    private static bool IsIndependentLinux(string sourcePath, string root)
    {
        try
        {
            var start = new ProcessStartInfo("lsblk")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string arg in new[] { "--json", "--paths", "--output", "NAME,KNAME,PATH,TYPE,FSTYPE,RO,MOUNTPOINTS,MAJ:MIN" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process == null)
                return false;
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return false;
            }
            var stdout = stdoutTask.GetAwaiter().GetResult();
            _ = stderrTask.GetAwaiter().GetResult();
            string normalizedRoot = root == "/" ? "/" : root.TrimEnd('/');
            return process.ExitCode == 0 &&
                   GetIndependentLinuxMountPoints(stdout, sourcePath)
                       .Contains(normalizedRoot, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException)
        {
            return false;
        }
    }

    private static string Text(JsonElement device, string name) =>
        device.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string DeviceId(JsonElement device) =>
        Text(device, "maj:min") is { Length: > 0 } id ? id : Text(device, "path");

    private static bool ReadOnly(JsonElement device) =>
        device.TryGetProperty("ro", out var value) &&
        (value.ValueKind == JsonValueKind.True || value.ToString() == "1");

    private static IEnumerable<JsonElement> Children(JsonElement device) =>
        device.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array
            ? children.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static bool ContainsSource(JsonElement device, string? sourcePath) =>
        !string.IsNullOrEmpty(sourcePath) &&
        (Text(device, "path") == sourcePath || Text(device, "name") == sourcePath ||
         Text(device, "kname") == sourcePath || Children(device).Any(child => ContainsSource(child, sourcePath)));

    private static void CollectDeviceIds(JsonElement device, HashSet<string> ids)
    {
        ids.Add(DeviceId(device));
        foreach (var child in Children(device))
            CollectDeviceIds(child, ids);
    }
}
