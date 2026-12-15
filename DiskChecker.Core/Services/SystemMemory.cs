using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DiskChecker.Core.Services;

/// <summary>Real physical memory detection with a clearly separated conservative fallback.</summary>
public static class SystemMemory
{
    public static long GetTotalPhysicalBytes()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                return GlobalMemoryStatusEx(ref status) ? (long)Math.Min(status.TotalPhysical, long.MaxValue) : 0;
            }

            if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
            {
                return ParseMemInfoTotalBytes(File.ReadAllText("/proc/meminfo"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            return 0;
        }

        return 0;
    }

    /// <summary>Parses the MemTotal line from Linux /proc/meminfo into bytes.</summary>
    public static long ParseMemInfoTotalBytes(string? memInfo)
    {
        if (string.IsNullOrEmpty(memInfo)) return 0;
        var match = Regex.Match(memInfo, @"^MemTotal:\s*(\d+)\s*kB", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
            return 0;
        return kb * 1024L;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
