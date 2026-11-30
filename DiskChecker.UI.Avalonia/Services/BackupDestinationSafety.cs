using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Infrastructure.Hardware;

namespace DiskChecker.UI.Avalonia.Services;

public interface IBackupDestinationSafety
{
    Task<bool> IsIndependentAsync(string sourcePath, string root, CancellationToken cancellationToken);
}

/// <summary>Checks real storage topology; unknown or unavailable mappings are rejected.</summary>
public sealed class BackupDestinationSafety : IBackupDestinationSafety
{
    public async Task<bool> IsIndependentAsync(string sourcePath, string root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
            return WindowsBackupVolumeSafety.IsIndependentVolume(sourcePath, WindowsBackupVolumeSafety.GetDiskNumbers(root));

        if (!OperatingSystem.IsLinux())
            return false;

        var start = new ProcessStartInfo("lsblk")
        {
            Arguments = "--json --paths --output NAME,KNAME,PATH,TYPE,FSTYPE,RO,MOUNTPOINTS,MAJ:MIN",
            UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        using var process = Process.Start(start);
        if (process == null)
            return false;

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        await stderr;
        var topology = await stdout;
        return process.ExitCode == 0 &&
            LinuxBackupTargetDiscovery.GetMountPoints(topology, sourcePath).Contains(root, StringComparer.Ordinal);
    }
}
