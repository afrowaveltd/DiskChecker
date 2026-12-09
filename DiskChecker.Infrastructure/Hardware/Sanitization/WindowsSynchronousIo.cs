using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DiskChecker.Infrastructure.Hardware.Sanitization;

/// <summary>
/// Cancellation of a synchronous Win32 request is tied to its issuing thread.
/// Keep the thread handle valid only while our worker is inside this operation.
/// Never terminate a thread, and never return while the driver still owns a buffer.
/// </summary>
internal static class WindowsSynchronousIo
{
    internal static async Task<T> RunAsync<T>(Func<T> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gate = new object();
        IntPtr thread = IntPtr.Zero;
        var worker = Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                thread = Win32DiskInterop.OpenThread(Win32DiskInterop.THREAD_TERMINATE,
                    false, Win32DiskInterop.GetCurrentThreadId());
                if (thread == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            try
            {
                ct.ThrowIfCancellationRequested();
                return operation();
            }
            finally
            {
                lock (gate)
                {
                    Win32DiskInterop.CloseHandle(thread);
                    thread = IntPtr.Zero;
                }
            }
        });

        // Cancellation may arrive just before the synchronous system call begins.
        // Repeat until completion; ERROR_NOT_FOUND is not proof of completion.
        while (!worker.IsCompleted)
        {
            if (ct.IsCancellationRequested)
            {
                lock (gate)
                {
                    if (thread != IntPtr.Zero)
                        _ = Win32DiskInterop.CancelSynchronousIo(thread);
                }
            }
            await Task.WhenAny(worker, Task.Delay(100, CancellationToken.None)).ConfigureAwait(false);
        }

        try
        {
            var value = await worker.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return value;
        }
        catch when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }
}
