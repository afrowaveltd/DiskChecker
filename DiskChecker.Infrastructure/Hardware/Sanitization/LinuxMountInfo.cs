using System.Text.RegularExpressions;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>
/// Parses Linux mount and swap tables in-process (no shell pipeline). A device is
/// matched only when the source is the whole disk itself or one of its partitions.
/// </summary>
internal static class LinuxMountInfo
{
    private static readonly Regex OctalEscape = new(@"\\([0-7]{3})", RegexOptions.CultureInvariant);

    internal static IReadOnlyList<string> ParseMountedTargets(string? mountInfoContent, string wholeDiskDevicePath)
    {
        var targets = new List<string>();
        if (string.IsNullOrWhiteSpace(mountInfoContent) || string.IsNullOrWhiteSpace(wholeDiskDevicePath))
        {
            return targets;
        }

        var sourcePattern = BuildDeviceSourcePattern(wholeDiskDevicePath);
        foreach (var line in mountInfoContent.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 10)
            {
                continue;
            }

            var separatorIndex = Array.IndexOf(fields, "-");
            if (separatorIndex < 0 || separatorIndex + 2 >= fields.Length)
            {
                continue;
            }

            var mountPoint = UnescapeOctal(fields[4]);
            var source = UnescapeOctal(fields[separatorIndex + 2]);
            if (sourcePattern.IsMatch(source))
            {
                targets.Add(mountPoint);
            }
        }

        return targets.Distinct(StringComparer.Ordinal).ToList();
    }

    internal static IReadOnlyList<string> ParseActiveSwaps(string? swapsContent, string wholeDiskDevicePath)
    {
        var devices = new List<string>();
        if (string.IsNullOrWhiteSpace(swapsContent) || string.IsNullOrWhiteSpace(wholeDiskDevicePath))
        {
            return devices;
        }

        var sourcePattern = BuildDeviceSourcePattern(wholeDiskDevicePath);
        foreach (var line in swapsContent.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || string.Equals(fields[0], "Filename", StringComparison.Ordinal))
            {
                continue;
            }

            var filename = UnescapeOctal(fields[0]);
            if (sourcePattern.IsMatch(filename))
            {
                devices.Add(filename);
            }
        }

        return devices.Distinct(StringComparer.Ordinal).ToList();
    }

    internal static string UnescapeOctal(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains('\\'))
        {
            return value;
        }

        return OctalEscape.Replace(value, match =>
        {
            var code = Convert.ToInt32(match.Groups[1].Value, 8);
            return code is >= 0 and <= char.MaxValue ? ((char)code).ToString() : match.Value;
        });
    }

    private static Regex BuildDeviceSourcePattern(string wholeDiskDevicePath)
    {
        var normalized = wholeDiskDevicePath.TrimEnd('/');
        var escaped = Regex.Escape(normalized);
        return new Regex(
            $"^{escaped}(?:p?[0-9]+)?$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }
}
