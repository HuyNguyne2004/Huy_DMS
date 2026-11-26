using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Services;

/// <summary>
/// Triển khai <see cref="IStorageProviderAlertMonitor"/>.
/// Scoped — mỗi request/scope tạo một instance mới.
/// </summary>
public sealed class StorageProviderAlertMonitor(
    IApplicationDbContext db,
    ISystemNotifier notifier,
    ILogger<StorageProviderAlertMonitor> logger) : IStorageProviderAlertMonitor
{
    public async Task ReevaluateAsync(Guid providerId, CancellationToken ct = default)
    {
        var provider = await db.StorageProviders.FindAsync(new object?[] { providerId }, ct);
        if (provider is null) return;

        // Tính promisedUnused = Σ max(0, Granted − Used) cho tất cả QuotaAllocation Tenant trên provider.
        var tenantAllocs = await db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == providerId)
            .Select(a => new { a.GrantedBytes, a.UsedBytes })
            .ToListAsync(ct);

        long promisedUnused = tenantAllocs.Sum(a => Math.Max(0L, a.GrantedBytes - a.UsedBytes));
        long realFree = ProviderCapacity.RealFreeBytes(provider);

        // ── Short check ────────────────────────────────────────────────────────
        var shortNotice = await db.QuotaLockNotices.FirstOrDefaultAsync(
            n => n.SubjectKind == LockSubjectKind.StorageProvider
                 && n.SubjectId == providerId
                 && n.Reason == LockNoticeReason.ProviderShort, ct);

        bool isShort = realFree < promisedUnused;

        if (isShort && shortNotice is null)
        {
            // Tạo notice mới
            var notice = new QuotaLockNotice
            {
                Id = Guid.NewGuid(),
                TenantId = null,
                SubjectKind = LockSubjectKind.StorageProvider,
                SubjectId = providerId,
                Reason = LockNoticeReason.ProviderShort
            };
            db.QuotaLockNotices.Add(notice);
            try
            {
                await db.SaveChangesAsync(ct);
                // Gửi sau khi lưu thành công
                var admins = await GetActiveSystemAdminsAsync(ct);
                if (admins.Count > 0)
                {
                    var (title, content) = QuotaLockMessageBuilder.ProviderShort(provider.Name, realFree, promisedUnused);
                    await notifier.NotifyAsync(admins, title, content, NotificationType.StorageProviderAlert, ct);
                }
            }
            catch (DbUpdateException)
            {
                // Unique conflict: notice đã tồn tại (race condition) — bỏ qua, không gửi
                logger.LogDebug("ProviderShort notice cho {ProviderId} đã tồn tại (race), bỏ qua.", providerId);
            }
        }
        else if (!isShort && shortNotice is not null)
        {
            db.QuotaLockNotices.Remove(shortNotice);
            await db.SaveChangesAsync(ct);
            // Gửi Recovered sau khi lưu thành công
            var admins = await GetActiveSystemAdminsAsync(ct);
            if (admins.Count > 0)
            {
                var (title, content) = QuotaLockMessageBuilder.ProviderRecovered(provider.Name);
                await notifier.NotifyAsync(admins, title, content, NotificationType.StorageProviderAlert, ct);
            }
        }

        // ── Full check (chỉ xử lý kết thúc) ──────────────────────────────────
        var fullNotice = await db.QuotaLockNotices.FirstOrDefaultAsync(
            n => n.SubjectKind == LockSubjectKind.StorageProvider
                 && n.SubjectId == providerId
                 && n.Reason == LockNoticeReason.ProviderFull, ct);

        if (fullNotice is not null && realFree >= ProviderCapacity.FullRecoveryThresholdBytes)
        {
            db.QuotaLockNotices.Remove(fullNotice);
            await db.SaveChangesAsync(ct);
            var admins = await GetActiveSystemAdminsAsync(ct);
            if (admins.Count > 0)
            {
                var (title, content) = QuotaLockMessageBuilder.ProviderRecovered(provider.Name);
                await notifier.NotifyAsync(admins, title, content, NotificationType.StorageProviderAlert, ct);
            }
        }
    }

    public async Task ReportFullAsync(Guid providerId, CancellationToken ct = default)
    {
        var provider = await db.StorageProviders.FindAsync(new object?[] { providerId }, ct);
        if (provider is null) return;

        var existing = await db.QuotaLockNotices.FirstOrDefaultAsync(
            n => n.SubjectKind == LockSubjectKind.StorageProvider
                 && n.SubjectId == providerId
                 && n.Reason == LockNoticeReason.ProviderFull, ct);

        if (existing is not null) return; // đã có notice, không gửi lại

        var notice = new QuotaLockNotice
        {
            Id = Guid.NewGuid(),
            TenantId = null,
            SubjectKind = LockSubjectKind.StorageProvider,
            SubjectId = providerId,
            Reason = LockNoticeReason.ProviderFull
        };
        db.QuotaLockNotices.Add(notice);
        try
        {
            await db.SaveChangesAsync(ct);
            var admins = await GetActiveSystemAdminsAsync(ct);
            if (admins.Count > 0)
            {
                long realFree = ProviderCapacity.RealFreeBytes(provider);
                var (title, content) = QuotaLockMessageBuilder.ProviderFull(provider.Name, realFree);
                await notifier.NotifyAsync(admins, title, content, NotificationType.StorageProviderAlert, ct);
            }
        }
        catch (DbUpdateException)
        {
            logger.LogDebug("ProviderFull notice cho {ProviderId} đã tồn tại (race), bỏ qua.", providerId);
        }
    }

    // ── Private helpers ──────────────────────────────────────────────────────

    private async Task<IReadOnlyList<User>> GetActiveSystemAdminsAsync(CancellationToken ct)
    {
        return await db.Users
            .Where(u => u.IsActive
                && u.UserRoles.Any(ur => ur.Role!.Name == "SystemAdmin"))
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ToListAsync(ct);
    }
}
