using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using Microsoft.Win32.SafeHandles;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>Device-scoped Windows USB read recovery; never resets a hub or bus.</summary>
internal static class WindowsUsbReadRecovery
{
    internal sealed record Descriptor(string? Serial, long Capacity, bool IsUsb = true);

    // Query only an already-open handle. This is not a path-based identity.
    internal static Descriptor? QueryDescriptor(SafeFileHandle handle)
    {
        var query = Marshal.AllocHGlobal(12);
        var output = Marshal.AllocHGlobal(1024);
        try
        {
            for (var i = 0; i < 12; i++) Marshal.WriteByte(query, i, 0);
            if (!Win32DiskInterop.DeviceIoControl(handle, Win32DiskInterop.IOCTL_STORAGE_QUERY_PROPERTY,
                    query, 12, output, 1024, out var returned, IntPtr.Zero)
                || returned < 32 || returned > 1024)
                return null;

            var isUsb = Marshal.ReadInt32(output, 28) == Win32DiskInterop.BusTypeUsb;
            string? serial = null;
            var serialOffset = Marshal.ReadInt32(output, 24);
            if (serialOffset >= 32 && serialOffset < (int)returned)
            {
                var bytes = new byte[(int)returned - serialOffset];
                Marshal.Copy(IntPtr.Add(output, serialOffset), bytes, 0, bytes.Length);
                var terminator = Array.IndexOf(bytes, (byte)0);
                if (terminator > 0)
                    serial = Encoding.ASCII.GetString(bytes, 0, terminator).Trim();
            }

            var capacity = Win32DiskInterop.DeviceIoControl(handle, Win32DiskInterop.IOCTL_DISK_GET_LENGTH_INFO,
                IntPtr.Zero, 0, output, 8, out returned, IntPtr.Zero) && returned >= 8
                ? Marshal.ReadInt64(output) : 0;
            return new Descriptor(serial, capacity, isUsb);
        }
        finally
        {
            Marshal.FreeHGlobal(output);
            Marshal.FreeHGlobal(query);
        }
    }

    // The original handle has already been positively identified as USB.
    // Called on a separate cancellable worker, never with a new disk number.
    internal static bool ResetOriginal(SafeFileHandle handle)
        => Win32DiskInterop.DeviceIoControl(handle, Win32DiskInterop.IOCTL_STORAGE_RESET_DEVICE,
            IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

    // Observe the DOS device mapping, not a data read. Absence must actually
    // be observed before a manual reconnect can proceed.
    internal static bool IsOriginalPathPresent(string path)
    {
        const string prefix = @"\\.\PhysicalDrive";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || path.Length <= prefix.Length || !path[prefix.Length..].All(char.IsAsciiDigit))
            throw new InvalidOperationException("USB recovery requires an original physical disk path.");
        var buffer = new char[4096];
        if (Win32DiskInterop.QueryDosDevice(path[4..], buffer, (uint)buffer.Length) != 0)
            return true;
        var error = Marshal.GetLastWin32Error();
        if (error == 2 || error == 3) return false;
        throw new Win32Exception(error, "Unable to observe the original disk mapping.");
    }

    internal static async Task WaitForCycleAsync(Func<bool> isPresent,
        Action<SanitizationRecoveryState> report, TimeSpan interval, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        report(SanitizationRecoveryState.DisconnectUsb);
        while (isPresent())
        {
            await Task.Delay(interval, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        report(SanitizationRecoveryState.ReconnectUsb);
        while (!isPresent())
        {
            await Task.Delay(interval, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
    }
}
