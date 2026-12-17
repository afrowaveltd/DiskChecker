using System.Collections.Immutable;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Short lived disk detection cache so navigating between screens does not re-probe
/// every device. Mirrors the desktop <c>DiskCacheService</c> behaviour.
/// </summary>
public interface ITuiDiskCache
{
    Task<IReadOnlyList<CoreDriveInfo>> GetDrivesAsync(bool forceRefresh = false);

    void ClearCache();
}

/// <inheritdoc />
public sealed class TuiDiskCache : ITuiDiskCache
{
    private readonly IDiskDetectionService _diskDetectionService;
    private readonly object _gate = new();
    private readonly TimeSpan _cacheDuration = TimeSpan.FromSeconds(30);
    private IReadOnlyList<CoreDriveInfo>? _cachedDrives;
    private DateTime _cacheTimestamp;
    private Task<IReadOnlyList<CoreDriveInfo>>? _refreshTask;

    public TuiDiskCache(IDiskDetectionService diskDetectionService) =>
        _diskDetectionService = diskDetectionService ?? throw new ArgumentNullException(nameof(diskDetectionService));

    public async Task<IReadOnlyList<CoreDriveInfo>> GetDrivesAsync(bool forceRefresh = false)
    {
        Task<IReadOnlyList<CoreDriveInfo>> refreshTask;
        lock (_gate)
        {
            if (!forceRefresh && _cachedDrives is not null && DateTime.UtcNow - _cacheTimestamp < _cacheDuration)
            {
                return _cachedDrives;
            }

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
            var immutable = drives.ToImmutableList();
            lock (_gate)
            {
                _cachedDrives = immutable;
                _cacheTimestamp = DateTime.UtcNow;
            }

            return immutable;
        }
        finally
        {
            lock (_gate) { _refreshTask = null; }
        }
    }

    public void ClearCache()
    {
        lock (_gate)
        {
            _cachedDrives = null;
            _cacheTimestamp = default;
        }
    }
}
