using System.Collections.Immutable;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services.Interfaces;

namespace DiskChecker.UI.Avalonia.Services;

public class DiskCacheService : IDiskCacheService
{
    private readonly IDiskDetectionService _diskDetectionService;
    private readonly object _lock = new();
    private IReadOnlyList<CoreDriveInfo>? _cachedDrives;
    private DateTime _cacheTimestamp;
    private readonly TimeSpan _cacheDuration = TimeSpan.FromSeconds(30); // Short cache to detect disk swaps quickly
    private Task<IReadOnlyList<CoreDriveInfo>>? _refreshTask;

    public event EventHandler? CacheInvalidated;

    public DiskCacheService(IDiskDetectionService diskDetectionService)
    {
        _diskDetectionService = diskDetectionService;
    }

    public async Task<IReadOnlyList<CoreDriveInfo>> GetDrivesAsync(bool forceRefresh = false)
    {
        Task<IReadOnlyList<CoreDriveInfo>> refreshTask;
        lock (_lock)
        {
            if (!forceRefresh && _cachedDrives != null && DateTime.UtcNow - _cacheTimestamp < _cacheDuration)
            {
                return _cachedDrives;
            }

            // Single-flight: concurrent callers share one detection request instead of
            // returning an empty list while a refresh is still in progress.
            if (_refreshTask == null || _refreshTask.IsCompleted)
            {
                _refreshTask = RefreshAsync();
            }
            refreshTask = _refreshTask;
        }

        return await refreshTask.ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<CoreDriveInfo>> RefreshAsync()
    {
        try
        {
            var drives = await _diskDetectionService.GetDrivesAsync().ConfigureAwait(false);
            var immutableDrives = drives.ToImmutableList();

            lock (_lock)
            {
                _cachedDrives = immutableDrives;
                _cacheTimestamp = DateTime.UtcNow;
            }

            CacheInvalidated?.Invoke(this, EventArgs.Empty);
            return immutableDrives;
        }
        finally
        {
            lock (_lock)
            {
                _refreshTask = null;
            }
        }
    }

    public void ClearCache()
    {
        lock (_lock)
        {
            _cachedDrives = null;
            _cacheTimestamp = default;
        }
        CacheInvalidated?.Invoke(this, EventArgs.Empty);
    }
}