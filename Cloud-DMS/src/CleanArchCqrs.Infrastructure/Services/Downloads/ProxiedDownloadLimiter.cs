using System.Collections.Concurrent;

namespace CleanArchCqrs.Infrastructure.Services.Downloads;

/// <summary>
/// Tracks and limits concurrent proxied (server-streamed) downloads per user and per tenant.
/// Uses ConcurrentDictionary + SemaphoreSlim to allow atomic count checks.
/// </summary>
public sealed class ProxiedDownloadLimiter
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _userSlots = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _tenantSlots = new();

    /// <summary>
    /// Attempts to acquire a download slot for the user and tenant.
    /// Returns a disposable handle that releases the slot on dispose, or null if the limit would be exceeded.
    /// </summary>
    public DownloadSlot? TryAcquire(Guid tenantId, Guid userId, int maxPerUser, int maxPerTenant)
    {
        var userSem = _userSlots.GetOrAdd(userId, _ => new SemaphoreSlim(maxPerUser, maxPerUser));
        var tenantSem = _tenantSlots.GetOrAdd(tenantId, _ => new SemaphoreSlim(maxPerTenant, maxPerTenant));

        bool userAcquired = userSem.Wait(0);
        if (!userAcquired) return null;

        bool tenantAcquired = tenantSem.Wait(0);
        if (!tenantAcquired)
        {
            userSem.Release();
            return null;
        }

        return new DownloadSlot(userSem, tenantSem);
    }

    public sealed class DownloadSlot : IDisposable
    {
        private readonly SemaphoreSlim _user;
        private readonly SemaphoreSlim _tenant;
        private int _disposed;

        internal DownloadSlot(SemaphoreSlim user, SemaphoreSlim tenant)
        {
            _user = user;
            _tenant = tenant;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _user.Release();
                _tenant.Release();
            }
        }
    }
}
