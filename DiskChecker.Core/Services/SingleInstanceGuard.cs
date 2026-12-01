using System.Threading;

namespace DiskChecker.Core.Services;

/// <summary>
/// Shared machine-wide lock for all DiskChecker front ends. Acquire and
/// dispose on the same thread; the OS releases ownership on process exit.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string ApplicationName = "Afrowave.DiskChecker.SingleInstance.v1";
    private readonly Mutex _mutex;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex) => _mutex = mutex;

    public static SingleInstanceGuard? TryAcquire() => TryAcquire(ApplicationName);

    internal static SingleInstanceGuard? TryAcquire(string name)
    {
        var mutex = new Mutex(false, name, new NamedWaitHandleOptions
        {
            CurrentUserOnly = false,
            CurrentSessionOnly = false
        });
        try
        {
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (acquired) return new SingleInstanceGuard(mutex);
            mutex.Dispose();
            return null;
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mutex.ReleaseMutex(); }
        finally { _mutex.Dispose(); }
    }
}
