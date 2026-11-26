using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Triển khai <see cref="IQuotaPlacementService"/>.
/// </summary>
public sealed class QuotaPlacementService(
    IApplicationDbContext db,
    IStorageProviderAlertMonitor? alertMonitor = null,
    IQuotaRehomeService? rehomeService = null) : IQuotaPlacementService
{
    public async Task<QuotaAllocation> PickAsync(DriveRef drive, long sizeBytes, CancellationToken ct)
    {
        // 1. Check IsLocked at all 3 levels first (used >= quota).
        if (await IsUploadLockedAsync(drive, ct))
            throw new UploadQuotaExceededException(QuotaMessages.Locked);

        // 2. Check size-aware: used + size > quota at any level.
        if (await IsExceedingWithSizeAsync(drive, sizeBytes, ct))
            throw new UploadQuotaExceededException(QuotaMessages.Locked);

        // 3. Build UploadCandidate list for leaf allocations.
        var (ownerKind, ownerId) = drive.Kind == DriveKind.Personal
            ? (QuotaOwnerKind.User, drive.OwnerId)
            : (QuotaOwnerKind.DepartmentShared, drive.OwnerId);

        // Load leaf allocations for this owner.
        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        if (leafAllocs.Count == 0)
            throw new UploadQuotaExceededException(QuotaMessages.NoPart);

        // For each leaf, compute ChainFreeBytes = min(Granted - Used) over leaf + all ancestors.
        var rootCreatedAts = await LoadRootCreatedAtsAsync(leafAllocs, ct);
        var candidates = new List<UploadCandidate>();

        foreach (var leaf in leafAllocs)
        {
            var chainFree = await ComputeChainFreeBytesAsync(leaf, ct);
            var rootCreatedAt = rootCreatedAts.GetValueOrDefault(leaf.RootAllocationId, leaf.CreatedAt);
            long realFree = leaf.StorageProvider is not null
                ? ProviderCapacity.RealFreeBytes(leaf.StorageProvider)
                : 0L;
            candidates.Add(new UploadCandidate(
                leaf.Id,
                rootCreatedAt,
                leaf.CreatedAt,
                chainFree,
                leaf.StorageProvider?.IsActive == true && !leaf.StorageProvider.MigrationReadOnly,
                realFree));
        }

        // Collect providers rejected solely because ProviderRealFreeBytes < sizeBytes (Phương án B).
        // Report them regardless of whether a pick succeeded on another provider.
        var fullProviderIds = candidates
            .Where(c => c.ProviderActive
                     && Math.Max(0L, c.ChainFreeBytes) >= sizeBytes
                     && c.ProviderRealFreeBytes < sizeBytes)
            .Select(c => leafAllocs.First(a => a.Id == c.AllocationId).StorageProviderId)
            .Distinct()
            .ToList();

        foreach (var providerId in fullProviderIds)
        {
            try { if (alertMonitor != null) await alertMonitor.ReportFullAsync(providerId, ct); }
            catch { /* best-effort: không để lỗi cảnh báo chặn upload */ }
        }

        var pickedId = QuotaAllocationPlanner.PickForUpload(candidates, sizeBytes);
        if (pickedId is null)
        {
            // Thử chuyển quota sang tài khoản lưu trữ khác (spec 2.4).
            var rehomed = rehomeService != null ? await rehomeService.TryRehomeAsync(drive, sizeBytes, ct) : null;
            if (rehomed is not null)
                return rehomed;

            if (fullProviderIds.Count > 0)
                throw new UploadQuotaExceededException(QuotaMessages.ProviderFull);

            throw new UploadQuotaExceededException(QuotaMessages.NoPart);
        }

        return leafAllocs.First(a => a.Id == pickedId);
    }

    public async Task<bool> IsUploadLockedAsync(DriveRef drive, CancellationToken ct)
    {
        // Locked when UsedBytes >= QuotaBytes at any level.
        static bool Over(long quota, long used) => used >= quota;

        // Level 1: Drive owner total.
        if (drive.Kind == DriveKind.Personal)
        {
            var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(q => q.UserId == drive.OwnerId, ct);
            if (userQuota is not null && Over(userQuota.QuotaBytes, userQuota.UsedBytes))
                return true;
        }
        else
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.OwnerId, ct);
            if (dept is not null && Over(dept.SharedQuotaBytes, dept.SharedUsedBytes))
                return true;
        }

        // Level 2: Department total (personal drive users belong to a department).
        if (drive.DepartmentId.HasValue)
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.DepartmentId.Value, ct);
            if (dept is not null && Over(dept.QuotaBytes, dept.UsedBytes))
                return true;
        }

        // Level 3: Tenant total.
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == drive.TenantId, ct);
        if (tenant is not null && Over(tenant.StorageQuotaBytes, tenant.StorageUsedBytes))
            return true;

        return false;
    }

    public async Task<long> GetUploadableBytesAsync(DriveRef drive, CancellationToken ct)
    {
        // 0 if any level locked.
        if (await IsUploadLockedAsync(drive, ct))
            return 0L;

        // levelRoom = min(quota - used) at all 3 levels.
        long levelRoom = long.MaxValue;

        if (drive.Kind == DriveKind.Personal)
        {
            var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(q => q.UserId == drive.OwnerId, ct);
            if (userQuota is not null)
                levelRoom = Math.Min(levelRoom, Math.Max(0L, userQuota.QuotaBytes - userQuota.UsedBytes));
        }
        else
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.OwnerId, ct);
            if (dept is not null)
                levelRoom = Math.Min(levelRoom, Math.Max(0L, dept.SharedQuotaBytes - dept.SharedUsedBytes));
        }

        if (drive.DepartmentId.HasValue)
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.DepartmentId.Value, ct);
            if (dept is not null)
                levelRoom = Math.Min(levelRoom, Math.Max(0L, dept.QuotaBytes - dept.UsedBytes));
        }

        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == drive.TenantId, ct);
        if (tenant is not null)
            levelRoom = Math.Min(levelRoom, Math.Max(0L, tenant.StorageQuotaBytes - tenant.StorageUsedBytes));

        if (levelRoom == long.MaxValue) levelRoom = 0;

        // bestExisting = max chainFree of active parts for this drive owner.
        var (ownerKind, ownerId) = drive.Kind == DriveKind.Personal
            ? (QuotaOwnerKind.User, drive.OwnerId)
            : (QuotaOwnerKind.DepartmentShared, drive.OwnerId);

        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        long bestExisting = 0L;
        foreach (var leaf in leafAllocs)
        {
            if (leaf.StorageProvider?.IsActive != true || leaf.StorageProvider.MigrationReadOnly) continue;
            var chainFree = await ComputeChainFreeBytesAsync(leaf, ct);
            bestExisting = Math.Max(bestExisting, Math.Max(0L, chainFree));
        }

        // rehomePotential: dung lượng có thể chuyển được sang tài khoản lưu trữ khác (Task 10).
        long rehomePotential = rehomeService != null ? await rehomeService.GetRehomePotentialAsync(drive, ct) : 0;

        return Math.Min(levelRoom, Math.Max(bestExisting, rehomePotential));
    }

    // ── Private helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// true khi used + sizeBytes > quota ở bất kỳ cấp nào (size-aware lock check).
    /// </summary>
    private async Task<bool> IsExceedingWithSizeAsync(DriveRef drive, long sizeBytes, CancellationToken ct)
    {
        static bool WouldExceed(long quota, long used, long size) => used + size > quota;

        if (drive.Kind == DriveKind.Personal)
        {
            var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(q => q.UserId == drive.OwnerId, ct);
            if (userQuota is not null && WouldExceed(userQuota.QuotaBytes, userQuota.UsedBytes, sizeBytes))
                return true;
        }
        else
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.OwnerId, ct);
            if (dept is not null && WouldExceed(dept.SharedQuotaBytes, dept.SharedUsedBytes, sizeBytes))
                return true;
        }

        if (drive.DepartmentId.HasValue)
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.DepartmentId.Value, ct);
            if (dept is not null && WouldExceed(dept.QuotaBytes, dept.UsedBytes, sizeBytes))
                return true;
        }

        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == drive.TenantId, ct);
        if (tenant is not null && WouldExceed(tenant.StorageQuotaBytes, tenant.StorageUsedBytes, sizeBytes))
            return true;

        return false;
    }

    /// <summary>ChainFreeBytes = min(Granted − Used) over leaf + ancestors.</summary>
    private async Task<long> ComputeChainFreeBytesAsync(QuotaAllocation leaf, CancellationToken ct)
    {
        long minFree = leaf.GrantedBytes - leaf.UsedBytes;
        var current = leaf;

        while (current.ParentAllocationId.HasValue)
        {
            var parent = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == current.ParentAllocationId.Value, ct);
            if (parent is null) break;
            long parentFree = parent.GrantedBytes - parent.UsedBytes;
            if (parentFree < minFree) minFree = parentFree;
            current = parent;
        }

        return minFree;
    }

    private async Task<Dictionary<Guid, DateTime>> LoadRootCreatedAtsAsync(
        IEnumerable<QuotaAllocation> rows, CancellationToken ct)
    {
        var list = rows.ToList();
        if (list.Count == 0) return new Dictionary<Guid, DateTime>();

        var rootIds = list.Select(a => a.RootAllocationId).Distinct().ToList();
        var selfRoot = list.Where(a => a.RootAllocationId == a.Id)
            .ToDictionary(a => a.Id, a => a.CreatedAt);

        var missingIds = rootIds.Where(id => !selfRoot.ContainsKey(id)).ToList();
        if (missingIds.Count == 0) return selfRoot;

        var fromDb = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => missingIds.Contains(a.Id))
            .Select(a => new { a.Id, a.CreatedAt })
            .ToListAsync(ct);

        foreach (var r in fromDb)
            selfRoot[r.Id] = r.CreatedAt;

        return selfRoot;
    }
}
