using System.Data;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Triển khai <see cref="IQuotaRehomeService"/>.
/// </summary>
public sealed class QuotaRehomeService(
    IApplicationDbContext db,
    IServiceProvider sp,
    ILogger<QuotaRehomeService> logger) : IQuotaRehomeService
{
    // ── Public API ──────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<QuotaAllocation?> TryRehomeAsync(DriveRef drive, long sizeBytes, CancellationToken ct)
    {
        var (ownerKind, ownerId, deptId) = ResolveOwner(drive);

        QuotaAllocation? result = null;

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try
            {
                result = await DoRehomeAsync(ownerKind, ownerId, deptId, sizeBytes, ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                result = null;
                await tx.RollbackAsync(ct);
            }
        });

        // Task 11: kiểm tra khoá/mở khoá sau khi chuyển quota thành công
        if (result is not null)
        {
            try
            {
                var lockMonitor = sp.GetRequiredService<IQuotaLockMonitor>();
                await lockMonitor.ReevaluateAsync(new LockReevaluation(
                    drive.TenantId,
                    deptId,
                    Array.Empty<QuotaOwnerRef>(),
                    true), ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "QuotaRehomeService: ReevaluateAsync sau khi chuyển quota thất bại (best-effort).");
            }
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<long> GetRehomePotentialAsync(DriveRef drive, CancellationToken ct)
    {
        var (ownerKind, ownerId, deptId) = ResolveOwner(drive);

        // sourceFree = Σ max(0, Granted − Used) cho phần lá của chủ Drive.
        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .ToListAsync(ct);

        long totalSourceFree = leafAllocs.Sum(a => Math.Max(0L, a.GrantedBytes - a.UsedBytes));
        if (totalSourceFree <= 0) return 0L;

        // Tìm phần Department hợp lệ (bỏ qua dung lượng thật).
        var deptAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == deptId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        long bestTarget = 0L;
        foreach (var deptAlloc in deptAllocs)
        {
            if (deptAlloc.StorageProvider?.IsActive != true || deptAlloc.StorageProvider.MigrationReadOnly) continue;

            // Nguồn phải từ provider khác với target (tránh vòng lặp).
            long candidateSourceFree = leafAllocs
                .Where(l => l.StorageProviderId != deptAlloc.StorageProviderId)
                .Sum(l => Math.Max(0L, l.GrantedBytes - l.UsedBytes));
            if (candidateSourceFree <= 0) continue;

            long deptFree = deptAlloc.GrantedBytes - deptAlloc.AllocatedToChildrenBytes;
            if (deptFree <= 0) continue;

            long chainFree = await ComputeChainFreeBytesAsync(deptAlloc, ct);
            if (chainFree <= 0) continue;

            long targetCapacity = Math.Min(deptFree, chainFree);
            long potential = Math.Min(candidateSourceFree, targetCapacity);
            if (potential > bestTarget)
                bestTarget = potential;
        }

        return bestTarget;
    }

    // ── Private helpers ──────────────────────────────────────────────────────

    private async Task<QuotaAllocation?> DoRehomeAsync(
        QuotaOwnerKind ownerKind, Guid ownerId, Guid deptId, long sizeBytes, CancellationToken ct)
    {
        // Load tất cả phần lá của chủ Drive.
        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .ToListAsync(ct);

        var rootCreatedAts = await LoadRootCreatedAtsAsync(leafAllocs, ct);
        var orderedLeaves = leafAllocs
            .OrderBy(a => rootCreatedAts.GetValueOrDefault(a.RootAllocationId, a.CreatedAt))
            .ThenBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .ToList();

        // Step 2: Đích — phần Department trên provider IsActive, đủ quota và chain, đủ dung lượng thật.
        // Tìm target trước để biết provider đích, rồi mới chọn nguồn từ các provider khác.
        var deptAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == deptId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        var deptRootCreatedAts = await LoadRootCreatedAtsAsync(deptAllocs, ct);
        var orderedDeptAllocs = deptAllocs
            .OrderBy(a => deptRootCreatedAts.GetValueOrDefault(a.RootAllocationId, a.CreatedAt))
            .ThenBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .ToList();

        // Tìm target hợp lệ đầu tiên (FIFO) mà còn đủ nguồn từ các provider khác để tài trợ.
        QuotaAllocation? target = null;
        List<QuotaAllocation>? sourceLeavesForTarget = null;

        foreach (var deptAlloc in orderedDeptAllocs)
        {
            if (deptAlloc.StorageProvider?.IsActive != true || deptAlloc.StorageProvider.MigrationReadOnly) continue;

            long deptFree = deptAlloc.GrantedBytes - deptAlloc.AllocatedToChildrenBytes;
            if (deptFree < sizeBytes) continue;

            long chainFree = await ComputeChainFreeBytesAsync(deptAlloc, ct);
            if (chainFree < sizeBytes) continue;

            long realFree = ProviderCapacity.RealFreeBytes(deptAlloc.StorageProvider);
            if (realFree < sizeBytes) continue;

            // Nguồn: phần lá KHÔNG trên cùng provider đích (tránh vòng lặp).
            var candidateSources = orderedLeaves
                .Where(l => l.StorageProviderId != deptAlloc.StorageProviderId)
                .ToList();
            long totalSourceFree = candidateSources.Sum(l => Math.Max(0L, l.GrantedBytes - l.UsedBytes));
            if (totalSourceFree < sizeBytes) continue;

            target = deptAlloc;
            sourceLeavesForTarget = candidateSources;
            break;
        }

        if (target is null || sourceLeavesForTarget is null) return null;

        // Step 3: Bớt sizeBytes từ các phần nguồn theo thứ tự ngược FIFO.
        long remaining = sizeBytes;
        for (int i = sourceLeavesForTarget.Count - 1; i >= 0 && remaining > 0; i--)
        {
            var leaf = sourceLeavesForTarget[i];
            long sourceFree = Math.Max(0L, leaf.GrantedBytes - leaf.UsedBytes);
            if (sourceFree <= 0) continue;

            long slice = Math.Min(sourceFree, remaining);
            remaining -= slice;

            leaf.GrantedBytes -= slice;
            leaf.Version++;

            if (leaf.ParentAllocationId.HasValue)
            {
                var leafParent = await db.QuotaAllocations.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(a => a.Id == leaf.ParentAllocationId.Value, ct);
                if (leafParent is not null)
                {
                    leafParent.AllocatedToChildrenBytes -= slice;
                    leafParent.Version++;
                }
            }
        }

        // Step 4: Cộng sizeBytes vào phần lá của chủ Drive có ParentAllocationId == target.Id.
        var destLeaf = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(a =>
                a.OwnerKind == ownerKind &&
                a.OwnerId == ownerId &&
                a.ParentAllocationId == target.Id, ct);

        if (destLeaf is null)
        {
            destLeaf = new QuotaAllocation
            {
                Id = Guid.NewGuid(),
                TenantId = target.TenantId,
                OwnerKind = ownerKind,
                OwnerId = ownerId,
                StorageProviderId = target.StorageProviderId,
                ParentAllocationId = target.Id,
                RootAllocationId = target.RootAllocationId,
                GrantedBytes = 0,
                AllocatedToChildrenBytes = 0,
                UsedBytes = 0,
                Version = 0
            };
            db.QuotaAllocations.Add(destLeaf);
        }

        destLeaf.GrantedBytes += sizeBytes;
        destLeaf.Version++;

        target.AllocatedToChildrenBytes += sizeBytes;
        target.Version++;

        // Gắn navigation để PickAsync có thể đọc.
        destLeaf.StorageProvider = target.StorageProvider;

        await db.SaveChangesAsync(ct);

        return destLeaf;
    }

    private static (QuotaOwnerKind ownerKind, Guid ownerId, Guid deptId) ResolveOwner(DriveRef drive)
    {
        if (drive.Kind == DriveKind.Personal)
        {
            if (drive.DepartmentId is null)
                throw new InvalidOperationException("Drive cá nhân không có phòng ban — không thể chuyển quota.");
            return (QuotaOwnerKind.User, drive.OwnerId, drive.DepartmentId.Value);
        }
        // DepartmentShared: ownerId == deptId, parent dept là chính nó.
        return (QuotaOwnerKind.DepartmentShared, drive.OwnerId, drive.OwnerId);
    }

    /// <summary>ChainFreeBytes = min(Granted − Used) hoặc (Granted − AllocatedToChildren) tuỳ cấp.</summary>
    private async Task<long> ComputeChainFreeBytesAsync(QuotaAllocation leaf, CancellationToken ct)
    {
        // Với phần Department: free = Granted - AllocatedToChildren (dung lượng chưa chia).
        // Với phần cha (Department, Tenant): cũng dùng Granted - AllocatedToChildren cho cấp cha.
        // Nhưng ở đây ta tính chain từ phần này lên Tenant theo Granted - Used (giống PlacementService).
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
