using System.Text.Json;

namespace DiskChecker.Application.Services;

/// <summary>
/// Resolves the whole physical disks backing the root filesystem from the inverse
/// <c>lsblk -J -s</c> device stack (partition, LVM, mdraid, dm-crypt, etc.).
/// Never guesses: an unknown or unsupported stack returns an empty set so the
/// caller can protect every detected drive (fail closed).
/// </summary>
internal static class LinuxSystemDiskResolver
{
    internal static IReadOnlySet<string> ResolveFromInverseLsblkJson(string? json)
    {
        var disks = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return disks;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("blockdevices", out var devices) ||
                devices.ValueKind != JsonValueKind.Array)
            {
                return disks;
            }

            foreach (var device in devices.EnumerateArray())
            {
                CollectDisks(device, disks);
            }
        }
        catch (JsonException)
        {
            disks.Clear();
        }

        return disks;
    }

    private static void CollectDisks(JsonElement node, HashSet<string> disks)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var name = node.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
            ? nameProp.GetString()?.Trim()
            : null;
        var type = node.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
            ? typeProp.GetString()
            : null;

        if (string.Equals(type, "disk", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(name))
        {
            var kernelName = name.StartsWith("/dev/", StringComparison.Ordinal) ? name[5..] : name;
            if (LinuxDiskDetectionService.IsRealWholeBlockDeviceName(kernelName))
            {
                disks.Add(kernelName);
            }
        }

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
            {
                CollectDisks(child, disks);
            }
        }
    }
}
